#if DEBUG
// Dev-only. The published mod does not record per-system frame splits.
using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;

namespace ROR_O
{
    // Same sample window as the frame time. Player-loop buckets and the HitchWatch
    // probes say which other code grew when one optimization was turned on.
    internal static class PerfAutotestCosts
    {
        private const int Capacity = 16384;
        private const int LoopCount = 4;
        private const float TimeFloor = 0.05f;

        private static readonly string[] LoopNames = { "scripts", "late", "fixed", "render" };

        private struct Summary
        {
            public float Average;
            public float P99;
            public float Calls;
            public float CallsP99;
        }

        private static readonly float[][] loop = new float[LoopCount][];
        private static readonly float[][] phase;
        private static readonly float[][] method;
        private static readonly int[][] calls;
        private static readonly float[] scratch = new float[Capacity];
        private static readonly long[] phaseTicks;
        private static readonly long[] methodTicks;
        private static readonly int[] callNow;
        private static readonly Summary[] nowLoop = new Summary[LoopCount];
        private static readonly Summary[] offLoop = new Summary[LoopCount];
        private static readonly Summary[] nowPhase;
        private static readonly Summary[] offPhase;
        private static readonly Summary[] nowMethod;
        private static readonly Summary[] offMethod;
        private static readonly StringBuilder line = new StringBuilder(1400);

        static PerfAutotestCosts()
        {
            for (int i = 0; i < LoopCount; i++)
            {
                loop[i] = new float[Capacity];
            }

            int phaseCount = HitchProbes.PhaseCount;
            phase = new float[phaseCount][];
            phaseTicks = new long[phaseCount];
            nowPhase = new Summary[phaseCount];
            offPhase = new Summary[phaseCount];
            for (int i = 0; i < phaseCount; i++)
            {
                phase[i] = new float[Capacity];
            }

            int methodCount = HitchProbes.MethodCount;
            method = new float[methodCount][];
            calls = new int[methodCount][];
            methodTicks = new long[methodCount];
            callNow = new int[methodCount];
            nowMethod = new Summary[methodCount];
            offMethod = new Summary[methodCount];
            for (int i = 0; i < methodCount; i++)
            {
                method[i] = new float[Capacity];
                calls[i] = new int[Capacity];
            }
        }

        internal static void Take(int index)
        {
            if ((uint)index >= Capacity)
            {
                return;
            }

            HitchWatch.CopyPlayerLoop(out float scripts, out float late, out float fixedMs, out float render);
            loop[0][index] = scripts;
            loop[1][index] = late;
            loop[2][index] = fixedMs;
            loop[3][index] = render;

            HitchProbes.CopyFrame(phaseTicks, methodTicks, callNow);
            double scale = 1000.0 / Stopwatch.Frequency;
            for (int i = 0; i < phaseTicks.Length; i++)
            {
                phase[i][index] = (float)(phaseTicks[i] * scale);
            }

            for (int i = 0; i < methodTicks.Length; i++)
            {
                method[i][index] = (float)(methodTicks[i] * scale);
                calls[i][index] = callNow[i];
            }
        }

        internal static void Snapshot()
        {
            Array.Copy(nowLoop, offLoop, nowLoop.Length);
            Array.Copy(nowPhase, offPhase, nowPhase.Length);
            Array.Copy(nowMethod, offMethod, nowMethod.Length);
        }

        internal static void Emit(string id, int count, StreamWriter? writer)
        {
            if (count <= 0)
            {
                return;
            }

            Fill(count, nowLoop, nowPhase, nowMethod);
            EmitLast(id, writer);
        }

        internal static void EmitLast(string id, StreamWriter? writer)
        {
            WriteSplit(id, nowLoop, nowPhase, nowMethod, writer);
        }

        internal static void EmitDelta(string id, StreamWriter? writer)
        {
            line.Clear();
            line.Append(id);
            line.Append(" shift:");
            bool any = false;
            for (int i = 0; i < LoopCount; i++)
            {
                any |= AppendShift(LoopNames[i], offLoop[i], nowLoop[i], false);
            }

            for (int i = 0; i < nowPhase.Length; i++)
            {
                any |= AppendShift(HitchProbes.PhaseLabel(i), offPhase[i], nowPhase[i], false);
            }

            for (int i = 0; i < nowMethod.Length; i++)
            {
                any |= AppendShift(HitchProbes.MethodLabel(i), offMethod[i], nowMethod[i], true);
            }

            if (!any)
            {
                line.Append(" no bucket moved by 0.05 ms/frame");
            }

            Commit(writer);
        }

