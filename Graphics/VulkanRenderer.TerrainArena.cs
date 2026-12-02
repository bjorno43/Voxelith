using System.Numerics;
using System.Runtime.InteropServices;
using Silk.NET.Vulkan;
using Voxelith.World;
using Buffer = Silk.NET.Vulkan.Buffer;

namespace Voxelith.Graphics;

internal sealed unsafe partial class VulkanRenderer
{
    private const int InitialTerrainCandidates = 128;
    private record struct VertexRange(uint Start, uint Count)
    {
        public readonly uint End => Start + Count;
    }

    private readonly record struct MappedBuffer(Buffer Buffer, DeviceMemory Memory, nint Address, ulong Bytes,
        MemoryPropertyFlags MemoryFlags);
    [StructLayout(LayoutKind.Explicit, Size = 64)]
    private struct TerrainCandidate
    {
        [FieldOffset(0)]
        public Cell Origin;
        [FieldOffset(16)]
        public Vector4 Min;
        [FieldOffset(32)]
        public Vector4 Max;
        [FieldOffset(48)]
        public uint VertexCount;
        [FieldOffset(52)]
        public uint FirstVertex;
        [FieldOffset(56)]
        public uint Coarse;
    }

    private readonly List<VertexRange> freeVertices = [];
    private MappedBuffer vertexArena;
    private MappedBuffer migrationSource, retiredArena;
    private uint migrationPrefix, retiredPrefix;
    private MappedBuffer candidates;
    private uint arenaEnd;
    private uint candidateCount;
    private TerrainFrustum frustum;
    public ulong TerrainArenaBytes => vertexArena.Bytes;
    public (ulong Holes, ulong Free, ulong LargestFree, int Ranges) MeasureArenaFree()
    {
        ulong holes = 0, tail = vertexArena.Bytes - (ulong)arenaEnd * (ulong)VoxelGpuVertex.Stride;
        ulong largest = tail;
        foreach (var range in freeVertices)
        {
            ulong bytes = (ulong)range.Count * (ulong)VoxelGpuVertex.Stride;
            holes += bytes;
            largest = Math.Max(largest, bytes);
        }
        return (holes, holes + tail, largest, freeVertices.Count);
    }
    public int VerifiedArenaCopies { get; private set; }

    private void CreateTerrainBuffers()
    {
        candidates = CreateCandidateBuffer(InitialTerrainCandidates);
    }

    private MappedBuffer CreateCandidateBuffer(ulong capacity)
    {
        var buffer = CreateMappedBuffer((capacity + 1) * (ulong)sizeof(TerrainCandidate),
            BufferUsageFlags.VertexBufferBit | BufferUsageFlags.StorageBufferBit);
        ((TerrainCandidate*)buffer.Address)[0] = default; // Zero origin for the crosshair.
        return buffer;
    }

    private void EnsureCandidateCapacity(int required, ref FramePhases phases)
    {
        ulong capacity = candidates.Bytes / (ulong)sizeof(TerrainCandidate) - 1;
        if ((ulong)required <= capacity)
            return;

        var phase = phases.Start();
        capacity = Math.Max((ulong)required, capacity * 2);
        var replacement = CreateCandidateBuffer(capacity);
        MappedBuffer replacementIndirect = default;
        try
        {
            if (GpuCulling)
                replacementIndirect = CreateIndirectBuffer(capacity);
            if (TerrainMode == TerrainRenderMode.Verify)
                Array.Resize(ref expectedVisibility, checked((int)capacity + 1));
        }
        catch
        {
            DestroyMappedBuffer(replacementIndirect);
            DestroyMappedBuffer(replacement);
            throw;
        }

        var previous = candidates;
        candidates = replacement;
        if (GpuCulling)
        {
            var previousIndirect = indirect;
            indirect = replacementIndirect;
            UpdateCullingDescriptors();
            DestroyMappedBuffer(previousIndirect);
        }
        DestroyMappedBuffer(previous);
        phases.BufferManagement.End(phase);
        phases.BufferGrowth.End(phase);
    }

    private MappedBuffer CreateMappedBuffer(ulong size, BufferUsageFlags usage, bool checkBudget = false)
    {
        FramePhases phases = default;
        return CreateMappedBuffer(size, usage, ref phases, checkBudget);
    }

    private MappedBuffer CreateMappedBuffer(ulong size, BufferUsageFlags usage, ref FramePhases phases, bool checkBudget = false)
    {
        var info = new BufferCreateInfo
        {
            SType = StructureType.BufferCreateInfo, Size = size, Usage = usage, SharingMode = SharingMode.Exclusive
        };
        Check(vk.CreateBuffer(device, &info, null, out var buffer), "Create shared terrain buffer");
        DeviceMemory memory = default;
        try
        {
            vk.GetBufferMemoryRequirements(device, buffer, out var requirements);
            var phase = phases.Start();
            memory = Allocate(requirements, MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit,
                out var actualFlags, checkBudget);
            phases.ArenaAllocate.End(phase);
            Check(vk.BindBufferMemory(device, buffer, memory, 0), "Bind shared terrain buffer");
            void* address;
            Check(vk.MapMemory(device, memory, 0, size, 0, &address), "Map shared terrain buffer");
            return new MappedBuffer(buffer, memory, (nint)address, size, actualFlags);
        }
        catch
        {
            vk.DestroyBuffer(device, buffer, null);
            if (memory.Handle != 0)
                FreeMemory(memory);
            throw;
        }
    }

