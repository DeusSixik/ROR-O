# Building ROR-O

Close the game when the plugin file in the profile is in use. From the repository root:

```text
dotnet build ROR-O/ROR-O.csproj -c Debug
```

The build looks for a Steam install, and for profiles under r2modman and Thunderstore Mod Manager. It also reads Gale config files for profile paths. The first success writes gitignored `ROR-O/roro.user.props`, and later builds reuse it. The profile used to compile must contain `LookingGlass.dll`. Looking Glass is optional in a player profile.

When several profiles are found:

```text
dotnet build ROR-O/ROR-O.csproj -c Debug -p:ProfileDir="D:\profiles\my-profile"
```

A unique profile name is enough. Profiles outside AppData need `ProfileRoot`, or a copy of `ROR-O/roro.user.props.example`. Interactive choice:

```text
powershell -File ROR-O/resolve-paths.ps1 -Ask
```

A Debug build copies `ROR-O.dll` into the profile. If a copy is already under `BepInEx/plugins`, that folder is updated. Otherwise the copy goes to `BepInEx/plugins/ROR-O`. A Release build also writes `ROR-O/bin/Release/netstandard2.1/ROR_O-v` plus the version. The version is `mod_version` in `version.properties`. The build uses it for the plugin, the assembly, the ZIP name, and the manifest inside the ZIP. `manifest.json` in the repository is the template. Use `-p:DeployOnBuild=false` to skip the copy.

Put the compile-time DLLs in `otherMods/game/`, `otherMods/unity/`, `otherMods/wwise/`, and `otherMods/bepinex/`, and keep `LookingGlass.dll` directly under `otherMods/`. With `RoR2.dll`, `Assembly-CSharp.dll`, `BepInEx.dll`, and `0Harmony.dll` in that bundle, the project builds from the bundle alone. If the bundle is incomplete, the build uses the Steam and profile search above.

Pushing a `version.properties` change to `main` runs GitHub Actions on a GitHub-hosted Windows runner. If the matching `v` tag does not exist, the workflow checks the DLL bundle, builds the mod, creates the tag, and publishes a GitHub Release. A release can also be started from the Actions tab.

## Dev stand (Debug only)

Use a separate mod-manager profile with one installed `ROR-O.dll`, a working BepInEx Doorstop loader and disk logging enabled. Start Steam and close the game. Check the absolute `GameDir` and `ProfileDir` in `ROR-O/roro.user.props`. If you build from the DLL bundle, create that file from `roro.user.props.example` or run the path resolver above.

Build the current checkout each time you switch revisions. From the repository root run

```powershell
dotnet build ROR-O/ROR-O.csproj -c Debug -p:DeployOnBuild=false
powershell -NoProfile -ExecutionPolicy Bypass -File tools/dev-stand.ps1 -CheckOnly
```

`-CheckOnly` checks the paths, Debug binary, plugin count and system IDs without starting the game. A run temporarily replaces the profile DLL, passes the profile preloader to Doorstop on the command line, then restores the original DLL on exit. It leaves `doorstop_config.ini` alone. The default timeout is 720 seconds. On timeout the launcher stops only the process it started. If the shell itself is terminated, recover the saved DLL from `BepInEx/ROR-O.<run-id>.bak` with the game closed.

To check packaging and the report validator offline, build Debug as above and run

```powershell
dotnet build ROR-O/ROR-O.csproj -c Release -p:DeployOnBuild=false
powershell -NoProfile -ExecutionPolicy Bypass -File tools/test-dev-stand.ps1
```

The offline tests inspect the DLL inside the ZIP and exercise the validator with synthetic reports and logs. They require neither Steam nor a local game profile when the reference bundle is complete.

### Regression checks for PR #37

