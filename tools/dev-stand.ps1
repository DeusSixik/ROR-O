# Local Debug stand only. Do not include this launcher in the Thunderstore package.
[CmdletBinding(DefaultParameterSetName='Run')]
param(
    [string]$Systems = 'regression-37',
    [Parameter(ParameterSetName='Run')]
    [ValidateRange(1, 86400)][int]$TimeoutSec = 720,
    [Parameter(ParameterSetName='Check', Mandatory)]
    [switch]$CheckOnly,
    [Parameter(ParameterSetName='Verify', Mandatory)]
    [ValidateNotNullOrEmpty()]
    [string]$Report,
    [Parameter(ParameterSetName='Verify')]
    [string]$LogPath
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$catalog = Get-Content -Raw -LiteralPath (Join-Path $root 'ROR-O\debug\PerfAutotestCatalog.cs')
$rows = [regex]::Matches($catalog, 'Row\(\s*"([a-z0-9-]+)"')
$known = @($rows | ForEach-Object { $_.Groups[1].Value })
$ids = @($Systems.Split(',') | ForEach-Object { $_.Trim() })
$regression = $Systems -ceq 'regression-37'
if (!$regression) {
    foreach ($id in $ids) {
        if ($known -cnotcontains $id) { throw "Unknown system '$id'. Use regression-37 alone or IDs from PerfAutotestCatalog.cs." }
    }
    if (($ids | Sort-Object -Unique | Measure-Object).Count -ne $ids.Count) { throw 'Duplicate system ID.' }
}

function Test-StandReport([string]$Path) {
    $lines = @(Get-Content -LiteralPath $Path -Encoding UTF8)
    if ($lines[0] -notlike 'ROR-O Dev stand *' -or $lines[-1] -cne 'result=passed') {
        throw "Failed or incomplete stand report: $Path"
    }
    if ($regression) {
        foreach ($check in 'never-visible-bone','never-visible-ik','skipped-bone-pose','secondary-particles','avatar-request','radial-cache') {
            if ($lines -cnotcontains "$check passed") { throw "Missing check: $check" }
        }
        return
    }
    foreach ($id in $ids) {
        if ($id -eq 'startup') {
            $startup = @($lines -clike 'startup:*')
            if ($startup.Count -ne 1 -or $startup[0] -cnotmatch '^startup: ROR-O Awake (?!0\.00 )\d+\.\d{2} ms$') {
                throw 'Missing or invalid Awake measurement'
            }
            continue
        }
        if ($id -eq 'settings-profiles') {
            foreach ($group in 'Damage Numbers','Dynamic Bones','Generic IK','Spawns','Effects') {
                if ($lines -cnotcontains "check profile $group passed") { throw "Missing profile check for $group" }
            }
        }
        if ($id -like 'late-*' -or $id -in 'host-items','host-snapshots','path-goal','path-budget','inventory-empty','late-hud','trail-mesh','skip-clean-unet','effect-checks','parallel-snapshots') {
            if (!($lines -clike "check $id* passed,*")) { throw "Missing functional check for $id" }
        }
        if ($id -eq 'parallel-snapshots' -and !($lines -clike 'check snapshot-overlap passed,*')) {
            throw 'Missing snapshot join check'
        }
        $samples = @($lines | Where-Object { $_.StartsWith($id + ': ') })
        $paired = $id -in 'host-items','host-snapshots','path-goal','path-budget','inventory-empty','late-hud','dynamic-bone-throttle','dynamic-bone-jobs','generic-ik','network-animator','effect-cull','trail-mesh','skip-clean-unet'
        if ($samples.Count -ne (1 + [int]$paired)) { throw "Wrong sample count for $id" }
        foreach ($sample in $samples) {
            if ($sample -notmatch '\((\d+) frames\).* scene=(\S+) requested=(\S+) gate=(.+?) mode=automatic') {
                throw "Malformed sample: $sample"
            }
            if ($Matches[3] -ne 'current' -and $Matches[2] -ne $Matches[3]) { throw "Wrong scene: $sample" }
            if ($id -notin 'spawn-prewarm','asset-load-ahead','effect-warmup','warmup-pace' -and [int]$Matches[1] -lt 300) {
                throw "Short sample: $sample"
            }
            if ($paired -and $id -notin 'host-items','late-hud' -and ($sample -notmatch 'live=(\d+)' -or [int]$Matches[1] -lt 80)) {
                throw "Insufficient crowd: $sample"
            }
        }
        if ($id -eq 'inventory-empty' -and ($samples[0] -notmatch 'empty skips=0\b' -or
                                            $samples[1] -notmatch 'empty skips=[1-9]\d{3,}')) {
            throw 'Missing empty equipment comparison'
        }
        if ($id -eq 'path-budget' -and ($samples[0] -notmatch 'max routes/step=([4-9]|\d{2,}), served=4/4' -or
                                        $samples[1] -notmatch 'max routes/step=1, served=4/4')) {
            throw 'Missing navigation budget comparison'
        }
        if ($id -like 'late-*') {
            foreach ($sample in $samples) {
                $clears = if ($id -eq 'late-early') { 0 } else { 10 }
                if ($sample -notmatch "clears=$clears, charged=1, monsters=0, bosses=0, items=(\d+), types=(\d+)") {
                    throw "Missing cleared stage for $id"
                }
                if ($id -in 'late-early','late-empty') {
                    if ([int]$Matches[2] -gt 2) { throw 'Unexpected inventory in control' }
                } elseif ([int]$Matches[1] -lt 130 -or [int]$Matches[2] -lt 40) {
                    throw "Insufficient inventory for $id"
                }
            }
            if ($id -eq 'late-hud' -and ($samples[0] -notmatch 'hud=True' -or $samples[1] -notmatch 'hud=False')) {
                throw 'Missing HUD comparison'
            }
            if ($id -in 'late-drones','late-loot' -and $samples[0] -notmatch 'drones=12,') { throw 'Missing allied drones' }
            if ($id -eq 'late-loot' -and $samples[0] -notmatch 'drops=24,') { throw 'Missing pickups' }
            if ($id -eq 'late-scrap' -and $samples[0] -notmatch 'scrapped=[1-9]') { throw 'No items recycled' }
        }
        if ($id -in 'host-before','host-after' -and (!($lines -clike "check $id renderers=*") -or
            $samples[0] -notmatch 'monsters=0, bosses=0, net=\d+, transforms=\d+, masters=\d+, projectiles=0, vfx=\d+, slots=-?\d+')) {
            throw "Missing stage census or unexpected combat for $id"
        }
        if ($id -eq 'host-items' -and ($samples[0] -notmatch 'extra displays=0, monsters=0,' -or
                                       $samples[1] -notmatch 'extra displays=([2-9]\d|\d{3,}), monsters=0,')) {
            throw 'Missing item display comparison'
        }
        if ($id -eq 'host-snapshots' -and ($samples[0] -notmatch 'local=[1-9]\d*, skipped=0,' -or
                                           $samples[1] -notmatch 'local=0, skipped=[1-9]\d*,')) {
            throw 'Missing local packet comparison'
        }
        if ($id -eq 'path-goal' -and ($samples[0] -notmatch 'goal lookups=0\b' -or
                                      $samples[1] -notmatch 'goal lookups=[1-9]\d*, shared goals=[1-9]\d*')) {
            throw 'Missing distant path comparison'
        }
        if ($id -eq 'effect-cull' -and ($samples[0] -notmatch 'distant particles playing=96/96\b' -or
                                       $samples[1] -notmatch 'distant particles playing=0/96\b')) {
            throw 'Missing distant particle comparison'
        }
        if ($paired -and ($samples[0] -notmatch 'gate=(off|vanilla) .*pass=off' -or
                          $samples[1] -notmatch 'gate=(on|patched) .*pass=on' -or
                          !($lines -like "$id delta:*ms/frame average*ms/frame 1%*"))) {
            throw "Incomplete off/on comparison for $id"
        }
    }
}

function Test-StandLog([string]$Path, [string]$RunId) {
    # The game restores archived console commands before the stand starts.
    # Only performance rows submit commands. Regression checks run entirely at title.
    $measuring = $false
    $errors = 0
    $finished = $false
    $reader = [IO.File]::OpenText((Resolve-Path -LiteralPath $Path).Path)
    try {
        while ($null -ne ($line = $reader.ReadLine())) {
            if ($line -match '^\[Error\s*:') { $errors++ }
            if ($line.Contains('Perf autotest measuring ')) { $measuring = $true }
            if ($measuring -and !$finished -and $line -match 'cannot be used while cheats are disabled|scene did not load|run did not start') {
                throw "Stand error in $Path - $line"
            }
            if ($line.Contains("Perf autostart finished $RunId")) { $finished = $true }
        }
    }
    finally { $reader.Dispose() }
    if (!$finished -or (!$regression -and !$measuring)) { throw "No completion marker for $RunId in $Path" }
    if ($errors) { Write-Warning "$errors error entries in the game log, including startup and shutdown. Review $Path" }
}

if ($Report) {
    Test-StandReport $Report
    if ($LogPath) {
        if ([IO.Path]::GetFileName($Report) -notmatch '^PerfAutotest_([0-9a-f]{32})\.txt$') {
            throw 'Use the original report filename to match the log.'
        }
        Test-StandLog $LogPath $Matches[1]
    }
    Write-Host "Verified $Report"
    return
}

[xml]$props = Get-Content -Raw -Encoding UTF8 -LiteralPath (Join-Path $root 'ROR-O\roro.user.props')
$game = $props.Project.PropertyGroup.GameDir
$profile = $props.Project.PropertyGroup.ProfileDir
$exe = Join-Path $game 'Risk of Rain 2.exe'
$preloader = Join-Path $profile 'BepInEx\core\BepInEx.Preloader.dll'
$debug = Join-Path $root 'ROR-O\bin\Debug\netstandard2.1\ROR-O.dll'
foreach ($file in $exe, $preloader, $debug) {
    if (!(Test-Path -LiteralPath $file -PathType Leaf)) { throw "Missing $file" }
}
if (![Text.Encoding]::ASCII.GetString([IO.File]::ReadAllBytes($debug)).Contains('PerfRegression')) {
    throw 'Build the Debug stand before running this script.'
}
$plugins = @(Get-ChildItem -LiteralPath (Join-Path $profile 'BepInEx\plugins') -Recurse -File -Filter ROR-O.dll)
if ($plugins.Count -ne 1) { throw "Expected one ROR-O.dll in $profile. Found $($plugins.Count)." }
$plugin = $plugins[0].FullName
Write-Host "Dev stand: $debug -> $plugin"
if ($CheckOnly) { return }
if (Get-Process -Name 'Risk of Rain 2' -ErrorAction SilentlyContinue) { throw 'Close the game first.' }

$run = [Guid]::NewGuid().ToString('N')
$output = Join-Path $profile "BepInEx\PerfAutotest\PerfAutotest_$run.txt"
$backup = Join-Path $profile "BepInEx\ROR-O.$run.bak"
$log = Join-Path $profile 'BepInEx\LogOutput.log'
$process = $null
Copy-Item -LiteralPath $plugin -Destination $backup
try {
    Copy-Item -LiteralPath $debug -Destination $plugin -Force
    # Doorstop overrides are scoped to this process. Leave the game's INI and autostart files alone.
    $info = New-Object System.Diagnostics.ProcessStartInfo
    $info.FileName = $exe
    $info.WorkingDirectory = $game
    $info.UseShellExecute = $false
    $info.Arguments = "--doorstop-enabled true --doorstop-target-assembly `"$preloader`" -roro-perf=$($ids -join ',') -roro-report=$run -screen-fullscreen 0 -screen-width 1280 -screen-height 720"
    $process = [Diagnostics.Process]::Start($info)
    Write-Host "Waiting for PID $($process.Id). Report: $output"
    if (!$process.WaitForExit($TimeoutSec * 1000)) { throw "Stand timed out after $TimeoutSec seconds." }
    if ($process.ExitCode -ne 0) { throw "Game exited with code $($process.ExitCode)." }
    Get-Content -LiteralPath $output -Encoding UTF8
    Test-StandReport $output
    Test-StandLog $log $run
}
finally {
    if ($process -and !$process.HasExited) {
        $process.Kill()
        $process.WaitForExit()
    }
    Copy-Item -LiteralPath $backup -Destination $plugin -Force
    Remove-Item -LiteralPath $backup
}
