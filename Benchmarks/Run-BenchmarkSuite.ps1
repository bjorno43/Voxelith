[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$runCount = 10
$repo = Split-Path -Parent $PSScriptRoot
$previousOutput = $env:VOXELITH_BENCHMARK_OUTPUT
$invariant = [System.Globalization.CultureInfo]::InvariantCulture

function Get-Distribution($Rows, [string]$Column) {
    [double[]]$values = foreach ($row in $Rows) {
        [double]::Parse($row.$Column, $invariant)
    }
    [Array]::Sort($values)
    [ordered]@{
        P50 = $values[[int][Math]::Ceiling($values.Length * .5) - 1]
        P95 = $values[[int][Math]::Ceiling($values.Length * .95) - 1]
        P99 = $values[[int][Math]::Ceiling($values.Length * .99) - 1]
        P999 = $values[[int][Math]::Ceiling($values.Length * .999) - 1]
        Max = $values[-1]
    }
}

function Get-EditCosts($Rows) {
    [ordered]@{
        Frames = $Rows.Count
        TotalCpuMs = Get-Distribution $Rows 'edit_cpu_ms'
        ApplyCpuMs = Get-Distribution $Rows 'edit_apply_cpu_ms'
        MeshingCpuMs = Get-Distribution $Rows 'meshing_cpu_ms'
        UploadCpuMs = Get-Distribution $Rows 'upload_cpu_ms'
    }
}

Push-Location $repo
try {
    if ($env:VOXELITH_VULKAN_VALIDATION -eq '1') {
        throw 'Disable Vulkan validation before running the benchmark suite.'
    }

    dotnet build -c Release
    if ($LASTEXITCODE -ne 0) { throw 'Release build failed.' }
    $assembly = 'bin/Release/net10.0/Voxelith.dll'

    $id = [DateTime]::UtcNow.ToString('yyyyMMddTHHmmssfffZ', $invariant) + '-' + [Guid]::NewGuid().ToString('N').Substring(0, 8)
    $suite = New-Item -ItemType Directory -Path "artifacts/benchmarks/suite-$id"
    $allFrames = [System.Collections.Generic.List[object]]::new()
    $runs = for ($i = 1; $i -le $runCount; $i++) {
        $name = 'run-{0:D2}' -f $i
        $env:VOXELITH_BENCHMARK_OUTPUT = Join-Path $suite.FullName $name
        Write-Host "Running $i of $runCount"
        dotnet exec $assembly --benchmark | Out-Host
        if ($LASTEXITCODE -ne 0) { throw "Benchmark $name failed." }
        $summary = Get-Content (Join-Path $env:VOXELITH_BENCHMARK_OUTPUT 'summary.json') -Raw | ConvertFrom-Json
        if ($summary.SchemaVersion -ne 2 -or $summary.BuildConfiguration -ne 'Release' -or
            $summary.PresentMode -ne 'VK_PRESENT_MODE_IMMEDIATE_KHR' -or $summary.VSync -or
            $summary.ApplicationFpsLimit -ne 0 -or $summary.ApplicationUpdateLimit -ne 0) {
            throw "Unexpected benchmark configuration in $name."
        }

        $identity = "$($summary.AssemblySha256)|$($summary.RouteSha256)|$($summary.Gpu)|$($summary.DriverInfo)|$($summary.Runtime)"
        if ($i -eq 1) { $expectedIdentity = $identity }
        if ($identity -cne $expectedIdentity) { throw "Benchmark build, route or environment changed in $name." }

        $rows = @(Import-Csv (Join-Path $env:VOXELITH_BENCHMARK_OUTPUT 'frames.csv'))
        if ($rows.Length -ne $summary.MeasuredFrames -or @($rows | Where-Object { $_.gpu_commands_ms -eq '' }).Count) {
            throw "Missing frame or GPU timing in $name."
        }

        for ($index = 0; $index -lt $rows.Length; $index++) {
            $frame = $rows[$index]
            if ([int]$frame.frame -ne $index) { throw "Unexpected frame index in $name." }
            $frame | Add-Member -NotePropertyName run -NotePropertyValue $name
            $allFrames.Add($frame)
        }
        [ordered]@{
            Run = $name
            MeasuredMs = $summary.MeasuredMs
            Overall = $summary.Overall
            EditFrames = $summary.EditFrames
            Gc = $summary.Gc
        }
    }

    $edits = @($allFrames | Where-Object material -NE '')
    $noEdits = @($allFrames | Where-Object material -EQ '')
    $gcFrames = @($allFrames | Where-Object {
        [int]$_.gc_gen0 -or [int]$_.gc_gen1 -or [int]$_.gc_gen2 -or [double]$_.gc_pause_ms -gt 0
    })
    $spikes = @($allFrames | Sort-Object { [double]$_.frame_ms } -Descending -Top 20)
    $columns = @('run', 'frame', 'phase', 'material', 'frame_ms', 'cpu_work_ms', 'cpu_sync_calls_ms', 'gpu_commands_ms',
        'edit_cpu_ms', 'gc_gen0', 'gc_gen1', 'gc_gen2', 'gc_pause_ms')
    $report = [ordered]@{
        SchemaVersion = 2
        Runs = $runs
        AssemblySha256 = $summary.AssemblySha256
        RouteVersion = $summary.RouteVersion
        RouteSha256 = $summary.RouteSha256
        Gpu = $summary.Gpu
        DriverInfo = $summary.DriverInfo
        Width = $summary.Width
        Height = $summary.Height
        PresentMode = $summary.PresentMode
        WindowVisible = $summary.WindowVisible
        MeasuredFrames = $allFrames.Count
        FrameMs = Get-Distribution $allFrames 'frame_ms'
        CpuWorkMs = Get-Distribution $allFrames 'cpu_work_ms'
        CpuSyncCallsMs = Get-Distribution $allFrames 'cpu_sync_calls_ms'
        GpuCommandsMs = Get-Distribution $allFrames 'gpu_commands_ms'
        FramesAbove50Ms = @($allFrames | Where-Object { [double]$_.frame_ms -gt 50 }).Count
        EditFrameMs = Get-Distribution $edits 'frame_ms'
        NonEditFrameMs = Get-Distribution $noEdits 'frame_ms'
        EditCosts = Get-EditCosts $edits
        EditCostsByKind = @($edits | Group-Object -Property rebuilt_meshes,material | ForEach-Object {
            [ordered]@{
                RebuiltMeshes = [int]$_.Group[0].rebuilt_meshes
                Material = $_.Group[0].material
                Cost = Get-EditCosts $_.Group
            }
        })
        Gc = [ordered]@{
            Gen0 = ($gcFrames | Measure-Object -Property gc_gen0 -Sum).Sum
            Gen1 = ($gcFrames | Measure-Object -Property gc_gen1 -Sum).Sum
            Gen2 = ($gcFrames | Measure-Object -Property gc_gen2 -Sum).Sum
            PauseMs = ($gcFrames | Measure-Object -Property gc_pause_ms -Sum).Sum
            Frames = $gcFrames.Count
            Slowest20WithGc = @($spikes | Where-Object {
                [int]$_.gc_gen0 -or [int]$_.gc_gen1 -or [int]$_.gc_gen2 -or [double]$_.gc_pause_ms -gt 0
            }).Count
        }
        Slowest20 = @($spikes | Select-Object -Property $columns)
    }
    $report | ConvertTo-Json -Depth 12 | Set-Content -LiteralPath (Join-Path $suite.FullName 'suite-summary.json') -Encoding utf8
    $gcFrames | Select-Object -Property $columns | Export-Csv -LiteralPath (Join-Path $suite.FullName 'gc-frames.csv') -NoTypeInformation
    Write-Host ("Suite: {0} frames, p99.9 {1:F2} ms. Results at {2}" -f $allFrames.Count, $report.FrameMs.P999, $suite.FullName)
}
finally {
    $env:VOXELITH_BENCHMARK_OUTPUT = $previousOutput
    Pop-Location
}