Run the checks first on the stand branch based on `main`. Repeat on a disposable local branch that includes the stand and the PR. For example, from the clean stand branch run

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File tools/dev-stand.ps1 -Systems regression-37
git fetch origin refs/pull/37/head
git switch -c test/check-pr-37
git merge --no-edit FETCH_HEAD
dotnet build ROR-O/ROR-O.csproj -c Debug -p:DeployOnBuild=false
powershell -NoProfile -ExecutionPolicy Bypass -File tools/dev-stand.ps1 -Systems regression-37
```

The first run should expose the bugs on the unfixed revision. The second should pass all six checks. This suite runs alone at the title screen. It uses temporary objects and synthetic avatar callbacks. It checks the following behavior.

| Check | Expected result |
| --- | --- |
| `never-visible-bone`, `never-visible-ik` | Each unseen component skips at least one of two consecutive frames with throttling enabled. |
| `skipped-bone-pose` | Calling `PreUpdate` on a skipped frame preserves the displaced bone. |
| `secondary-particles` | Only the previously playing particle system resumes after culling. |
| `avatar-request` | The request discards the previous texture and delivers the new one to both callbacks. |
| `radial-cache` | A fresh owner misses, a repeated query hits, a radius change invalidates the entry and the cache uses the project's weak-key cleanup mechanism. |

For end-to-end coverage, also switch users in a real lobby while avatars load and inspect retained objects after repeated radial force destruction and garbage collection. The synthetic checks do not measure Steam latency or prove that the GC reclaimed a particular object.

### Performance runs

Use the same profile, resolution and settings on both revisions. Automatic runs enable cheats, can start a local host, change stages, grant items, make the player invulnerable and spawn a crowd. Use a disposable session. Restart the game before normal play.

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File tools/dev-stand.ps1 -Systems generic-ik,dynamic-bone-throttle,dynamic-bone-jobs,effect-cull
powershell -NoProfile -ExecutionPolicy Bypass -File tools/dev-stand.ps1 -Systems sphere-search -TimeoutSec 900
```

Use comma-separated IDs from [the catalog](ROR-O/debug/PerfAutotestCatalog.cs). The queue runs in catalog order. Rows with an `IsOn` reader and an `Apply` override compare off and on against the same load. Overrides live in memory and clear on completion, failure or stop. Rows without switches record one sample. Stage-load rows for the same scene share a capture and identify its source. To compare startup settings, repeat the load with a separate configuration. A local run cannot exercise a remote Steam peer.

A command-line run disconnects its local host before quitting to allow pending audio callbacks to finish. Wait for the launcher to exit. The report ends with `result=passed` when the samples and functional checks pass, before the game shuts down. A nonzero game exit code still fails the run. Inspect the game log and the end of `Player.log` for shutdown errors.

For interactive use with a deployed Debug DLL, press **F8** to select rows. **Automatic** requires an offline start. **Semi-automatic** leaves travel and load to you. Follow the prompt and press **F9** to sample. A selected stage load can also start recording on scene arrival. **F10** stops the queue. Legacy Debug launches can still read a one-shot `BepInEx/PerfAutotest/autostart.txt` with one ID per line.

### Stage prewarm and Steam P2P

Run with **Prewarm Stage Spawns** and **Threaded Steam P2P** enabled.

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File tools/dev-stand.ps1 -Systems spawn-prewarm,asset-load-ahead,network-animator,steam-p2p
```

- Check `Stage spawn prewarm finished` and `Dev stand asset batch released` in the game log. The latter counts typed load attempts and references that reused an existing request, including repeats within one skin set. Check for load failures separately. On a second stage, verify that monsters common to both stages still finish prewarming.
- The animator comparison should report both vanilla and patched samples. Use a moving player with a networked animator to verify animation delivery on another client.
- Compare `Dev stand Steam P2P` polls with elapsed milliseconds at shutdown. This includes every channel. The worker requests 16 ms between idle gameplay polls and 2 ms during traffic and for one second afterwards. Timer granularity affects the actual interval.
- For the multiplayer check, host a Steam lobby, join from a second machine, play through a stage change, disconnect and rejoin. Check that the second player spawns once, movement resumes and the worker shuts down without a timeout. Confirm nonzero sent and received counts on the client and inspect any rejected packets.

### Preset and experimental checks

Run these with the Debug stand. The automatic launcher disables config writes while the test plugin is loaded. A normal launch can migrate old keys, so keep a copy of the config before comparing versions.

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File tools/dev-stand.ps1 -Systems settings-profiles,effect-checks,parallel-snapshots,trail-mesh,skip-clean-unet,effect-cull -TimeoutSec 900
```

