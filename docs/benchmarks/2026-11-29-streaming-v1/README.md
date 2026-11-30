# Eerste streamingvlucht

Op 29 november 2026 draaiden twee Release-runs van `streaming-flight-v1` op de RTX 2070 Super met driver 621.01. Beide gebruikten seed 1337, een verborgen Vulkan-venster op 1920 × 1080 en immediate present. De camera vloog van X = 48 naar −64, door naar 144, terug naar −64 en naar het startpunt. De route verifieerde een wijziging op de laadgrens na unload en reload.

~~~powershell
dotnet run -c Release -- --stream-benchmark
~~~

| Metriek | Run 1 | Run 2 |
| --- | ---: | ---: |
| Frames | 2.640 | 2.640 |
| Frametijd p50 | 1,343 ms | 1,347 ms |
| Frametijd p99 | 2,577 ms | 2,633 ms |
| Frametijd p99,9 | 3,269 ms | 3,890 ms |
| Langste frame | 4,192 ms | 4,626 ms |
| Piek actieve chunks en meshes | 49 / 49 | 49 / 49 |
| Piek uitstaande jobs | 4 | 4 |
| Piek mesh-uploads per frame | 3 | 3 |
| Piek resident Vulkan-meshallocaties | 6.537.024 bytes | 6.537.024 bytes |

De camera en checkpoints kwamen frame voor frame overeen. De volgorde waarin workerjobs klaar zijn mag per run verschillen. Het meshgeheugen is gemeten na de uploadstap en omvat de resident chunkmeshes. Tijdelijke vervangingen, CPU-data en andere Vulkan-resources vallen buiten die meting.

De vaste benchmark is opnieuw gedraaid en leverde dezelfde routehash als de [uncapped nulmeting](../2026-11-29-uncapped-v2/README.md). Gebruik de streamingroute als eigen referentie voor toekomstig werk aan streaming. De twee routes hebben verschillende terreinen, camera's en workloads.

- Run 1 met [samenvatting](run-1/summary.json) en [frametrace](run-1/frames.csv).
- Run 2 met [samenvatting](run-2/summary.json) en [frametrace](run-2/frames.csv).
