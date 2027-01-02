#if DEBUG
// Dev-only. A published mod must not ship a scene runner.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using BepInEx;
using RoR2;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace ROR_O
{
    // Checkbox = arm that system's autotest. Automatic travels with set_scene when the game
    // allows it. Semi-automatic never changes the scene; F9 starts the sample.
    internal sealed class PerfAutotest : MonoBehaviour
    {
        internal double AwakeMilliseconds;

        private const int Capacity = 16384;
        private const int SampleFrames = 400;
        // A 45 ms crowd frame collects about 130 frames in 6 s, under the 300-frame bar.
        private const float SampleSeconds = 18f;
        private const int MinimumFrames = 300;
        private const float SampleTimeout = 120f;
        private const float WarmupSeconds = 1.5f;
        private const int WarmupFrames = 120;
        private const int PostLoadFrames = 600;
        private const int WindowId = 0x524F;

        private const string Help =
            "F8 window, F9 measure, F10 stop. A checked row is that system's autotest. "
            + "Automatic enables cheats, hosts a local run when the scene needs one, and builds that system's load. "
            + "Semi-automatic waits until you press F9. "
            + "The checkbox does not toggle the optimization.";

        private enum Phase
        {
            Idle,
            Regression,
            Prepare,
            WaitPlayer,
            Warmup,
            Sample,
            PostLoad
        }

        private readonly float[] samples = new float[Capacity];
        private readonly float[] scratch = new float[Capacity];
        private readonly int[] queue = new int[PerfAutotestCatalog.Systems.Length];
        private readonly List<string> results = new List<string>(16);
        private readonly StringBuilder line = new StringBuilder(320);

        private Phase phase;
        private bool open;
        private bool automatic;
        private bool recording;
        private bool skipFrame;
        private bool sceneArrived;
        private bool captureLoad;
        private int queueCount;
        private int queueIndex;
        private int count;
        private int warmupLeft;
        private int postLeft;
        private float phaseStart;
        private float sampleDeadline;
        private string expectedScene = "";
        private string expectedAlias = "";
        private string note = "";
        private string status = "F8 opens this window.";
        private string? logPath;
        private string? pendingAutostart;
        private bool autostart;
        private string reportId = "";
        private int comparePass;
        private int offFrames;
        private float offAverage;
        private float offP99;
        private PerfSystem? active;
        private StreamWriter? writer;
        private Rect window = new Rect(12f, 12f, 640f, 680f);
        private Vector2 scroll;
        private Vector2 resultScroll;

        private bool Measuring
        {
            get
            {
                return phase == Phase.Warmup
                    || phase == Phase.Sample
                    || phase == Phase.PostLoad
                    || (phase == Phase.Prepare && recording);
            }
        }

        private void OnEnable()
        {
            SceneManager.sceneLoaded += OnSceneLoaded;
        }

        private void Start()
        {
            const string command = "-roro-perf=";
            const string report = "-roro-report=";
            foreach (string arg in Environment.GetCommandLineArgs())
            {
                if (arg.StartsWith(command, StringComparison.Ordinal))
                {
                    pendingAutostart = arg.Substring(command.Length);
                }
                else if (arg.StartsWith(report, StringComparison.Ordinal)
                    && Guid.TryParseExact(arg.Substring(report.Length), "N", out Guid id))
                {
                    reportId = id.ToString("N");
                }
            }

            // Also accept a one-shot list written by older local stand scripts.
            string path = System.IO.Path.Combine(Paths.BepInExRootPath, "PerfAutotest", "autostart.txt");
            if (pendingAutostart == null && File.Exists(path))
            {
                pendingAutostart = File.ReadAllText(path);
                File.Copy(path, path + ".used", true);
                File.Delete(path);
            }

            RORO.GlobalLogger?.LogInfo("Perf autotest (Dev only): F8 window, F9 measure, F10 stop.");
        }

        private void OnDisable()
        {
            SceneManager.sceneLoaded -= OnSceneLoaded;
            if (phase != Phase.Idle)
            {
                EndRun("disabled");
            }
        }

        private void Update()
        {
            try
            {
                Tick();
            }
            catch (Exception error)
            {
                RORO.GlobalLogger?.LogError(error);
                EndRun(error.Message);
            }
        }

        private void Tick()
        {
            ReadKeys();
            TryAutostart();
            if (phase == Phase.Idle)
            {
                return;
            }

            if (phase == Phase.Regression)
            {
                if (PerfRegression.Tick(writer!, out bool passed))
                {
                    EndRun(passed ? null : "regression checks failed");
                }

                return;
            }

            if (phase == Phase.Prepare)
            {
                PerfAutotestLoad.Tick();
                status = PerfAutotestLoad.Status;
                if (PerfAutotestLoad.Record && !recording)
                {
                    recording = true;
                    count = 0;
                    captureLoad = active != null && active.Kind == PerfSampleKind.StageLoad;
                }

                if (PerfAutotestLoad.Failed)
                {
                    note = PerfAutotestLoad.Note;
                    recording = false;
                    EndRun(note);
                    return;
                }

                if (PerfAutotestLoad.Ready)
                {
                    try
                    {
                        PerfHostChecks.Prepare(active!.Id, writer!);
                        PerfExperimentChecks.Run(active.Id, writer!);
                    }
                    catch (Exception exception)
                    {
                        RORO.GlobalLogger?.LogError(exception);
                        EndRun("experiment check failed: " + exception.Message);
                        return;
                    }

                    note = active?.Apply != null
                        ? "pass=off. " + PerfAutotestLoad.Note
                        : PerfAutotestLoad.Note;
                    if (captureLoad)
                    {
                        sampleDeadline = Time.unscaledTime + SampleTimeout;
                        phase = Phase.PostLoad;
                        postLeft = PostLoadFrames;
                        phaseStart = Time.unscaledTime;
                        recording = true;
                    }
                    else
                    {
                        recording = false;
                        BeginWarmup();
                    }
                }
            }

            if (phase == Phase.Warmup || phase == Phase.Sample || phase == Phase.PostLoad)
            {
                if (automatic && !PerfAutotestLoad.SceneMatches)
                {
                    EndRun("unexpected scene");
                    return;
                }

                if (automatic && Time.unscaledTime >= sampleDeadline)
                {
                    EndRun("sample timed out after " + count + " frames. " + note);
                    return;
                }

                if (automatic)
                {
                    PerfAutotestLoad.Pump(phase != Phase.Warmup);
                }
            }

            if (Measuring)
            {
                ConsiderFrame();
            }

            if (phase == Phase.WaitPlayer)
            {
                TickWait();
            }
        }

        // Frame store only. The report string is built once, when the sample ends.
        private void ConsiderFrame()
        {
            if (skipFrame)
            {
                skipFrame = false;
                return;
            }

            float ms = Time.unscaledDeltaTime * 1000f;
            if (ms < 0.05f)
            {
                return;
            }

            if (phase == Phase.Warmup)
            {
                if (Time.timeScale <= 0f)
                {
                    return;
                }

                warmupLeft--;
                if (warmupLeft <= 0 || Time.unscaledTime - phaseStart >= WarmupSeconds)
                {
                    phase = Phase.Sample;
                    phaseStart = Time.unscaledTime;
                    count = 0;
                }

                return;
            }

            if (phase == Phase.Sample && Time.timeScale <= 0f)
            {
                return;
            }

            if (count >= Capacity)
            {
                EndRun("sample buffer filled");
                return;
            }

            samples[count] = ms;
            PerfAutotestCosts.Take(count);
            count++;
            if (phase == Phase.Sample && (count >= SampleFrames || (count >= MinimumFrames && Time.unscaledTime - phaseStart >= SampleSeconds)))
            {
                FinishSample(count >= SampleFrames ? null : "time budget");
                return;
            }

            if (phase == Phase.PostLoad)
            {
                postLeft--;
                if (postLeft <= 0 || Time.unscaledTime - phaseStart >= SampleSeconds)
                {
                    FinishSample(postLeft <= 0 ? null : "time budget");
                }
            }
        }

        private void OnGUI()
        {
            if (!open || Measuring)
            {
                return;
            }

            window = GUILayout.Window(WindowId, window, DrawWindow, "ROR-O Dev stand | performance tests");
        }

        private void DrawWindow(int id)
        {
            GUILayout.Label(Help);
            GUILayout.Label(status);
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Automatic"))
            {
                StartRun(true, false);
            }

            if (GUILayout.Button("Semi-automatic"))
            {
                StartRun(false, false);
            }

            if (GUILayout.Button("All automatic"))
            {
                StartRun(true, true);
            }

            if (GUILayout.Button("Stop"))
            {
                StopRun();
            }

            GUILayout.EndHorizontal();
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Check all"))
            {
                SetArmed(true);
            }

            if (GUILayout.Button("Check none"))
            {
                SetArmed(false);
            }

            GUILayout.EndHorizontal();

            scroll = GUILayout.BeginScrollView(scroll, GUILayout.Height(300f));
            PerfSystem[] systems = PerfAutotestCatalog.Systems;
            for (int i = 0; i < systems.Length; i++)
            {
                systems[i].Armed = GUILayout.Toggle(systems[i].Armed, systems[i].Label);
            }

            GUILayout.EndScrollView();
            resultScroll = GUILayout.BeginScrollView(resultScroll, GUILayout.Height(120f));
            int shown = results.Count > 6 ? results.Count - 6 : 0;
            for (int i = shown; i < results.Count; i++)
            {
                GUILayout.Label(results[i]);
            }

            GUILayout.EndScrollView();
            GUI.DragWindow();
        }

        private void ReadKeys()
        {
            if (Input.GetKeyDown(KeyCode.F8))
            {
                open = !open;
            }

            if (Input.GetKeyDown(KeyCode.F10))
            {
                StopRun();
            }

            if (phase == Phase.WaitPlayer && Input.GetKeyDown(KeyCode.F9))
            {
                Confirm();
            }
        }

        private void OnSceneLoaded(Scene scene, LoadSceneMode mode)
        {
            if (expectedScene.Length == 0 && expectedAlias.Length == 0)
            {
                return;
            }

            string name = scene.name;
            if (name.Equals(expectedScene, StringComparison.OrdinalIgnoreCase)
                || name.Equals(expectedAlias, StringComparison.OrdinalIgnoreCase))
            {
                sceneArrived = true;
            }
        }

        private void StartRun(bool runAutomatic, bool checkAll)
        {
            if (phase != Phase.Idle)
            {
                status = "Already running. F10 stops it.";
                return;
            }

            if (checkAll)
            {
                SetArmed(true);
            }

            PerfSystem[] systems = PerfAutotestCatalog.Systems;
            queueCount = 0;
            for (int i = 0; i < systems.Length; i++)
            {
                if (systems[i].Armed)
                {
                    queue[queueCount++] = i;
                }
            }

            if (queueCount == 0)
            {
                status = "Nothing checked.";
                return;
            }

            automatic = runAutomatic;
            queueIndex = 0;
            results.Clear();
            try
            {
                OpenLog();
                if (writer == null)
                {
                    EndRun("could not create report");
                    return;
                }

                if (automatic && (UnityEngine.Networking.NetworkClient.active || UnityEngine.Networking.NetworkServer.active))
                {
                    EndRun("start the automatic stand outside a network session");
                    return;
                }

                HitchWatch.ArmCosts();
                Advance();
            }
            catch (Exception error)
            {
                RORO.GlobalLogger?.LogError(error);
                EndRun(error.Message);
            }
        }

        private void TryAutostart()
        {
            if (pendingAutostart == null || phase != Phase.Idle || RoR2.Console.instance == null)
            {
                return;
            }

            string scene = SceneManager.GetActiveScene().name;
            if (scene != "title")
            {
                return;
            }

            string text = pendingAutostart;
            pendingAutostart = null;
            autostart = true;
            if (text.Trim() == "regression-37")
            {
                phase = Phase.Regression;
                OpenLog();
                if (writer == null)
                {
                    EndRun("could not open regression report");
                }

                return;
            }

            PerfSystem[] systems = PerfAutotestCatalog.Systems;
            SetArmed(false);
            int armed = 0;
            foreach (string row in text.Split(',', '\r', '\n'))
            {
                string id = row.Trim();
                if (id.Length == 0 || id[0] == '#')
                {
                    continue;
                }

                PerfSystem? system = Array.Find(systems, candidate => candidate.Id == id);
                if (system == null || system.Armed)
                {
                    EndRun("unknown or duplicate system " + id);
                    return;
                }

                system.Armed = true;
                armed++;
            }

            if (armed == 0)
            {
                EndRun("empty system list");
                return;
            }

            StartRun(true, false);
        }

        private void WriteDelta(float onAverage, float onP99)
        {
            if (active == null)
            {
                return;
            }

            line.Clear();
            line.Append(active.Id);
            line.Append(" delta: off ");
            line.Append(offAverage.ToString("0.00", CultureInfo.InvariantCulture));
            line.Append(" ms/frame average, ");
            line.Append(offP99.ToString("0.00", CultureInfo.InvariantCulture));
            line.Append(" ms/frame 1% (");
            line.Append(offFrames.ToString(CultureInfo.InvariantCulture));
            line.Append(" frames), on ");
            line.Append(onAverage.ToString("0.00", CultureInfo.InvariantCulture));
            line.Append(" ms/frame average, ");
            line.Append(onP99.ToString("0.00", CultureInfo.InvariantCulture));
            line.Append(" ms/frame 1% (");
            line.Append(count.ToString(CultureInfo.InvariantCulture));
            line.Append(" frames), ");
            line.Append((onAverage - offAverage).ToString("+0.00;-0.00", CultureInfo.InvariantCulture));
            line.Append(" ms/frame average, ");
            line.Append((onP99 - offP99).ToString("+0.00;-0.00", CultureInfo.InvariantCulture));
            line.Append(" ms/frame 1%");
            WriteResult(line.ToString());
        }

        private void StopRun()
        {
            if (phase == Phase.Idle)
            {
                return;
            }

            EndRun("stopped");
        }

        private void EndRun(string? failure)
        {
            string id = active?.Id ?? "stand";
            bool quit = autostart;
            bool leaveHost = quit && automatic && active != null && isActiveAndEnabled
                && UnityEngine.Networking.NetworkServer.active;
            autostart = false;
            phase = Phase.Idle;
            recording = false;
            active = null;
            expectedScene = expectedAlias = "";
            sceneArrived = captureLoad = false;
            PerfOverrides.Reset();
            PerfRegression.Cleanup();
            try
            {
                PerfHostChecks.Reset(true);
                PerfAutotestLoad.Stop(leaveHost);
            }
            catch (Exception error)
            {
                failure = "cleanup failed: " + error.Message;
            }
            finally
            {
                HitchWatch.ReleaseCosts();
            }

            status = failure == null
                ? "Finished. " + logPath
                : id + " failed: " + failure + ". scene=" + SceneManager.GetActiveScene().name;
            if (failure != null)
            {
                RORO.GlobalLogger?.LogError(status);
            }

            try
            {
                writer?.WriteLine(failure == null ? "result=passed" : "result=failed " + status);
                CloseLog();
            }
            finally
            {
                if (quit)
                {
                    RORO.GlobalLogger?.LogInfo((failure == null ? "Perf autostart finished " : "Perf autostart failed ") + reportId);
                    if (leaveHost)
                    {
                        StartCoroutine(QuitAfterDisconnect());
                    }
                    else
                    {
                        Application.Quit();
                    }
                }
            }
        }

        // Terminating Wwise on the same frame as destroying a crowd can crash inside
        // AkCallbackManager.PostCallbacks. Let the normal disconnect finish first.
        private static System.Collections.IEnumerator QuitAfterDisconnect()
        {
            float deadline = Time.realtimeSinceStartup + 20f;
            while (Time.realtimeSinceStartup < deadline
                && (UnityEngine.Networking.NetworkServer.active || Run.instance || SceneManager.GetActiveScene().name != "title"))
            {
                yield return null;
            }

            yield return new WaitForSecondsRealtime(2f);
            Application.Quit();
        }

        private static void SetArmed(bool armed)
        {
            PerfSystem[] systems = PerfAutotestCatalog.Systems;
            for (int i = 0; i < systems.Length; i++)
            {
                systems[i].Armed = armed;
            }
        }

        private void Advance()
        {
            if (queueIndex < queueCount)
            {
                Begin(PerfAutotestCatalog.Systems[queue[queueIndex++]]);
                return;
            }

            EndRun(null);
        }

        private void Begin(PerfSystem system)
        {
            active = system;
            note = "";
            captureLoad = false;
            count = 0;
            recording = false;
            sceneArrived = false;
            expectedScene = "";
            expectedAlias = "";
            RORO.GlobalLogger?.LogInfo("Perf autotest measuring " + system.Id + ". " + system.Instruction);
            if (system.Kind == PerfSampleKind.Startup)
            {
                // Awake ran once, before the title scene. Replaying it would install duplicate hooks.
                WriteResult(system.Id + ": ROR-O Awake " + AwakeMilliseconds.ToString("0.00", CultureInfo.InvariantCulture) + " ms");
                Advance();
                return;
            }

            comparePass = 0;
            offFrames = 0;
            if (automatic && system.Apply != null && system.IsOn != null)
            {
                system.Apply(false);
                note = "pass=off";
            }

            if (!automatic)
            {
                BeginWait();
                return;
            }

            PerfAutotestLoad.Begin(system);
            phase = Phase.Prepare;
            status = PerfAutotestLoad.Status;
        }

        private void BeginWait()
        {
            if (active == null)
            {
                return;
            }

            phase = Phase.WaitPlayer;
            recording = false;
            if (active.Kind == PerfSampleKind.StageLoad && active.Scene.Length > 0)
            {
                SceneDef sceneDef = SceneCatalog.FindSceneDef(active.Scene);
                string loadedName = sceneDef != null ? sceneDef.baseSceneName : active.Scene;
                if (string.IsNullOrEmpty(loadedName))
                {
                    loadedName = active.Scene;
                }

                expectedScene = loadedName;
                expectedAlias = active.Scene;
                sceneArrived = false;
                status = active.Instruction + " Change to " + active.Place + ", or press F9.";
                return;
            }

            status = active.Instruction + " Press F9 to measure.";
        }

        private void BeginWarmup()
        {
            sampleDeadline = Time.unscaledTime + SampleTimeout;
            phase = Phase.Warmup;
            recording = false;
            skipFrame = false;
            warmupLeft = WarmupFrames;
            phaseStart = Time.unscaledTime;
            count = 0;
        }

        private void Confirm()
        {
            expectedScene = "";
            expectedAlias = "";
            sceneArrived = false;
            if (note.Length == 0)
            {
                note = "player confirmed";
            }

            BeginWarmup();
        }

        private void TickWait()
        {
            if (!sceneArrived || active == null || active.Kind != PerfSampleKind.StageLoad)
            {
                return;
            }

            note = "measured after the scene loaded";
            captureLoad = true;
            recording = true;
            skipFrame = true;
            count = 0;
            phase = Phase.PostLoad;
            phaseStart = Time.unscaledTime;
            postLeft = PostLoadFrames;
            expectedScene = "";
            expectedAlias = "";
            sceneArrived = false;
        }

        private void FinishSample(string? extra)
        {
            recording = false;
            if (extra != null && extra.Length > 0)
            {
                note = note.Length == 0 ? extra : note + "; " + extra;
            }

            if (active == null)
            {
                EndRun("missing active system");
                return;
            }

            bool comparing = automatic && active.Apply != null && !captureLoad;
            if (automatic && !captureLoad && count < MinimumFrames)
            {
                EndRun("fewer than 300 frames");
                return;
            }

            if (automatic && PerfAutotestLoad.NeedsCrowd)
            {
                int live = PerfAutotestLoad.LiveBodies();
                note += ", live=" + live;
                if (live < 80)
                {
                    EndRun("only " + live + " live bodies");
                    return;
                }
            }

            if (comparing && active.IsOn?.Invoke() != (comparePass == 1))
            {
                EndRun("gate did not switch for " + note);
                return;
            }

            if (automatic)
            {
                note += PerfHostChecks.Finish(active.Id, comparePass == 1);
            }

            if (comparing && active.Id == "effect-cull")
            {
                int playing = PerfExperimentChecks.PlayingParticles();
                int total = PerfExperimentChecks.ParticleCount;
                note += $", distant particles playing={playing}/{total}";
                if (playing != (comparePass == 0 ? total : 0))
                {
                    EndRun("secondary particle state mismatch: " + note);
                    return;
                }
            }

            Stats(out float average, out float p99, out float max);
            WriteCurrent(average, p99, max);
            PerfAutotestCosts.Emit(active.Id, count, writer);
            if (comparing && comparePass == 0 && count > 0)
            {
                offAverage = average;
                offP99 = p99;
                offFrames = count;
                comparePass = 1;
                PerfAutotestCosts.Snapshot();
                active.Apply!(true);
                note = "pass=on. " + PerfAutotestLoad.Note;
                BeginWarmup();
                return;
            }

            if (comparing && comparePass == 1 && offFrames > 0 && count > 0)
            {
                WriteDelta(average, p99);
                PerfAutotestCosts.EmitDelta(active.Id, writer);
            }

            PerfOverrides.Reset();
            PerfLateStage.ToggleHud(false);
            PerfHostChecks.Reset(active.Id == "host-after" || active.Id == "host-items");
            // Only consecutive rows for the same load can share the current frame and probe data.
            if (automatic && captureLoad)
            {
                string source = active.Id;
                while (queueIndex < queueCount)
                {
                    PerfSystem next = PerfAutotestCatalog.Systems[queue[queueIndex]];
                    if (next.Kind != PerfSampleKind.StageLoad || next.Scene != active.Scene)
                    {
                        break;
                    }

                    queueIndex++;
                    active = next;
                    note = "same stage-load sample as " + source;
                    WriteCurrent(average, p99, max);
                    PerfAutotestCosts.EmitLast(next.Id, writer);
                }
            }

            captureLoad = false;
            Advance();
        }

        private void WriteCurrent(float average, float p99, float max)
        {
            if (active == null)
            {
                return;
            }

            line.Clear();
            line.Append(active.Id);
            line.Append(": ");
            if (count <= 0)
            {
                line.Append("no frames. 1% is not defined.");
            }
            else
            {
                line.Append(average.ToString("0.00", CultureInfo.InvariantCulture));
                line.Append(" ms/frame average, ");
                line.Append(p99.ToString("0.00", CultureInfo.InvariantCulture));
                line.Append(" ms/frame 1% (");
                line.Append(count.ToString(CultureInfo.InvariantCulture));
                line.Append(" frames), max ");
                line.Append(max.ToString("0.00", CultureInfo.InvariantCulture));
            }

            line.Append(". scene=");
            line.Append(SceneManager.GetActiveScene().name);
            line.Append(" requested=");
            line.Append(active.Scene.Length == 0 ? "current" : active.Scene);
            line.Append(" gate=");
            line.Append(active.Gate());
            line.Append(" mode=");
            line.Append(automatic ? "automatic" : "semi-automatic");
            if (note.Length > 0)
            {
                line.Append(". ");
                line.Append(note);
            }

            WriteResult(line.ToString());
        }

        private void WriteResult(string text)
        {
            results.Add(text);
            RORO.GlobalLogger?.LogInfo(text);
            if (writer != null)
            {
                writer.WriteLine(text);
                writer.Flush();
            }
        }

        private void Stats(out float average, out float p99, out float max)
        {
            double sum = 0d;
            max = 0f;
            for (int i = 0; i < count; i++)
            {
                float ms = samples[i];
                sum += ms;
                if (ms > max)
                {
                    max = ms;
                }
            }

            average = count > 0 ? (float)(sum / count) : 0f;
            p99 = count > 0 ? Percentile(0.99f) : 0f;
        }

        // Same rank as HitchWatch: ceil((n - 1) * fraction) on the sorted sample.
        private float Percentile(float fraction)
        {
            Array.Copy(samples, scratch, count);
            Array.Sort(scratch, 0, count);
            int rank = (int)Math.Ceiling((count - 1) * fraction);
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

        private void OpenLog()
        {
            CloseLog();
            try
            {
                string directory = System.IO.Path.Combine(Paths.BepInExRootPath, "PerfAutotest");
                Directory.CreateDirectory(directory);
                logPath = System.IO.Path.Combine(
                    directory,
                    "PerfAutotest_" + (reportId.Length > 0 ? reportId :
                        DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss-fff", CultureInfo.InvariantCulture)) + ".txt");
                writer = new StreamWriter(logPath, false, new UTF8Encoding(false));
                writer.WriteLine("ROR-O Dev stand " + ModVersionInfo.Value);
                if (phase != Phase.Regression)
                {
                    writer.WriteLine("Average and 1% are ms/frame. 1% is the 99th percentile of that sample.");
                    writer.WriteLine("Buckets and probes are average/1% ms/frame. Calls are average/1% per frame.");
                }

                writer.Flush();
            }
            catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException)
            {
                writer = null;
                logPath = null;
                RORO.GlobalLogger?.LogError("Perf autotest could not open its file: " + exception.Message);
            }
        }

        private void CloseLog()
        {
            if (writer == null)
            {
                return;
            }

            StreamWriter log = writer;
            writer = null;
            log.Dispose();
        }
    }
}
#endif