- **settings-profiles** selects each preset, edits a value, verifies detection and restores all five groups. It also checks the two ends of the particle-cap range.
- **effect-checks** uses a pooled explosion and verifies idle counts of 1, 2 and 2 with no outstanding checkouts. It submits one hidden shader draw. A completed render does not show whether the driver compiled a new shader variant.
- **parallel-snapshots** compares direct and job reads of the same transforms, checks the fixed-loop order and reports the number of motors with different positions. An overlap hook with no intervening work offers little opportunity to hide latency.
- **trail-mesh** compares geometry, colors, UVs, indices and bounds against the original mesh after growth and shrinkage. Both passes rebuild a 32-point trail 32 times per frame.
- **skip-clean-unet** checks a clean identity and a dirty bit on its last behaviour. The live comparison also includes normal stage traffic.
- **effect-cull** uses 96 looping secondary particle systems beyond the maximum cutoff. It checks that 96 are playing with culling off and zero with culling on. They always simulate when playing. This isolates the cost of updating distant particles. It does not measure typical GPU savings or exercise sound and spawn work.
- Lines beginning with `check` describe isolated calls before the frame sample. Managed allocation counters can be unavailable on Unity Mono. A lack of allocation data cannot establish zero allocation.

For a multiplayer control run, copy [net.sixik.plugin.roro.cfg](tools/multiplayer-control/net.sixik.plugin.roro.cfg) to `BepInEx/config/` in a separate test profile on both machines with the game closed. Replace the test config as a whole to avoid legacy flags migrating into the control run. It selects Performance in all five sections, turns on the network overlay, frame graph and Hitch Watch at 60 FPS, and leaves Mono Profiler off. Use the same Hitch Watch target throughout the comparison.

Start with Immediate, Transform and Skip Clean UNet Update off. Change one setting at a time on the authority. Compare the host and a remote client's view of dashes, jumps, teleports, projectile hits and idle-to-moving transitions. Use Transform with Parallel and Overlap so character reads actually enter the batch. Use Immediate to compare Motor and Simulated separately. Repeat after a stage transition and a reconnect. Save the logs from both machines.

### Experimental host cost checks

