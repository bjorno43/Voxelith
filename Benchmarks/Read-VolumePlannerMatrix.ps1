param([Parameter(Mandatory)][string]$Directory)

$ErrorActionPreference = 'Stop'
[System.Threading.Thread]::CurrentThread.CurrentCulture = [Globalization.CultureInfo]::InvariantCulture

foreach ($log in Get-ChildItem -LiteralPath $Directory -Filter '*.log' | Sort-Object Name) {
    $match = Select-String -LiteralPath $log.FullName -Pattern 'Results: (.+)$'
    if (!$match) { continue }
    $run = $match.Matches[0].Groups[1].Value
    $s = Get-Content -LiteralPath (Join-Path $run 'summary.json') -Raw | ConvertFrom-Json
    $p = $s.Publication
    $vertical = $null -ne $s.FrameP99Ms
    $asyncCsv = Join-Path $run 'async-plans.csv'
    $phases = if (Test-Path -LiteralPath $asyncCsv) { @(Import-Csv -LiteralPath $asyncCsv) } else { @() }
    $adoptions = @($phases | Where-Object Outcome -eq 'installed' |
        ForEach-Object { [double]$_.latency_ms } | Sort-Object)
    [pscustomobject][ordered]@{
        Case = $log.BaseName; Run = Split-Path $run -Leaf; Route = $s.Route
        FlightFrames = $s.FlightFrames
        P50Ms = if ($vertical) { $s.FrameP50Ms } else { $s.P50Ms }
        P95Ms = if ($vertical) { $s.FrameP95Ms } else { $s.P95Ms }
        P99Ms = if ($vertical) { $s.FrameP99Ms } else { $s.P99Ms }
        P999Ms = if ($vertical) { $s.FrameP999Ms } else { $s.P999Ms }
        LongestMs = if ($vertical) { $s.LongestFrameMs } else { $s.LongestMs }
        FirstCoverageSeconds = $s.FirstCoverageSeconds; FirstDetailSeconds = $s.FirstDetailSeconds
        RecoverySeconds = $s.RecoverySeconds; InitialLoadSeconds = $s.InitialLoadSeconds
        MeanMainCpuMs = $s.MeanMainCpuMs; MeanGpuMs = $s.MeanGpuMs
        EditMs = $s.EditToPresentMs -join '/'
        GridsPerSecond = if ($vertical) { $s.FlightVolumeGridsPerSecond } else { $s.FlightGridsPerSecond }
        UploadsPerSecond = if ($vertical) { $s.FlightVolumePublicationsPerSecond } else { $s.FlightUploadsPerSecond }
        FramesOutsideCoverage = $s.FlightFramesOutsideActiveCoverage
        PlansStarted = $p.PlansStarted; PlansCanceled = $p.PlansCanceled; PlansRejected = $p.PlansRejected
        InstallOverruns = $p.InstallOverruns; InstallFrames = $p.InstallFrames; PeakInstallMs = $p.PeakInstallMs
        Over16_67WithPlanning = $p.FlightFramesOver16_67WithPlanning
        AdoptionP95Ms = if ($adoptions.Count) { $adoptions[[Math]::Ceiling(0.95 * $adoptions.Count) - 1] }
        PeakAdoptionMs = $p.PeakAdoptionLatencyMs; PeakWorkerMs = $p.PeakWorkerMs
        PeakPlanLatencyMs = $p.PeakPlanLatencyMs; PeakWorkerAllocatedBytes = $p.PeakWorkerAllocatedBytes
        MainAllocatedBytes = $p.PlannerMainBytes; WorkerAllocatedBytes = $p.PlannerWorkerBytes
        SyncAllocatedBytes = $p.SyncPlanAllocatedBytes; SyncPlanFrameGcMs = $p.SyncPlanFrameGcMs
        MainGcPauseMs = $p.PlannerMainGcMs; WorkerGcPauseMs = $p.PlannerWorkerGcMs
        PlanningMetadataEstimateBytes = $p.PeakPlanningMetadataEstimateBytes
        ActiveMeshBytes = $p.PeakActiveMeshBytes; StagedMeshBytes = $p.PeakStagedMeshBytes; ArenaBytes = $s.PeakArenaBytes
    }
}
