using System.Collections.Generic;
using UnityEngine;
using UnityEngine.AddressableAssets;
using UnityEngine.ResourceManagement.AsyncOperations;

namespace ROR_O
{
    // One batch per queued master. Unity's resource cache includes the requested type,
    // so preloading Object does not necessarily warm a later LoadAssetAsync<Mesh>.
    internal sealed class AssetLoadAhead
    {
        private abstract class Slot
        {
            internal readonly (object Address, System.Type Type) Key;
            internal AsyncOperationHandle Handle;
            internal int Owners;
            internal bool Started;

            protected Slot(object address, System.Type type)
            {
                Key = (address, type);
            }

            internal abstract AsyncOperationHandle Start();
        }

        private sealed class Slot<T> : Slot where T : Object
        {
            internal Slot(object address) : base(address, typeof(T)) { }

            internal override AsyncOperationHandle Start() => Addressables.LoadAssetAsync<T>(Key.Address);
        }

        private static readonly Dictionary<(object, System.Type), Slot> slots = new Dictionary<(object, System.Type), Slot>();
        private static readonly Queue<Slot> order = new Queue<Slot>();
        private static bool startFailed;
#if DEBUG
        // Dev-only. Count actual requests and reuse across a batch.
        private static int started;
        private static int reused;
#endif

        private readonly List<Slot> requests = new List<Slot>();
        private int settled;

        internal void Add<T>(AssetReferenceT<T>? address) where T : Object
        {
            if (address == null || !address.RuntimeKeyIsValid())
            {
                return;
            }

            object key = address.RuntimeKey;
            if (!slots.TryGetValue((key, typeof(T)), out Slot? slot))
            {
                slot = new Slot<T>(key);
                slots.Add(slot.Key, slot);
                order.Enqueue(slot);
            }

#if DEBUG
            // Dev-only. Repeated references can also come from different skins on one body.
            if (slot.Owners > 0)
            {
                reused++;
            }
#endif
            slot.Owners++;
            requests.Add(slot);
        }

        internal bool IsSettled()
        {
            while (settled < requests.Count)
            {
                Slot slot = requests[settled];
                if (!slot.Started || (slot.Handle.IsValid() && !slot.Handle.IsDone))
                {
                    return false;
                }

                // A failed operation also settles. The game's preload can still try its own load.
                settled++;
            }

            return true;
        }

        internal void Release()
        {
            foreach (Slot slot in requests)
            {
                if (--slot.Owners == 0)
                {
                    slots.Remove(slot.Key);
                    if (slot.Handle.IsValid())
                    {
                        Addressables.Release(slot.Handle);
                    }
                }
            }

            requests.Clear();
            settled = 0;
            if (slots.Count == 0)
            {
                order.Clear();
#if DEBUG
                // Dev-only. The last owner released its handle.
                if (started > 0)
                {
                    RORO.GlobalLogger?.LogInfo($"Dev stand asset batch released: started={started} shared={reused}");
                }

                started = reused = 0;
#endif
            }
        }

        // Registration and new reads spend the same frame budget. Only the main thread starts loads.
        internal static void Pump(long frameStart, int alreadyProcessed)
        {
            while (order.Count > 0 && !LoadingPhase.BudgetExpired(frameStart, alreadyProcessed))
            {
                Slot slot = order.Dequeue();
                if (slot.Owners == 0)
                {
                    continue;
                }

                alreadyProcessed++;
                slot.Started = true;
#if DEBUG
                // Dev-only. Count start attempts, including failures.
                started++;
#endif
                try
                {
                    slot.Handle = slot.Start();
                }
                catch (System.Exception exception)
                {
                    if (!startFailed)
                    {
                        startFailed = true;
                        RORO.GlobalLogger?.LogWarning($"Asset load did not start: {exception.Message}");
                    }
                }
            }
        }
    }
}
