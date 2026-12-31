# ROR-O

ROR-O is a performance-focused mod for Risk of Rain 2. It reduces unnecessary work across the UI, damage numbers, character animation, effects, gameplay systems, and multiplayer networking.

The mod focuses on avoiding repeated updates, reusing existing data, and skipping work that is not currently needed.

## UI and Menus

- Reduces unnecessary refreshes of lobby lists, player icons, and survivor availability checks.
- Reuses downloaded Steam avatars instead of repeatedly rebuilding their textures.
- Avoids rebuilding chat history and inventory displays when their contents have not changed.
- Reduces repeated setup work when updating scoreboard entries.
- With Looking Glass installed, reuses previously generated item descriptions and avoids rewriting buff timer text when its displayed value has not changed.

## Damage Numbers

In crowded fights, ROR-O adaptively reduces the number of ordinary damage numbers being spawned.

Important damage indicators are preserved by default, including critical hits, healing, weak-point hits, sniper hits, luminous hits, and knockback hits. The most aggressive profile can also reduce the number of critical damage indicators.

Already spawned damage numbers continue animating normally.

## Animation and IK

- Dynamic Bone simulation runs less frequently for distant or off-screen characters.
- Recently off-screen characters retain normal update frequency briefly before reduced updates begin.
- Some Dynamic Bone simulation work can be processed through background jobs.
- Generic IK updates less frequently while its character is off-screen and returns to normal updates when visible again.

These optimizations preserve normal update behavior for characters that are visible and close to the camera.

## Gameplay and Effects

- Monster assets, including boss assets, are prepared ahead of time across multiple frames instead of doing all preparation at once.
- Distant or off-screen effects can have their secondary particles and optional lights disabled.
- The main effect continues running. Only its optional visual components are affected.
- **Reuse Trail Mesh Buffers** keeps arrays for the lifetime of each trail. It is enabled by default and can be switched independently of the Effects preset.
- Several effect-spawning operations reuse existing data and references to avoid unnecessary repeated work.

Effect prewarming and additional pool-retention options are available but are not enabled in a fresh configuration by default.

## Networking

ROR-O reduces repeated work when preparing character and projectile position updates. Network snapshots are prepared when an update is due instead of being rebuilt unnecessarily on every physics step.

For client-side Steam networking, packet sending and receiving can run in a background thread. Packet processing and game-side handling remain on the main thread. The Steam game-server connection continues to use the main thread.

If the background thread cannot be started or stops working, client Steam networking falls back to the main thread.

## Additional Optimizations

ROR-O also reduces repeated component lookups, hierarchy searches, and UI updates across various gameplay systems.

Previously retrieved references and unchanged data can be reused instead of being searched for or rebuilt repeatedly.

## Performance

<!-- Future frame-time performance graphs will be added here. -->

## Compatibility

Mods that add or modify survivors, monsters, items, effects, or UI elements may interact with ROR-O's optimizations in ways that have not been tested.

## Installation

Install ROR-O with a mod manager into a profile that already has BepInEx.

BepInExPack is not required.

For manual installation, place `ROR-O.dll` in:

```text
BepInEx/plugins/ror-o/
```

## Configuration

Settings are saved in:

`BepInEx/config/net.sixik.plugin.roro.cfg`

Configuration sections include General, Damage Numbers, Dynamic Bones, Generic IK, Spawns, Effects, Network, Navigation, Inventory, and Profiler.

Several optimization categories provide presets:

- **Lossless** — prioritizes preserving the original behavior.
- **Performance** — balanced performance-oriented settings.
- **Potato** — more aggressive optimizations, which may reduce visual updates.
- **Custom** — allows individual settings to be configured.

A fresh installation starts on **Performance** in all five categories. Selecting a preset applies its settings immediately. A manual edit selects **Custom** unless the resulting values match another preset. For manual file edits set the section's Profile to Custom as well. The cap sliders keep the three thresholds in ascending order.

