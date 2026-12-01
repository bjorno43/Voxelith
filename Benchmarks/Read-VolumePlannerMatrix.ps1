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
    $worker = @($phases | Where-Object { [double]$_.worker_ms -gt 0 })
    $workerTimes = @($worker | ForEach-Object { [double]$_.worker_ms } | Sort-Object)
    function Sum-PlanField([string]$name) {
        ($worker | ForEach-Object { [long]$_.$name } | Measure-Object -Sum).Sum
    }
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
        BudgetFallbacks = if ($vertical) { $s.LodBudgetFallbacks } else { $s.BudgetFallbacks }
        PlansStarted = $p.PlansStarted; PlansCanceled = $p.PlansCanceled; PlansRejected = $p.PlansRejected
        InstallOverruns = $p.InstallOverruns; InstallFrames = $p.InstallFrames; PeakInstallMs = $p.PeakInstallMs
        Over16_67WithPlanning = $p.FlightFramesOver16_67WithPlanning
        AdoptionP95Ms = if ($adoptions.Count) { $adoptions[[Math]::Ceiling(0.95 * $adoptions.Count) - 1] }
        PeakAdoptionMs = $p.PeakAdoptionLatencyMs; PeakWorkerMs = $p.PeakWorkerMs
        PeakPlanLatencyMs = $p.PeakPlanLatencyMs; PeakWorkerAllocatedBytes = $p.PeakWorkerAllocatedBytes
        WorkerP50Ms = if ($workerTimes.Count) { $workerTimes[[Math]::Ceiling(0.50 * $workerTimes.Count) - 1] }
        WorkerP95Ms = if ($workerTimes.Count) { $workerTimes[[Math]::Ceiling(0.95 * $workerTimes.Count) - 1] }
        WorkerTotalMs = ($workerTimes | Measure-Object -Sum).Sum
        WorkerPlans = $worker.Count
        RootsReused = Sum-PlanField roots_reused
        LeavesReused = Sum-PlanField leaves_reused
        CameraVisits = Sum-PlanField camera_visits
        BalanceVisits = Sum-PlanField balance_visits
        FacesComputed = Sum-PlanField faces_computed
        FacesReused = Sum-PlanField faces_reused
        FacesRetained = Sum-PlanField faces_retained
        ReferenceFaceQueries = Sum-PlanField reference_face_queries
        SolverFallbacks = @($worker | Where-Object fallback -eq True).Count
        MainAllocatedBytes = $p.PlannerMainBytes; WorkerAllocatedBytes = $p.PlannerWorkerBytes
        SyncAllocatedBytes = $p.SyncPlanAllocatedBytes; SyncPlanFrameGcMs = $p.SyncPlanFrameGcMs
        MainGcPauseMs = $p.PlannerMainGcMs; WorkerGcPauseMs = $p.PlannerWorkerGcMs
        PlanningMetadataEstimateBytes = $p.PeakPlanningMetadataEstimateBytes
        ActiveMeshBytes = $p.PeakActiveMeshBytes; StagedMeshBytes = $p.PeakStagedMeshBytes; ArenaBytes = $s.PeakArenaBytes
    }
}
