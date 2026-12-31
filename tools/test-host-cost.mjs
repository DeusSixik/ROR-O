// Offline fixtures for the experimental host profiler. No game files required.
import { strict as assert } from 'node:assert';
import { execFileSync } from 'node:child_process';
import { mkdtempSync, rmdirSync, unlinkSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { fileURLToPath } from 'node:url';

const parser = fileURLToPath(new URL('host-cost.mjs', import.meta.url));
const dir = mkdtempSync(join(tmpdir(), 'ror-o-host-'));
const fixtures = [];
function fixture(name, rows) {
    const file = join(dir, name);
    writeFileSync(file, rows.join('\r\n'));
    fixtures.push(file);
    return file;
}

try {
    // The same call appears in the wrapper and the original. Exclude thread 1.
    const mono = fixture('MonoProfilerOutput_1.csv', [
        '"Thread","Call count","Method name","Total runtime (ns)","Self","Max"',
        '0,400,"RoR2.RoR2Application:LateUpdate ()",400,1,1',
        '0,400,"UnityEngine.Networking.NetworkServer:InternalUpdate ()",400,1,1',
        '0,400,"UnityEngine.Networking.NetworkCallbacks:LateUpdate ()",400000000,1,1',
        '0,400,"(wrapper dynamic-method) UnityEngine.Networking.NetworkCallbacks:DMD<UnityEngine.Networking.NetworkCallbacks::LateUpdate> ()",800000000,1,1',
        '1,400,"UnityEngine.Networking.NetworkCallbacks:LateUpdate ()",4000000000,1,1'
    ]);
    // Only rows 3 and 4 have two consecutive clear endpoints. Row 4 has twice as many frames.
    fixture('HitchWatch_1.csv', [
        'kind,t_s,players,bodies,host,stage,run_s,frames,frame_ms,detail,exp_charged,exp_monsters,exp_bosses,exp_projectiles,exp_peers,exp_stage_clear,exp_allies,exp_pickups,exp_item_types',
        ...[1, 1, 0, 0, 0, 1].map((count, i) => [
            'summary', 10 * i, 2, 4, 1, 'golemplains', 10 * i, i === 4 ? 800 : 400, i,
            'n.scene:1500|exp.AI.PathRequest:101/1.00', 1, count, 0, 0, 1, 4, 12, 24, 70
        ].join(','))
    ]);
    const result = execFileSync(process.execPath, [parser, dir, mono], { encoding: 'utf8' });
    assert.ok(result.includes('server\t1\t400\t2\t'));
    assert.ok(result.includes('golemplains\t2\t4\t0\t1200\t3.6667\t-\t-\t1.5\t-\t-\t0.101\t'));
    assert.ok(result.trimEnd().endsWith('\t12\t24\t70'));
    console.log('Host profiler checks passed.');
} finally {
    for (const file of fixtures) unlinkSync(file);
    rmdirSync(dir);
}