        private static void WriteSplit(string id, Summary[] loops, Summary[] phases, Summary[] methods, StreamWriter? writer)
        {
            line.Clear();
            line.Append(id);
            line.Append(" buckets:");
            bool any = false;
            for (int i = 0; i < LoopCount; i++)
            {
                if (i >= 3 && !Visible(loops[i]))
                {
                    continue;
                }

                any |= AppendCost(LoopNames[i], loops[i], false);
            }

            for (int i = 0; i < phases.Length; i++)
            {
                if (!Visible(phases[i]))
                {
                    continue;
                }

                any |= AppendCost(HitchProbes.PhaseLabel(i), phases[i], false);
            }

            if (!any)
            {
                line.Append(" player-loop buckets were 0");
            }

            Commit(writer);

            line.Clear();
            line.Append(id);
            line.Append(" probes:");
            bool probe = false;
            for (int i = 0; i < methods.Length; i++)
            {
                if (!Visible(methods[i]))
                {
                    continue;
                }

                probe |= AppendCost(HitchProbes.MethodLabel(i), methods[i], true);
            }

            if (probe)
            {
                Commit(writer);
            }
        }

        private static bool AppendCost(string name, Summary stat, bool withCalls)
        {
            line.Append(' ');
            line.Append(name);
            line.Append(' ');
            line.Append(stat.Average.ToString("0.00", CultureInfo.InvariantCulture));
            line.Append('/');
            line.Append(stat.P99.ToString("0.00", CultureInfo.InvariantCulture));
            if (withCalls)
            {
                line.Append(" ms/frame, ");
                line.Append(stat.Calls.ToString("0.00", CultureInfo.InvariantCulture));
                line.Append('/');
                line.Append(stat.CallsP99.ToString("0.00", CultureInfo.InvariantCulture));
                line.Append(" calls/frame");
            }

            return true;
        }

        private static bool AppendShift(string name, Summary off, Summary on, bool withCalls)
        {
            float time = on.Average - off.Average;
            float tail = on.P99 - off.P99;
            float call = on.Calls - off.Calls;
            if (Math.Abs(time) < TimeFloor && Math.Abs(tail) < TimeFloor && Math.Abs(call) < 0.5f)
            {
                return false;
            }

            line.Append(' ');
            line.Append(name);
            line.Append(' ');
            line.Append(time.ToString("+0.00;-0.00", CultureInfo.InvariantCulture));
            line.Append('/');
            line.Append(tail.ToString("+0.00;-0.00", CultureInfo.InvariantCulture));
            if (withCalls && Math.Abs(call) >= 0.5f)
            {
                line.Append(" ms/frame, calls ");
                line.Append(call.ToString("+0.00;-0.00", CultureInfo.InvariantCulture));
            }

            return true;
        }

        private static bool Visible(Summary stat)
        {
            return stat.Average >= TimeFloor || stat.P99 >= TimeFloor || stat.Calls >= 0.5f;
        }

        private static void Fill(int count, Summary[] loops, Summary[] phases, Summary[] methods)
        {
            for (int i = 0; i < LoopCount; i++)
            {
                loops[i] = Describe(loop[i], null, count);
            }

            for (int i = 0; i < phases.Length; i++)
            {
                phases[i] = Describe(phase[i], null, count);
            }

            for (int i = 0; i < methods.Length; i++)
            {
                methods[i] = Describe(method[i], calls[i], count);
            }
        }

        private static Summary Describe(float[] times, int[]? callSeries, int count)
        {
            Summary stat = default;
            if (count <= 0)
            {
                return stat;
            }

            double sum = 0d;
            double callSum = 0d;
            int used = count < times.Length ? count : times.Length;
            for (int i = 0; i < used; i++)
            {
                sum += times[i];
                if (callSeries != null)
                {
                    callSum += callSeries[i];
                }
            }

            stat.Average = (float)(sum / used);
            stat.P99 = Percentile(times, used);
            if (callSeries != null)
            {
                stat.Calls = (float)(callSum / used);
                stat.CallsP99 = CallPercentile(callSeries, used);
            }

            return stat;
        }

        private static float Percentile(float[] data, int count)
        {
            Array.Copy(data, scratch, count);
            Array.Sort(scratch, 0, count);
            int rank = (int)Math.Ceiling((count - 1) * 0.99f);
            if (rank < 0)
            {
                rank = 0;
            }

            if (rank >= count)
            {
                rank = count - 1;
            }

            return scratch[rank];
        }

        private static float CallPercentile(int[] data, int count)
        {
            for (int i = 0; i < count; i++)
            {
                scratch[i] = data[i];
            }

            Array.Sort(scratch, 0, count);
            int rank = (int)Math.Ceiling((count - 1) * 0.99f);
            if (rank < 0)
            {
                rank = 0;
            }

            if (rank >= count)
            {
                rank = count - 1;
            }

            return scratch[rank];
        }

        private static void Commit(StreamWriter? writer)
        {
            string text = line.ToString();
            RORO.GlobalLogger?.LogInfo(text);
            if (writer == null)
            {
                return;
            }

            writer.WriteLine(text);
            writer.Flush();
        }
    }
}
#endif