| Category | Lossless | Performance | Potato |
| --- | --- | --- | --- |
| Damage Numbers | Show every hit | Sample ordinary hits under load | Sample earlier, including ordinary critical hits |
| Dynamic Bones | Every visible frame | Every 2nd frame from 18 m, every 4th from 40 m | Every 3rd frame from 12 m, every 8th from 22 m |
| Generic IK | Every 2nd offscreen frame after 20 frames | Every 4th after 4 frames | Every 15th after 1 frame |
| Spawns | Include bosses, wait out long frames | Include bosses, continue after long frames | Skip extra boss preloads, wait out long frames |
| Effects | Keep secondary effects | Cull offscreen or beyond 55 m | Cull offscreen or beyond 30 m |

None of these presets forces extra effect pools, active copies or shader draws. **Warm Peak Copies** limits prebuilt copies for each observed effect. Zero only preloads prefabs and 20 replaces the old full-peak checkbox. **Active Parked Copies** limits how many hot copies can stay active across pools.

**Warm Effect Shaders** is experimental and requires **Warm Effect Prefabs**. It submits hidden draws that cost CPU time. A draw can complete without compiling a new shader variant, so this stays off by default.

Older files can contain unused `Custom ...` keys and effect limits such as `Warm Instances` and `Asset Loads Per Frame`. Edit the current settings in Risk of Options. **Warmup Pace** controls per-frame work for both effect and stage prewarming.

### Multiplayer experiments

For a first run use **Immediate** snapshot reads and **Transform** character poses. Leave **Skip Clean UNet Update** off. Old experimental choices migrate on upgrade, so an existing configuration may differ from these defaults.

- **Experimental Snapshot Reads** combines the parallel and overlap switches. Parallel batches transform reads at the end of fixed scripts. Overlap postpones the wait until just before physics. Scheduling jobs can cost more than reading the transforms directly.
- **Experimental Character Pose** selects one position source. Motor reads the position stored by the character motor. Simulated can send a position one physics step ahead of the interpolated pose. Both can miss later transform writes.
- **Experimental Skip Clean UNet Update** skips a network identity when all its sync bits are clear. Leave it off when testing other mods that change network serialization.
- **Experimental Skip Local Character Snapshots** skips the host's own copy of character position packets. Ready remote clients still receive the same payload and channel. Leave it off if another mod observes local character packets.
- **Experimental Shared AI Goal Lookup** in Navigation reuses a destination node for ordinary monsters with the exact same target point, graph and hull within one navigation step. The game computes each route individually. Bosses and champions keep the original search.
- **Experimental Navigation Budget** in Navigation starts at most one new ordinary monster route per navigation step. The oldest waiting request gets priority. Monsters can take longer to react in a crowd. Bosses and champions are exempt.
- **Experimental Skip Empty Equipment** in Inventory avoids cooldown and charge calculations for a single empty equipment slot. Occupied slots and inventories with extra slots or sets keep the original update. Disable this if another mod needs cooldown callbacks on empty inventories.

All four host options default to off and stay independent of presets. Test one at a time on the host. The budget reduces opportunities for Shared AI Goal Lookup to reuse a destination.

If Risk of Options is installed, ROR-O settings are available through its configuration menu.

## Credits

### Code
- **DeusSixik** — main developer. Review, and guy how know the code runs)))
- **Krupter** (Ксения Мазерати) — bugs, profilers, and debugging.

### Testing
- **Дарья Литовская** — plays almost every day to help debug. Several hundred hours...
- **Solderyn** — runs the measurements
- **Arisa** — playtesting

### Art
- **Samuel** — Aboba-art

## Contributing

Issues and merge requests are welcome. People who help that way are listed here.

- Your name. Open an issue or a merge request.

## Source

[GitHub Repository](https://github.com/DeusSixik/ROR-O)

Build instructions are available in [DEVELOPMENT.md](https://github.com/DeusSixik/ROR-O/blob/main/DEVELOPMENT.md).

## License

GNU General Public License v3. See `LICENSE.txt`.

## Support

[Boosty](https://boosty.to/sixik)