    private void DestroyMappedBuffer(MappedBuffer buffer)
    {
        if (buffer.Buffer.Handle == 0)
            return;
        vk.UnmapMemory(device, buffer.Memory);
        vk.DestroyBuffer(device, buffer.Buffer, null);
        FreeMemory(buffer.Memory);
    }

    private Mesh UploadToArena(TerrainMeshData vertices, ulong batchVerticesLeft, ref FramePhases phases)
    {
        uint count = (uint)vertices.Length;
        var phase = phases.Start();
        uint first = ReserveVertices(count, batchVerticesLeft, ref phases);
        phases.BufferManagement.End(phase);
        ulong size = count * (ulong)VoxelGpuVertex.Stride;
        vertices.Write(new Span<byte>((byte*)vertexArena.Address + first * (ulong)VoxelGpuVertex.Stride, checked((int)size)), ao != null);
        return new Mesh(default, default, count, size, first);
    }

    private uint ReserveVertices(uint count, ulong batchVerticesLeft, ref FramePhases phases)
    {
        // CPU writes during migration must stay outside the prefix the GPU will copy.
        for (int i = 0; migrationPrefix == 0 && i < freeVertices.Count; i++)
        {
            var range = freeVertices[i];
            if (range.Count < count)
                continue;
            if (range.Count == count)
                freeVertices.RemoveAt(i);
            else
                freeVertices[i] = new VertexRange(range.Start + count, range.Count - count);
            return range.Start;
        }

        uint first = arenaEnd;
        uint end = checked(first + count);
        ulong required = end * (ulong)VoxelGpuVertex.Stride;
        if (required > vertexArena.Bytes)
        {
            if (migrationPrefix != 0)
                throw new InvalidOperationException("A terrain upload batch exceeded its reserved vertex capacity.");
            var phase = phases.Start();
            if (phases.Enabled && phases.ArenaAfterBytes == 0)
                phases.ArenaBeforeBytes = vertexArena.Bytes;
            ulong size = Math.Max(4ul * 1024 * 1024, vertexArena.Bytes * 2);
            var create = phases.Start();
            uint batchEnd = checked((uint)(first + batchVerticesLeft));
            ulong batchBytes = batchEnd * (ulong)VoxelGpuVertex.Stride;
            if (batchBytes > TerrainArenaLimit)
                throw new InvalidOperationException("The terrain arena exceeded its configured capacity.");
            size = Math.Min(size, TerrainArenaLimit);
            var flags = BufferUsageFlags.VertexBufferBit | BufferUsageFlags.TransferSrcBit | BufferUsageFlags.TransferDstBit;
            var replacement = CreateMappedBuffer(Math.Max(batchBytes, size), flags, ref phases);
            phases.ArenaCreate.End(create);
            if (vertexArena.Buffer.Handle != 0)
            {
                if (first != 0)
                {
                    migrationSource = vertexArena;
                    migrationPrefix = first;
                }
                else
                    DestroyMappedBuffer(vertexArena);
            }
            vertexArena = replacement;
            if (phases.Enabled)
                phases.ArenaAfterBytes = replacement.Bytes;
            phases.BufferGrowth.End(phase);
        }
        arenaEnd = end;
        return first;
    }

    private void ReleaseVertices(Mesh mesh)
    {
        var range = new VertexRange(mesh.FirstVertex, mesh.VertexCount);
        int index = 0;
        while (index < freeVertices.Count && freeVertices[index].Start < range.Start)
            index++;
        if (index > 0 && freeVertices[index - 1].End == range.Start)
        {
            var left = freeVertices[--index];
            range = new VertexRange(left.Start, left.Count + range.Count);
            freeVertices.RemoveAt(index);
        }
        if (index < freeVertices.Count && freeVertices[index].Start == range.End)
        {
            range.Count += freeVertices[index].Count;
            freeVertices.RemoveAt(index);
        }
        if (range.End == arenaEnd && range.Start >= migrationPrefix)
            arenaEnd = range.Start;
        else
            freeVertices.Insert(index, range);
    }

