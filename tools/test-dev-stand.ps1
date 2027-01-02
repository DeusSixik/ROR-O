# Offline checks for the Debug stand. No game, mod manager or local path configuration required.
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$launcher = Join-Path $PSScriptRoot 'dev-stand.ps1'
$debug = Join-Path $root 'ROR-O\bin\Debug\netstandard2.1\ROR-O.dll'
$release = Join-Path $root 'ROR-O\bin\Release\netstandard2.1'
$version = (Get-Content -LiteralPath (Join-Path $root 'version.properties') | ConvertFrom-StringData).mod_version

Add-Type -AssemblyName System.IO.Compression.FileSystem
$zip = [IO.Compression.ZipFile]::OpenRead((Join-Path $release "ROR_O-v$version.zip"))
try {
    $dll = $zip.GetEntry('plugins/ror-o/ROR-O.dll')
    if (!$dll -or ($zip.Entries.FullName -match '(?i)\.ps1$|autotest|dev-stand|regression')) {
        throw 'Unexpected contents in the Thunderstore ZIP.'
    }
    $reader = New-Object IO.BinaryReader($dll.Open())
    try { $bytes = $reader.ReadBytes($dll.Length) } finally { $reader.Dispose() }
    $player = [Text.Encoding]::ASCII.GetString($bytes)
    $stand = [Text.Encoding]::ASCII.GetString([IO.File]::ReadAllBytes($debug))
    # The method name is stored in the metadata of each assembly that calls it.
    if ($player.Contains('TypeByName') -or $stand.Contains('TypeByName')) {
        throw 'Resolve patch targets in their own assembly. Harmony TypeByName can scan every loaded type.'
    }
    foreach ($name in 'PerfAutotest','PerfRegression','PerfOverrides','PerfExperimentChecks','PerfHostChecks','StandArchiveGuard','PerfLateStage','CheckProfiles','ArmCosts','ReleaseCosts','CopyPlayerLoop') {
        if (!$stand.Contains($name) -or $player.Contains($name)) { throw "Check the build guards for $name" }
    }
    # String literals live in the UTF-16 user string heap, which can start at either byte offset.
    foreach ($marker in 'Dev stand asset batch released', 'Dev stand Steam P2P') {
        $literal = [Text.Encoding]::ASCII.GetString([Text.Encoding]::Unicode.GetBytes($marker))
        if (!$stand.Contains($literal) -or $player.Contains($literal)) { throw "Check the build guards for $marker" }
    }
}
finally { $zip.Dispose() }

$id = [Guid]::NewGuid().ToString('N')
$report = Join-Path $root "ROR-O\obj\PerfAutotest_$id.txt"
$log = Join-Path $root "ROR-O\obj\Stand_$id.log"
$valid = @(
    'ROR-O Dev stand fixture'
    'generic-ik: 10 ms/frame average, 12 ms/frame 1% (400 frames), max 14. scene=golemplains requested=golemplains gate=off mode=automatic. pass=off. spawned 100, live=100'
    'generic-ik: 10 ms/frame average, 12 ms/frame 1% (400 frames), max 14. scene=golemplains requested=golemplains gate=on mode=automatic. pass=on. spawned 100, live=100'
    'generic-ik delta: +0.00 ms/frame average, +0.00 ms/frame 1%'
    'result=passed'
)
$events = @('Startup command cannot be used while cheats are disabled', 'Perf autotest measuring generic-ik.', "Perf autostart finished $id")

function Assert-StandRejected([string]$Expected, [string]$SystemId = 'generic-ik') {
    try { & $launcher -Systems $SystemId -Report $report -LogPath $log }
    catch {
        if ($_.Exception.Message -like "$Expected*") { return }
        throw
    }
    throw "Invalid report accepted. Expected $Expected"
}

try {
    Set-Content -LiteralPath $log -Value $events
    Set-Content -LiteralPath $report -Value @($valid[0], 'startup: ROR-O Awake 123.45 ms', $valid[4])
    & $launcher -Systems startup -Report $report
    Set-Content -LiteralPath $report -Value $valid
    Assert-StandRejected 'Missing or invalid Awake' 'startup'
    & $launcher -Systems generic-ik -Report $report -LogPath $log
    foreach ($systemId in 'settings-profiles','inventory-empty','path-budget','late-early','late-empty','late-inventory','late-hud','late-scrap','late-drones','late-loot','host-items','host-snapshots','path-goal','effect-checks','trail-mesh','skip-clean-unet','parallel-snapshots') {
        Set-Content -LiteralPath $report -Value ($valid.Replace('generic-ik', $systemId))
        if ($systemId -eq 'settings-profiles') {
            Assert-StandRejected 'Missing profile check' $systemId
        } else {
            Assert-StandRejected 'Missing functional check' $systemId
        }
    }
    foreach ($systemId in 'host-snapshots','path-goal','path-budget','inventory-empty') {
        $fixture = @($valid[0], "check $systemId passed, fixture") + $valid[1..4].Replace('generic-ik', $systemId)
        Set-Content -LiteralPath $report -Value $fixture
        if ($systemId -eq 'host-snapshots') {
            Assert-StandRejected 'Missing local packet' $systemId
        } elseif ($systemId -eq 'inventory-empty') {
            Assert-StandRejected 'Missing empty equipment' $systemId
        } elseif ($systemId -eq 'path-budget') {
            Assert-StandRejected 'Missing navigation budget' $systemId
        } else {
            Assert-StandRejected 'Missing distant path' $systemId
        }
    }
    foreach ($systemId in 'host-before','host-after') {
        Set-Content -LiteralPath $report -Value @($valid[0], $valid[1].Replace('generic-ik', $systemId), $valid[4])
        Assert-StandRejected 'Missing stage census' $systemId
    }
    Set-Content -LiteralPath $report -Value ($valid.Replace('generic-ik', 'effect-cull'))
    Assert-StandRejected 'Missing distant particle comparison' 'effect-cull'
    foreach ($case in @(
        @('400 frames', '299 frames', 'Short sample'),
        @('scene=golemplains', 'scene=title', 'Wrong scene'),
        @('live=100', 'live=79', 'Insufficient crowd'),
        @('gate=on', 'gate=off', 'Incomplete off/on'),
        @('delta:', 'omitted:', 'Incomplete off/on'),
        @('result=passed', 'result=failed', 'Failed or incomplete')
    )) {
        Set-Content -LiteralPath $report -Value ($valid.Replace($case[0], $case[1]))
        Assert-StandRejected $case[2]
    }
    Set-Content -LiteralPath $report -Value $valid
    Set-Content -LiteralPath $log -Value ($events.Replace($id, 'stale'))
    Assert-StandRejected 'No completion marker'
    Set-Content -LiteralPath $log -Value @($events[1], 'scene did not load', $events[2])
    Assert-StandRejected 'Stand error'
    Write-Host 'Dev stand package and report checks passed.'
}
finally {
    Remove-Item -LiteralPath $report, $log -ErrorAction SilentlyContinue
}
