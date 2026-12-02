namespace Voxelith.World;

internal enum VolumePlannerVariant { Full, Topology, Frontier, Incremental }

internal readonly record struct VolumeLodSettings(int HorizontalDistance, int VerticalDistance, int Workers,
    bool LocalPublication = false, bool AsyncPlanning = true, VolumePlannerVariant Planner = VolumePlannerVariant.Incremental)
{
#if VOLUME_QUALITY_PILOT
    // Supplied only by the bounded quality experiment, never by an interactive save.
    [System.Text.Json.Serialization.JsonIgnore]
    internal VolumeErrorSamples? ErrorSamples { get; init; }
#endif
    public VoxelAo? Ao { get; init; }
    public const int DefaultHorizontal = 2048;
    public const int DefaultVertical = 512;
    public const int MinDistance = 128;
    public const int MaxHorizontal = 2048;
    public const int MaxVertical = 1024;
    public const int ExtendedRootLevel = 6;

    // Include the diagonal of the full root-aligned coverage envelope, plus one section of camera slack.
    public float FarClip
    {
        get
        {
            const int rootSize = Terrain.ChunkSize << ExtendedRootLevel;
            float horizontal = Math.Max(HorizontalDistance, SectionStreamer.MaxHorizontalRadius * Terrain.ChunkSize) +
                rootSize + 2 * Terrain.ChunkSize;
            float vertical = Math.Max(VerticalDistance, SectionStreamer.MaxVerticalRadius * Terrain.ChunkSize) +
                rootSize + 2 * Terrain.ChunkSize;
            return MathF.Ceiling(MathF.Sqrt(2 * horizontal * horizontal + vertical * vertical));
        }
    }
}
