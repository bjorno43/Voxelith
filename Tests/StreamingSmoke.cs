using Voxelith.World;
using Voxelith.Demo;
using System.Numerics;

namespace Voxelith.Tests;

internal sealed class StreamingSmoke
{
    private readonly Dictionary<ChunkCoord, Vertex[]> published = [];
    private static readonly Vector3 NegativeCamera = new(-.25f, 42, -.25f);
    private int stage;
    private int presentedFrames;
    private int peakJobs;
    private int peakUploads;
    private int peakResident;
    private Cell removed;
    private Cell replaced;

    public StreamingSmoke()
    {
        (int Cell, int Chunk, int Local)[] cases =
            [(-33, -3, 15), (-32, -2, 0), (-17, -2, 15), (-16, -1, 0), (-1, -1, 15),
             (0, 0, 0), (15, 0, 15), (16, 1, 0), (17, 1, 1)];
        foreach (var (cell, chunk, local) in cases)
        {
            var coord = ChunkCoord.FromCell(new Cell(cell, 0, cell));
            int offset = Terrain.Offset(cell, 0, cell);
            if (coord != new ChunkCoord(chunk, chunk) || coord.Origin.X + local != cell ||
                offset != local * Terrain.ChunkSize + local)
                throw new InvalidOperationException($"Incorrect chunk mapping for world coordinate {cell}.");
        }
    }

    public void Published(ChunkCoord coord, Vertex[] mesh)
    {
        if (mesh.Length == 0)
            published.Remove(coord);
        else
            published[coord] = mesh;
    }

    public bool Advance(Terrain terrain, TerrainStreamer streamer, int gpuMeshes, int uploads, ref Vector3 camera)
    {
        presentedFrames++;
        peakJobs = Math.Max(peakJobs, streamer.InFlight);
        peakUploads = Math.Max(peakUploads, uploads);
        peakResident = Math.Max(peakResident, terrain.LoadedCount);
        if (gpuMeshes != published.Count || gpuMeshes > streamer.ResidentLimit ||
            peakResident > streamer.ResidentLimit || peakJobs > TerrainStreamer.JobLimit ||
            peakUploads > TerrainStreamer.UploadLimit)
            throw new InvalidOperationException("Streaming exceeded a resource limit or left an orphaned mesh.");
        if (streamer.IsSettled && gpuMeshes != streamer.ResidentLimit)
            throw new InvalidOperationException("Some settled terrain chunks have no GPU mesh.");

        switch (stage)
        {
            case 0 when streamer.IsSettled:
                camera = NegativeCamera;
                stage++;
                break;
            case 1 when streamer.IsSettled:
                removed = SurfaceCell(terrain, -16, -16);
                replaced = SurfaceCell(terrain, -17, -16);
                if (!streamer.Edit(removed, VoxelMaterial.Air))
                    throw new InvalidOperationException("Could not remove a negative chunk corner voxel.");
                stage++;
                break;
            case 2:
                if (streamer.InFlight == 0 || !streamer.Edit(removed, DemoMaterials.Stone) ||
                    !streamer.Edit(removed, VoxelMaterial.Air) || !streamer.Edit(replaced, DemoMaterials.Stone))
                    throw new InvalidOperationException("Could not edit while an older mesh revision was in flight.");
                stage++;
                break;
            case 3 when streamer.IsSettled:
                VerifyEdits(terrain);
                camera = new Vector3(384, 42, -256);
                stage++;
                break;
            case 4:
                if (terrain.IsLoaded(ChunkCoord.FromCell(removed)) || published.ContainsKey(ChunkCoord.FromCell(removed)))
                    throw new InvalidOperationException("A distant chunk survived the streaming window move.");
                // Leave the intermediate window before its in-flight jobs can publish.
                camera = new Vector3(-384, 42, 256);
                stage++;
                break;
            case 5 when streamer.IsSettled:
                if (terrain.IsLoaded(new ChunkCoord(24, -16)) || published.ContainsKey(new ChunkCoord(24, -16)))
                    throw new InvalidOperationException("A stale generation job put back terrain from a previous window.");
                camera = NegativeCamera;
                stage++;
                break;
            case 6 when streamer.IsSettled:
                VerifyEdits(terrain);
                Console.WriteLine($"Streaming smoke test passed: signed chunk borders, overlapping edits, unload and reload. " +
                    $"Frames: {presentedFrames}, peak resident: {peakResident}, peak jobs: {peakJobs}, peak uploads/frame: {peakUploads}.");
                return true;
        }

        return false;
    }

    private void VerifyEdits(Terrain terrain)
    {
        if (terrain.Get(removed) != VoxelMaterial.Air || terrain.Get(replaced) != DemoMaterials.Stone)
            throw new InvalidOperationException("The streamed world lost an edit.");
        var center = ChunkCoord.FromCell(removed);
        foreach (var coord in new[] { center, center.Offset(-1, 0), center.Offset(0, -1), center.Offset(-1, -1) })
        {
            var expected = Mesher.Build(terrain.Snapshot(coord));
            if (!published.TryGetValue(coord, out var mesh) || !mesh.AsSpan().SequenceEqual(expected))
                throw new InvalidOperationException($"Stale mesh published for chunk {coord}.");
        }
    }

    private static Cell SurfaceCell(Terrain terrain, int x, int z) =>
        terrain.Cast(new Vector3(x + .5f, terrain.WorldHeight + .5f, z + .5f), -Vector3.UnitY, terrain.WorldHeight + 1)?.Hit
        ?? throw new InvalidOperationException($"Could not raycast to loaded terrain at ({x}, {z}).");
}
