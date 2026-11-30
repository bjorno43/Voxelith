# Nulmeting van het eerste terrein

Op 29 november 2026 draaide `terrain-baseline-v1` twee keer met dezelfde Release-build op de RTX 2070 Super met NVIDIA-driver 621.01. Beide runs renderden het vaste terrein van 96 × 48 × 96 voxels op 1920 × 1080 met seed 1337, FIFO-presentatie en een verborgen venster. Vulkan-validatie stond uit.

De opdracht `dotnet run -c Release -- --benchmark` draaide destijds deze FIFO-route. In de huidige build start die opdracht één uncapped run.

| Metriek | Run 1 | Run 2 |
| --- | ---: | ---: |
| Opwarmframes | 120 | 120 |
| Gemeten frames | 480 | 480 |
| Meetduur | 4,80 s | 4,83 s |
| Frametijd p50 | 9,99 ms | 9,99 ms |
| Frametijd p95 | 10,58 ms | 10,36 ms |
| Frametijd p99 | 11,77 ms | 14,26 ms |
| Langste frame | 14,41 ms | 33,25 ms |
| Frames boven 50 ms | 0 | 0 |
| GPU-commando's p50 | 0,85 ms | 0,75 ms |
| GPU-commando's p99 | 2,99 ms | 6,14 ms |
| Gemeten managed allocaties | 3.840.096 bytes | 3.840.096 bytes |

De camera en alle zes edits kwamen exact overeen. De edits verwijderden en herplaatsten een voxel binnen een chunk, op een rand en op een hoek. De opeenvolgende edits herbouwden en uploadden respectievelijk 1, 1, 2, 2, 3 en 3 meshes. Alle gemeten managed allocaties vielen op de zes editframes.

Het grootste deel van de gemeten tijd zat aan de CPU-kant in wachten op de vorige Vulkan-fence, gemiddeld 9,81 en 9,87 ms. De GPU-timestamps meten de duur van de framecommando's en hebben een andere meetgrens. Het langste frame viel in run 2 samen met de eerste edit. Die edit kostte 0,36 ms aan CPU-meshing en 0,61 ms aan CPU-upload. De meting stelt de oorzaak van die uitschieter niet vast.

De cijfers zijn de referentie voor dit kleine, vaste terrein. De meetroute omvat nog geen streaming of LOD en meet geen zichtbare schermpresentatie.

- Run 1 met [samenvatting](run-1/summary.json) en [ruwe frametrace](run-1/frames.csv).
- Run 2 met [samenvatting](run-2/summary.json) en [ruwe frametrace](run-2/frames.csv).
