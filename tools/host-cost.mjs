// Experimental offline analysis. Only read CSV files passed by the developer.
import { readFileSync, readdirSync, statSync } from 'node:fs';
import { join, basename, resolve } from 'node:path';

const paths = process.argv.slice(2).map(p => resolve(p));
if (!paths.length) throw new Error('Pass MonoProfilerOutput or HitchWatch CSV files or their directories.');
const files = new Set(paths.flatMap(p => statSync(p).isDirectory()
    ? readdirSync(p).filter(n => /^(MonoProfilerOutput|HitchWatch)_.*\.csv$/i.test(n)).map(n => join(p, n))
    : [p]));
const methods = {
    frames: 'RoR2.RoR2Application:LateUpdate',
    steps: 'RoR2.RoR2Application:FixedUpdate',
    bodies: 'RoR2.CharacterBody:FixedUpdate',
    loop: 'UnityEngine.Networking.NetworkCallbacks:LateUpdate',
    server: 'UnityEngine.Networking.NetworkServer:InternalUpdate',
    objects: 'UnityEngine.Networking.NetworkServer:UpdateServerObjects',
    local: 'UnityEngine.Networking.LocalClient:ProcessInternalMessages',
    steam: 'RoR2.Networking.SteamNetworkConnection:TransportSend',
    pack: 'RoR2.Networking.CharacterNetworkTransformManager:ProcessQueue',
    snapshot: 'RoR2.Networking.CharacterNetworkTransform:BuildSnapshot',
    projectile: 'RoR2.Projectile.ProjectileNetworkTransform:MyFixedUpdate',
    ai: 'RoR2.CharacterAI.BaseAI:ManagedFixedUpdate',
    path: 'RoR2.Navigation.NodeGraph:ComputePath',
    nearest: 'RoR2.Navigation.NodeGraph:FindClosestNodeWithRaycast'
};
const ids = new Map(Object.entries(methods).map(([id, name]) => [name, id]));
const mono = [], windows = [];
const cleared = w => w.exp_charged === '1' && w.exp_monsters === '0'
    && w.exp_bosses === '0' && w.exp_projectiles === '0' && +w.exp_peers > 0;
for (const file of files) {
    const lines = readFileSync(file, 'utf8').replace(/^\uFEFF/, '').split(/\r?\n/);
    const header = lines[0];
    if (header.startsWith('"Thread","Call count","Method name","Total runtime (ns)"')) {
        const dump = { file: basename(file) };
        for (const line of lines) {
            if (!line.startsWith('0,')) continue;
            const match = /^0,(\d+),"(.+)",(\d+),\d+,\d+$/.exec(line);
            if (!match) continue;
            const name = match[2].split(' (')[0].replace(/^\(wrapper dynamic-method\) /, '')
                .replace(/^.*:DMD<([^>]+)>.*$/, '$1').replace('::', ':');
            const key = ids.get(name);
            // A Harmony wrapper can include the original. Never add both rows.
            if (key && (!dump[key] || +match[3] > dump[key].ns)) {
                dump[key] = { calls: +match[1], ns: +match[3] };
            }
        }
        if (dump.frames?.calls >= 300 && dump.server?.calls > 0.9 * dump.frames.calls) mono.push(dump);
    } else if (header.startsWith('kind,t_s,players,bodies,host,stage,')) {
        const keys = header.split(',');
        let previous, before;
        for (const line of lines) {
            if (!line.startsWith('summary,')) continue;
            const fields = line.split(',');
            const w = Object.fromEntries(keys.map((k, i) => [k, fields[i]]));
            if (w.host === '1' && +w.players >= 2 && +w.frames >= 300 && previous?.stage === w.stage
                && before?.stage === w.stage && previous.players === w.players && Math.abs(w.t_s - previous.t_s - 10) < 1) {
                for (const [, name, us] of (w.detail || '').matchAll(/([^;|:]+):(\d+)/g)) w[name] = +us / 1000;
                const charged = cleared(w) && cleared(previous) && w.exp_stage_clear === previous.exp_stage_clear
                    && w.exp_peers === previous.exp_peers && previous.host === '1';
                windows.push({ ...w, file, charged });
            }
            before = previous;
            previous = w;
        }
    } else {
        console.warn('Unrecognized header in', file);
    }
}