    private void RecordArenaTransfer(bool timed, ref FramePhases phases)
    {
        if (migrationPrefix == 0)
            return;

        var start = phases.Start();
        ulong size = migrationPrefix * (ulong)VoxelGpuVertex.Stride;
        bool timestamps = timed && timestampQueries.Handle != 0;
        if (timestamps)
            vk.CmdWriteTimestamp(commandBuffer, PipelineStageFlags.TransferBit, timestampQueries, 2);
        var copy = new BufferCopy { Size = size };
        vk.CmdCopyBuffer(commandBuffer, migrationSource.Buffer, vertexArena.Buffer, 1, &copy);
        if (timestamps)
            vk.CmdWriteTimestamp(commandBuffer, PipelineStageFlags.TransferBit, timestampQueries, 3);

        var access = AccessFlags.VertexAttributeReadBit;
        var stages = PipelineStageFlags.VertexInputBit;
        if (TerrainMode == TerrainRenderMode.Verify)
        {
            access |= AccessFlags.HostReadBit;
            stages |= PipelineStageFlags.HostBit;
        }
        var barrier = new BufferMemoryBarrier
        {
            SType = StructureType.BufferMemoryBarrier, Buffer = vertexArena.Buffer, Size = size,
            SrcQueueFamilyIndex = Vk.QueueFamilyIgnored, DstQueueFamilyIndex = Vk.QueueFamilyIgnored,
            SrcAccessMask = AccessFlags.TransferWriteBit, DstAccessMask = access
        };
        vk.CmdPipelineBarrier(commandBuffer, PipelineStageFlags.TransferBit, stages, 0, 0, null, 1, &barrier, 0, null);
        phases.ArenaTransferBytes = size;
        phases.ArenaSourceMemoryFlags = (uint)migrationSource.MemoryFlags;
        phases.ArenaDestinationMemoryFlags = (uint)vertexArena.MemoryFlags;
        phases.ArenaTransferRecord.End(start);
    }

    private void RetireArena(ref FramePhases phases)
    {
        if (retiredPrefix == 0)
            return;

        if (TerrainMode == TerrainRenderMode.Verify)
        {
            foreach (var mesh in meshes.Values)
            {
                if (mesh.FirstVertex >= retiredPrefix)
                    continue;
                ulong offset = mesh.FirstVertex * (ulong)VoxelGpuVertex.Stride;
                int bytes = checked((int)mesh.AllocationBytes);
                var oldData = new ReadOnlySpan<byte>((byte*)retiredArena.Address + offset, bytes);
                var newData = new ReadOnlySpan<byte>((byte*)vertexArena.Address + offset, bytes);
                if (!oldData.SequenceEqual(newData))
                    throw new InvalidOperationException("A terrain mesh changed during vertex arena migration.");
            }
            VerifiedArenaCopies++;
        }

        var phase = phases.Start();
        DestroyMappedBuffer(retiredArena);
        retiredArena = default;
        retiredPrefix = 0;
        phases.ArenaRetire.End(phase);
    }

    private void PrepareTerrain(LodDrawList cut, Matrix4x4 viewProjection, ref FramePhases phases)
    {
        EnsureCandidateCapacity(cut.Chunks.Count + cut.Tiles.Count + (cut.Sections?.Count ?? 0) +
            (cut.Volumes?.Count ?? 0), ref phases);
        frustum = TerrainFrustum.From(viewProjection);
        candidateCount = 0;
        if (cut.Volumes is { } volumes)
            foreach (var volume in volumes)
                AddCandidate(MeshKey.Volume(volume));
        if (cut.Sections is { } sections)
            foreach (var section in sections)
                AddCandidate(MeshKey.Section(section));
        foreach (var coord in cut.Chunks)
            AddCandidate(MeshKey.Fine(coord));
        foreach (var tile in cut.Tiles)
            AddCandidate(MeshKey.Coarse(tile));
    }

    private void AddCandidate(MeshKey key)
    {
        if (!meshes.TryGetValue(key, out var mesh))
            return;
        var origin = key.Position;
        int size = Terrain.ChunkSize << Math.Max(0, key.Level);
        var tile = LodTile.At(key.Origin, Math.Max(0, key.Level));
        ((TerrainCandidate*)candidates.Address)[++candidateCount] = new TerrainCandidate
        {
            Origin = origin,
            Min = new Vector4(origin.X, key.HasVerticalBounds ? origin.Y : tile.BottomY(terrainHeight), origin.Z, 0),
            Max = new Vector4(origin.X + size, key.HasVerticalBounds ? origin.Y + size : tile.TopY(terrainHeight), origin.Z + size, 0),
            VertexCount = mesh.VertexCount,
            FirstVertex = mesh.FirstVertex,
            Coarse = key.IsCoarse ? 1u : 0u
        };
    }

    private void BindTerrainVertices(Buffer geometry)
    {
        var bindings = stackalloc Buffer[] { geometry, candidates.Buffer };
        var offsets = stackalloc ulong[] { 0, 0 };
        vk.CmdBindVertexBuffers(commandBuffer, 0, 2, bindings, offsets);
    }

    private uint DrawTerrainDirect(bool profile)
    {
        uint visible = 0;
        var data = (TerrainCandidate*)candidates.Address;
        for (uint i = 1; i <= candidateCount; i++)
        {
            var candidate = data[i];
            if (TerrainMode != TerrainRenderMode.Unculled && !frustum.Intersects(candidate.Min, candidate.Max))
                continue;
            vk.CmdDraw(commandBuffer, candidate.VertexCount, 1, candidate.FirstVertex, i);
            if (profile)
                ProfileSubmission = ProfileSubmission.Add(candidate.Coarse != 0, candidate.VertexCount);
            visible++;
        }
        return visible;
    }
}
