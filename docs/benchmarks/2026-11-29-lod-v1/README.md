# Eerste terrein-LOD

Op 29 november 2026 draaiden twee identieke Release-routes op de RTX 2070 Super met driver 621.01. Beide gebruikten 1920 × 1080, immediate present en een verborgen Vulkan-venster. De route vloog van X = 48 naar 640, door naar −300 en terug naar 48. Op beide verre checkpoints zat de aangepaste hoogte in een LOD 4-tegel met cellen van 16 voxels breed. Bij terugkeer was de oorspronkelijke, verwijderde voxel nog steeds weg in de detailmesh.

~~~powershell
dotnet run -c Release -- --lod-benchmark
~~~

| Metriek | Run 1 | Run 2 |
| --- | ---: | ---: |
| Gemeten frames | 2.460 | 2.460 |
| Frametijd p50 | 1,907 ms | 1,901 ms |
| Frametijd p99 | 4,871 ms | 4,507 ms |
| Frametijd p99,9 | 8,442 ms | 8,577 ms |
| Langste frame | 14,867 ms | 14,185 ms |
| GPU-commando's p50 | 0,866 ms | 0,865 ms |
| Piek zichtbare grove tegels | 178 | 176 |
| Piek resident grove tegels | 269 | 269 |
| Piek meshallocaties | 17.525.472 B | 17.525.472 B |

Beide runs bereikten 49 detailchunks, maximaal zes workerjobs en drie uploads per frame. De test controleerde bij de checkpoints dat de geselecteerde tegels samen het geplande gebied afdekken en dat een gemengde LOD-rand aan beide kanten een doorlopende verticale rand heeft.

Een afzonderlijke Vulkan-diepteuitlezing op 1080p gebruikte dezelfde zichtbare tegelstructuur. Vanaf een camera op Y = 225 bevatten twee pixels in de middelste schermkolom terrein voorbij 2.060 voxel-eenheden. De verste sample lag op ongeveer 2.092 horizontale eenheden. De kwaliteit van de overgangen is nog niet handmatig beoordeeld.

De meshallocaties omvatten de detailmeshes en de resident grove tegels, inclusief grovere oudertegels die tijdelijk als vervanging kunnen dienen. De grove mesh is een hoogteveld. De editprojectie bewaart veranderingen aan het oppervlak. Volumetrische details blijven aan de volledige voxelmeshes gekoppeld.

- Run 1 met [samenvatting](run-1/summary.json) en [ruwe frametrace](run-1/frames.csv).
- Run 2 met [samenvatting](run-2/summary.json) en [ruwe frametrace](run-2/frames.csv).
