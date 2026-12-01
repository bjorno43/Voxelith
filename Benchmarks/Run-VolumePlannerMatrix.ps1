param(
    [ValidateRange(1, 10)][int]$Repeats = 5,
    [switch]$PriorityOnly,
    [switch]$IsolateD2,
    [ValidateSet('sync','async')][string]$Reference = 'sync',
    [ValidateSet('async','incremental')][string]$Candidate = 'async'
)

$ErrorActionPreference = 'Stop'
$prefix = if ($Candidate -eq 'incremental' -or $IsolateD2) { 'd2-' } else { 'd1-' }
$directory = New-Item -ItemType Directory -Path ('artifacts/benchmarks/' + $prefix + (Get-Date -Format yyyyMMddTHHmmss))
Write-Output $directory.FullName
$binary = 'bin/Release/net10.0/Voxelith.dll'
if (!(Test-Path -LiteralPath $binary)) { throw 'Build Voxelith in Release before starting the matrix.' }

function Invoke-Route([string]$name, [string[]]$options) {
    $log = Join-Path $directory.FullName "$name.log"
    & dotnet exec $binary @options > $log
    if ($LASTEXITCODE -ne 0) { throw "$name exited with code $LASTEXITCODE. See $log." }
    Write-Output "$name passed"
}

$vertical = @('--volume-lod6','--detail-radius','7','--vertical-radius','5',
    '--lod-horizontal','2048','--lod-vertical','1024')
$priority = @(
    @{Name='tall'; Options=@('--volume-benchmark','tall') + $vertical}
    @{Name='stress'; Options=@('--volume-benchmark','stress') + $vertical}
    @{Name='alpine-7'; Options=@('--compat-benchmark','alpine','volume','--detail-radius','7')}
)
$remaining = @(
    @{Name='alpine-3'; Options=@('--compat-benchmark','alpine','volume','--detail-radius','3')}
    @{Name='hills-3'; Options=@('--compat-benchmark','hills','volume','--detail-radius','3')}
    @{Name='hills-7'; Options=@('--compat-benchmark','hills','volume','--detail-radius','7')}
    @{Name='flat-3'; Options=@('--compat-benchmark','flat','volume','--detail-radius','3')}
    @{Name='flat-7'; Options=@('--compat-benchmark','flat','volume','--detail-radius','7')}
)

function Invoke-Matrix([array]$routes) {
    for ($repeat = 1; $repeat -le $Repeats; $repeat++) {
        $planners = if ($repeat % 2 -eq 1) { $Reference,$Candidate } else { $Candidate,$Reference }
        $modes = if ($repeat % 2 -eq 1) { 'full','local' } else { 'local','full' }
        foreach ($route in $routes) {
            foreach ($mode in $modes) {
                $variants = if ($IsolateD2 -and $mode -eq 'local') { 'async','topology','frontier','incremental' } else { $planners }
                foreach ($planner in $variants) {
                    Invoke-Route "$($route.Name)-$mode-$planner-$repeat" ($route.Options +
                        @('--volume-publication',$mode,'--volume-planner',$planner))
                }
            }
        }
    }
}

Invoke-Matrix $priority
if (!$IsolateD2) {
    Invoke-Route "stress-long-local-$Candidate" (@('--volume-benchmark','stress-long') + $vertical +
        @('--volume-publication','local','--volume-planner',$Candidate))
}
if (!$PriorityOnly) { Invoke-Matrix $remaining }
