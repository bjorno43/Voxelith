using System.Collections;
using System.Reflection;
using System.Runtime.CompilerServices;
using Voxelith.World;

namespace Voxelith.Benchmarks;

// Cold census after the settled route. Read the actual .NET backing storage of both revisions
// without retaining sections or adding counters to the production dictionaries.
internal static class SectionStoreFootprint
{
    private static readonly BindingFlags Fields = BindingFlags.Instance | BindingFlags.NonPublic;
    private static long Align(long bytes) => (bytes + IntPtr.Size - 1) & -IntPtr.Size;

    public static object Measure(Terrain terrain, VolumeLodStreamer? volume, long arrayHeader)
    {
        var sections = (Dictionary<SectionCoord, SectionData>)Field(terrain, "sections");
        var arrays = new HashSet<Array>(ReferenceEqualityComparer.Instance);
        var backing = typeof(SectionData).GetFields(Fields).Where(f => f.FieldType.IsArray).ToArray();
        void Collect(SectionData data)
        {
            foreach (var field in backing)
                if (field.GetValue(data) is Array a) arrays.Add(a);
        }
        foreach (var data in sections.Values) Collect(data);
        long nearPayload = arrays.Sum(a => (long)Buffer.ByteLength(a));
        long nearIndex = Container(sections, arrayHeader) + Container(Field(terrain, "columns"), arrayHeader);
        long edits = EditStore((IDictionary)Field(terrain, "edits"), arrayHeader);
        int cacheEntries = 0, detailEntries = 0;
        if (volume != null)
        {
            var grids = (Dictionary<VolumeBrick, VolumeGrid>)Field(volume, "grids");
            cacheEntries = grids.Count;
            var detail = typeof(VolumeGrid).GetField("detail", Fields)!;
            foreach (var grid in grids.Values)
                if (grid.Brick.Level == 0) { detailEntries++; Collect((SectionData)detail.GetValue(grid)!); }
        }
        long payload = arrays.Sum(a => (long)Buffer.ByteLength(a));
        long headers = arrays.Count * arrayHeader;
        long padding = arrays.Sum(a => Align(Buffer.ByteLength(a)) - Buffer.ByteLength(a));
        long inline = (long)cacheEntries * Unsafe.SizeOf<SectionData>();
        long metadata = nearIndex + edits + inline + headers + padding;
        return new { NearSections = sections.Count, NearPayload = nearPayload, NearIndex = nearIndex,
            EditDictionaries = edits, CacheGrids = cacheEntries, DetailGrids = detailEntries, CacheSectionInline = inline,
            DistinctArrays = arrays.Count, Headers = headers, Padding = padding, Payload = payload,
            Metadata = metadata, TotalSectionBytes = payload + metadata };
    }

    private static object Field(object owner, string name) => owner.GetType().GetField(name, Fields)!.GetValue(owner)!;

    private static long EditStore(IDictionary dictionary, long header)
    {
        long bytes = Container(dictionary, header);
        foreach (DictionaryEntry pair in dictionary)
            if (pair.Value is IDictionary child) bytes += EditStore(child, header);
        return bytes;
    }

    private static long Container(object container, long header)
    {
        var type = container.GetType();
        // Warm the default constructor before taking the allocation sample.
        GC.KeepAlive(Activator.CreateInstance(type));
        long start = GC.GetAllocatedBytesForCurrentThread();
        GC.KeepAlive(Activator.CreateInstance(type));
        long bytes = GC.GetAllocatedBytesForCurrentThread() - start;
        foreach (var view in new[] { "_keys", "_values" })
            if (type.GetField(view, Fields)?.GetValue(container) != null) bytes += 3 * IntPtr.Size;
        foreach (var name in new[] { "_entries", "_buckets" })
        {
            if (type.GetField(name, Fields)!.GetValue(container) is not Array storage) continue;
            var element = storage.GetType().GetElementType()!;
            var size = typeof(Unsafe).GetMethod(nameof(Unsafe.SizeOf))!.MakeGenericMethod(element);
            bytes += header + Align((long)storage.Length * (int)size.Invoke(null, null)!);
        }
        return bytes;
    }
}