const sum = (rows, f) => rows.reduce((s, r) => s + f(r), 0);
const round = x => Number(x.toFixed(4));
if (mono.length) {
    const traffic = mono.filter(d => d.steam?.calls > 0 && d.steps?.calls > 0 && d.bodies?.calls > 0);
    const fields = ['loop', 'objects', 'local', 'pack', 'snapshot', 'projectile', 'ai', 'path', 'nearest'];
    console.log('Main thread, inclusive ms/frame. Separate columns overlap. No frame percentiles in Mono CSV.');
    console.log('Missing methods count as zero. Body activity is CharacterBody.FixedUpdate calls per simulation step.');
    console.log(['selection', 'dumps', 'frames', ...fields].join('\t'));
    function describe(label, rows) {
        const n = sum(rows, r => r.frames.calls);
        if (!n) return;
        console.log([label, rows.length, n, ...fields.map(k => round(sum(rows, r => r[k]?.ns ?? 0) / n / 1e6))].join('\t'));
    }
    describe('server', mono);
    describe('Steam sends', traffic);
    for (const [low, high] of [[0, 10], [10, 30], [30, Infinity]]) {
        describe('Steam ' + low + (high === Infinity ? '+' : '..<' + high), traffic.filter(d => {
            const activity = d.bodies.calls / d.steps.calls;
            return activity >= low && activity < high;
        }));
    }
    for (const key of ['loop', 'path']) {
        const ranked = mono.filter(d => d[key]).sort((a, b) => b[key].ns / b.frames.calls - a[key].ns / a.frames.calls);
        if (ranked.length) describe(ranked[0].file, ranked.slice(0, 1));
    }
}
if (windows.length) {
    console.log('HitchWatch host summaries, 2+ players. All timings are weighted means in ms/frame. p99_ms is a rolling estimate.');
    console.log('Charged samples require two clear endpoints. Counts are frame-weighted averages of window endpoints.');
    console.log('Legacy Bazaar visits have no enemy census. Missing measurements are marked with a dash.');
    const metrics = ['frame_ms', 'fixed_ms', 'late_ms', 'n.scene', 'n.uicam', 'exp.NetworkCallbacks.LateUpdate',
        'exp.AI.PathRequest', 'exp.Inventory.RefreshInventoryStateServer', 'exp_network_objects', 'exp_projectiles', 'exp_vfx', 'exp_nav_slots', 'exp_player_displays',
        'exp_allies', 'exp_pickups', 'exp_item_types'];
    console.log(['log', 'scene', 'players', 'stage_clear', 'run_minute', 'frames', ...metrics].join('\t'));
    const groups = new Map();
    for (const w of windows) {
        const legacy = w.exp_charged === undefined && w.stage === 'bazaar' && +w.bodies < 14 && +w.frame_ms < 50;
        if (!w.charged && !legacy) continue;
        const key = [w.file, w.stage, w.players, w.exp_stage_clear ?? '-', Math.floor(w.run_s / 60)].join('\t');
        if (!groups.has(key)) groups.set(key, []);
        groups.get(key).push(w);
    }
    for (const [key, rows] of groups) {
        const frames = sum(rows, r => +r.frames);
        console.log([key, frames, ...metrics.map(k => rows.every(w => w[k] !== undefined && w[k] !== '')
            ? round(sum(rows, r => +r[k] * +r.frames) / frames) : '-')].join('\t'));
    }
}
if (!windows.length && !mono.length) console.warn('No qualifying server samples. A local stand run has no remote players.');
