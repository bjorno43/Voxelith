namespace Voxelith.Graphics;

internal readonly record struct VolumePlanStart(PhaseStart Time, TimeSpan GcPause);

internal struct VolumePlanPhase
{
    private PhaseMeasurement measurement;
    public readonly double Ms => measurement.Ms;
    public readonly long Bytes => measurement.Bytes;
    public double GcMs { get; private set; }

    public void End(VolumePlanStart start)
    {
        if (start.Time.Ticks == 0) return;
        measurement.End(start.Time);
        GcMs += (GC.GetTotalPauseDuration() - start.GcPause).TotalMilliseconds;
    }
}

internal struct VolumePlanMetrics
{
    public static bool Capture { get; } = Environment.GetEnvironmentVariable("VOXELITH_VOLUME_PLAN_TRACE") == "1";
    public bool Enabled;
    public VolumePlanPhase Total, Candidates, Refinement, Balance, Membership, Dependencies, GraphNeighbors,
        PlannedNeighbors, ScheduledNeighbors, Groups, Prepare;
    public int Plans, Roots, InitialLeaves, FinalLeaves, BalancePasses, BalanceFaceQueries, GraphNeighborQueries,
        PlannedNeighborQueries, ScheduledNeighborQueries, RetainedLeaves, CachedWork, Work;

    public readonly VolumePlanStart Start() => Enabled
        ? new(FramePhases.StartMeasured(), GC.GetTotalPauseDuration()) : default;
}
