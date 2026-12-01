namespace Voxelith.World;

// Six adjacent entries per cell in the same XYZ order as the sampler. Large world-boundary
// bands are packed as they are generated, so their uncompressed output never lives on the heap.
internal readonly struct CoarseFaces(uint uniform, SectionData[]? pages)
{
    public bool IsUniform => pages == null;
    public uint Uniform => uniform;
    public uint Get(int offset) => pages == null ? uniform : pages[offset / SectionData.Volume].Get(offset % SectionData.Volume);
    public int PayloadBytes => pages == null ? 0 : pages.Length * System.Runtime.CompilerServices.Unsafe.SizeOf<SectionData>() +
        pages.Sum(page => page.PayloadBytes);

    internal ref struct Builder(int entries, Span<uint> buffer)
    {
        private readonly Span<uint> scratch = buffer;
        private readonly SectionData[] pages = new SectionData[(entries + SectionData.Volume - 1) / SectionData.Volume];
        private int used, written;
        public void Add(ReadOnlySpan<uint> faces)
        {
            while (!faces.IsEmpty)
            {
                int n = Math.Min(faces.Length, scratch.Length - used);
                faces[..n].CopyTo(scratch[used..]);
                faces = faces[n..];
                used += n;
                if (used == scratch.Length) Flush();
            }
        }
        private void Flush()
        {
            scratch[used..].Fill(scratch[used - 1]);
            pages[written++] = SectionData.PackCoarsePage(scratch);
            used = 0;
        }
        public CoarseFaces Finish()
        {
            if (used != 0) Flush();
            uint first = pages[0].Get(0);
            foreach (var page in pages)
                if (page.Diversity != 1 || page.Get(0) != first) return new(0, pages);
            return new(first, null);
        }
    }
}
