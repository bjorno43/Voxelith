# Uncapped nulmeting

Op 29 november 2026 draaiden tien afzonderlijke processen met dezelfde Release-build, route en instellingen op de RTX 2070 Super met NVIDIA-driver 621.01. Elke run gebruikte 1920 × 1080, seed 1337, een verborgen venster en `VK_PRESENT_MODE_IMMEDIATE_KHR`. Vulkan-validatie, VSync en de app-caps stonden uit. Eén route was opwarming, gevolgd door acht gemeten rondes per run. Alle tien route-hashes, build-hashes en GC-delta's zijn tegen de ruwe uitvoer gecontroleerd.

~~~powershell
./Benchmarks/Run-BenchmarkSuite.ps1
~~~

## Resultaten over 38.400 frames

| Tijd in ms | p50 | p95 | p99 | p99,9 | Max |
| --- | ---: | ---: | ---: | ---: | ---: |
| Tussen renderstarts | 1,174 | 1,326 | 2,032 | 3,178 | 5,917 |
| CPU-werk | 0,042 | 0,069 | 0,653 | 1,846 | 4,503 |
| CPU-syncaanroepen | 1,129 | 1,238 | 1,554 | 1,950 | 4,502 |
| GPU-commando's | 0,373 | 0,376 | 0,376 | 0,377 | 0,393 |
| Tussen renderstarts, alleen editframes | 2,317 | 3,154 | 5,068 | 5,917 | 5,917 |
| Tussen renderstarts, frames zonder edit | 1,173 | 1,296 | 1,629 | 2,073 | 4,556 |

De p99,9 per run varieerde van 2,96 tot 3,86 ms. Geen frame overschreed 50 ms. Bij de mediaan domineerde de tijd in de CPU-syncaanroepen. De GPU-timestamps lagen in een veel smallere bandbreedte. Die timestamps meten uitvoering van de framecommando's, terwijl CPU-syncaanroepen ook wachten op beschikbaarheid en voorgaand werk kunnen omvatten. De [README](../../../README.md#benchmark) beschrijft de exacte meetscopes.

## Editkosten en GC

De 480 editframes kostten mediaan 1,101 ms rechtstreeks aan CPU-werk voor de edit. De afzonderlijke medianen waren 0,004 ms voor de voxelmutatie, 0,473 ms voor remeshing en 0,600 ms voor de CPU-upload.

| Herbouwde chunks | Wegnemen, mediaan | Herplaatsen, mediaan |
| --- | ---: | ---: |
| 1, binnen een chunk | 0,58 ms | 0,57 ms |
| 2, op een rand | 1,09 ms | 1,02 ms |
| 3, op een hoek | 1,58 ms | 1,56 ms |

In alle tien runs viel het langste frame op frame 920, het weghalen van een hoekvoxel in de tweede gemeten ronde. De frametijd lag tussen 4,84 en 5,92 ms. Remeshing nam daar 2,95 tot 3,39 ms in beslag en in die frame-intervallen veranderden de GC-tellers niet. Over de hele reeks was er GC-activiteit in 50 frame-intervallen en registreerde .NET in totaal 17,338 ms GC-pauzetijd. Op of boven de gepoolde p99,9-grens lagen 39 frames, waarvan 11 GC-activiteit hadden.

Twee aanvullende runs met `DOTNET_TieredCompilation=0` brachten het remeshing-deel van frame 920 terug tot 1,41 en 1,45 ms. De p99,9 over die hele runs lag wel hoger, op 3,70 en 4,15 ms. Dat maakt de specifieke piek gevoelig voor de runtime-instelling. De meting identificeert geen afzonderlijk JIT-event. Deze twee runs staan buiten de gepoolde tien. De app behoudt de bestaande runtime-instellingen.

- [Samenvatting per run en gepoolde resultaten](suite-summary.json)
- [Frame-intervallen met GC-activiteit](gc-frames.csv)
- [Alle ruwe CSV- en JSON-bestanden, inclusief twee diagnostische runs](raw-runs.zip)