Build Debug with deployment disabled, then run the complete sequence on the offline stand.

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File tools/dev-stand.ps1 -Systems host-before,host-snapshots,path-goal,host-after,host-items -TimeoutSec 900
```

- `host-before` pauses combat director spawns until `host-after` or cleanup. Both rows wait for the same empty scene and count active renderers, lights and animators outside the timed sample. Compare the same camera, stage and player. The harness removes its crowd without simulating an entire campaign.
- `host-snapshots` feeds 32 extra host-owned snapshots per frame through the game's queue. It checks the local copy count in both modes and uses test connections to check ready recipients, bytes and channel. Remote transport and movement still need a live test.
- `path-goal` verifies boss and champion exclusions and invalidates four test paths to one common point per frame, alternating heights of 135 m and 360 m. The test amplifies a rare situation. Lookup and reuse counts include warmup. Compare the full `exp.AI.PathRequest` and `exp.NodeGraphNavigation.UpdateAgents` timings. Moving destination lookup outside `ComputePath` lowers its reported cost even if the request takes just as long.
- `host-items` measures the same survivor before and after attaching up to 50 common and uncommon item visuals through CharacterModel. It requires at least 20 added displays and zero enemies. It changes no inventory or gameplay effects and restores the displays from inventory. This isolated cost check is exclusive to the Debug stand.

For live play, leave both new options off for the control. Change one option at a time on the host. Test a remote vanilla client with a moving host and a moving remote owner. Repeat with a second remote observer when possible. Check stage changes and reconnects. For navigation, compare airborne and grounded targets, blocked routes, gates and bosses. The host keeps the original network packet format. Mods that listen for the host's local copy can behave differently.

With Hitch Watch enabled, save the CSV on both machines. Hold a fixed view for at least 40 seconds after charging and clearing enemies. Repeat on a later visit to the same stage. Record the player count, survivor, equipment, active items, mods and settings. Read the logs locally with Node.js.

```powershell
node tools/test-host-cost.mjs
node tools/host-cost.mjs "G:\program\steam\steamapps\common\Risk of Rain 2" "<profile>\BepInEx\HitchWatch"
```

The tool reads matching CSVs directly inside each directory or accepts individual files. It weights main-thread Mono totals by rendered frames. A server sample requires at least 300 frames and more than 0.9 server updates per frame. Steam sends indicate traffic. Body activity is a proxy for scene load. Method costs include callees and overlap. Raw frame percentiles cannot be recovered from Mono totals or by averaging rolling Hitch Watch percentiles.

Hitch Watch summary `detail` records microseconds and calls per accepted frame. The experimental navigation timer covers one complete batch including unused slots. Older per-agent counts include inactive handles. The `exp_*` columns count objects at the end of a window. Stage clears and charge state use -1 when unavailable. Navigation slots include inactive capacity. Player displays count attached prefabs on living player models, including equipment. A missing model or display list gives -1. Remote peers count ready nonlocal connections. Compare charged samples with zero monsters, bosses and projectiles separately from legacy Bazaar visits. Endpoint counts cannot certify an entire interval as idle. Camera timings include waits and post-processing.

### Reading results

The launcher prints the exact path under `BepInEx/PerfAutotest/PerfAutotest_<run-id>.txt`. Keep a copy of `BepInEx/LogOutput.log` before launching the next run. A failed or incomplete run exits nonzero. Recheck a saved report without starting the game using the original system list and `-Report "path\to\PerfAutotest_<run-id>.txt"`. Add `-LogPath "path\to\LogOutput.log"` to verify the matching completion marker and check for rejected commands during measurement.

- Verify the actual `scene`, requested stage, gate and load. Live automatic samples target 400 frames and require at least 300. If 18 seconds elapse first, sampling continues until the minimum is reached. The safety timeout is 120 seconds per pass including warmup.
- Heavy loads target 100 bodies and require at least 80 live bodies at the end of each sample. The IK, bone, damage-number and effect workloads disable AI on their spawned crowd to limit extra combat and summons. Look for `crowd-ai=off` when comparing reports. Normal stage spawns can still change.
- For comparisons, require both `pass=off` and `pass=on`, distinct gates and a `delta` row. Times are milliseconds per frame. The `1%` column is p99 frame time. Delta is on minus off, so a negative delta means less time. A near-zero delta is inconclusive.
- `buckets`, `probes` and `shift` show where time and call counts changed. A completed timing sample alone does not demonstrate a functional fix.
- The launcher warns separately about errors anywhere in the game log, including during startup or shutdown. Check the stack traces before drawing conclusions from the timings.

Keep all stand sources under `ROR-O/debug/` and guard every integration point with `#if DEBUG` and a Dev-only comment. Add a catalog row, representative load and validation for each new comparison. Release excludes the directory and packages only the player plugin, manifest, icon and README. Build Release with `-p:DeployOnBuild=false` when checking the package beside a dev profile.

## Contributing

Issues and pull requests are welcome. People who help that way are listed in the README.

- Your name. Open an issue or a pull request.
