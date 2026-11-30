# Migratie naar 16³-detailsecties

Gemeten op 30 november 2026 op de RTX 2070 SUPER met driver 621.01. De referentie is de dichte opslag uit `602f887`. Fase 1 is `e165d11`. De profilers draaiden in Release op 3440 × 1420, uncapped met Vulkan Immediate en GPU-frustumculling. De runs gebruiken de bestaande batched streaming en dezelfde route per generator. Hills en Alpine hebben elk hun eigen cameratraject.

## Fase 1

De vergelijkbare Alpine-run op 7 × 7 had 2,44 ms p99 tijdens de vlucht, tegenover 3,34 ms vóór de migratie. Laden tot detail en LOD gereed waren duurde 1,08 s tegenover 1,12 s. De zichtbare editlatency lag tussen 8,59 en 16,95 ms, tegenover 9,74 tot 15,43 ms. Eén run per versie geeft een controle op grote regressies. De test voor Vulkan-presentatie en de streaming-smoketest zijn op deze build geslaagd.

## Fase 2

Alle paren hieronder tonen dichte referentie → sectieopslag. De gemeten p99 komt uit het vluchtdeel. De meshpayload is de piek tijdens de vlucht. De voxelpayload komt uit het volledig geladen venster vlak vóór de route.

| Wereld | Voxelpayload (MiB) | Meshpayload (MiB) | Vlucht p99 (ms) | Initieel geladen (s) | Herstel na vlucht (ms) |
| --- | ---: | ---: | ---: | ---: | ---: |
| Hills 7 × 7 | 0,57 → 0,30 | 4,33 → 4,34 | 2,36 → 2,55 | 1,05 → 1,06 | 2,4 → 2,5 |
| Hills 37 × 37 | 16,04 → 8,42 | 38,35 → 38,36 | 3,38 → 3,38 | 2,63 → 2,58 | 2,9 → 2,9 |
| Hills 103 × 103 | 124,32 → 65,45 | 268,53 → 268,57 | 10,03 → 10,04 | 16,84 → 16,86 | 369 → 378 |
| Alpine 7 × 7 | 0,77 → 0,46 | 11,61 → 11,63 | 3,34 → 2,34 | 1,12 → 1,10 | 2,5 → 2,4 |
| Alpine 37 × 37 | 21,39 → 13,32 | 98,53 → 98,89 | 7,59 → 4,79 | 3,38 → 3,26 | 4,1 → 4,0 |

Tijdens de grootste Hills-run steeg de gemiddelde hoofdthreadallocatie in de vlucht van 5.899 naar 8.432 bytes per frame. Gemiddeld kostte de hoofdthread 1,35 → 1,45 ms en de GPU 3,47 → 3,46 ms. Beide runs kwamen tijdens de vlucht minimaal op 10.506 van de 10.609 kolommen. Kleinere vensters waren in deze routes al resident toen de herstelfase begon. Hun gemeten herstel omvat één renderframe.

Residentie op 103 × 103 Hills gebruikte na de migratie 953 KiB aan opgeslagen sectie- en kolomsleutels en bijbehorende waarden. Dit cijfer telt dictionarystructuren, reservecapaciteit, arrayheaders en tijdelijke snapshots niet mee. De oude voxelpayload is berekend uit het aantal residente kolommen maal 16 × 16 × generatorhoogte. De renderer meet de meshpayload afzonderlijk.

De vaste Hills-editroute draaide op 1920 × 1080 met dezelfde routehash. De mediane edit-CPU-tijd was 1,141 → 1,143 ms. Over de 48 editframes daalden de gemeten renderthreadallocaties van 4.580.608 naar 4.221.952 bytes. Deze route meet synchrone editkosten.

Op Alpine meet de aparte route vier edits tot een succesvolle presentaanroep met de bijgewerkte mesh. Het bereik op 7 × 7 was 9,74–15,43 → 10,90–20,11 ms. Op 37 × 37 was het 13,08–18,45 → 14,85–19,37 ms. Een tweede paar op 37 × 37 gaf 4,62 → 4,71 ms p99 tijdens de vlucht en 15,97–18,67 → 15,75–19,64 ms editlatency. De 7,59 ms uit de eerste referentierun herhaalde zich niet. De vier edits per run geven een beperkte steekproef.

## Reproduceren

```powershell
dotnet build -c Release
dotnet exec bin/Release/net10.0/Voxelith.dll --section-smoke
dotnet exec bin/Release/net10.0/Voxelith.dll --save-smoke
dotnet exec bin/Release/net10.0/Voxelith.dll --profiler-benchmark capture uncapped gpu --detail-radius 51 --streaming-stage batched --streaming-study
dotnet exec bin/Release/net10.0/Voxelith.dll --alpine-benchmark gpu --detail-radius 18
dotnet exec bin/Release/net10.0/Voxelith.dll --benchmark
```

De samenvattingen en ruwe CSV's staan lokaal onder `artifacts/benchmarks/`. Zie `artifacts/benchmarks/vertical/` voor de logs van de gekoppelde runs en de vaste editroute.

De ingebouwde GPU-verificatie op Alpine 7 × 7 controleerde 800.759 kandidaten en twee arenakopieën. De afzonderlijke Vulkan-validatielaag was op deze machine niet beschikbaar (`ErrorLayerNotPresent`).

Eén run van `--smoke` sloot op fase 2 na de geslaagde render- en resizecontroles af met de Windows-code `0xC0000374` (heapcorruptie). De dichte referentie en de herhaling op fase 2 sloten correct af. De oorzaak is onbekend. `--stream-smoke` sloot op beide sectiefases correct af.
