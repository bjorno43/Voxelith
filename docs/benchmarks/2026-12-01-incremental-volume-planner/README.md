# D2 · Incrementele volumetrische LOD-planning

D2 bouwt voort op de worker, revisiecontrole en installatie uit D1. De planner en publicatiemodus blijven afzonderlijke keuzes. De hoofdvergelijking gebruikt `--volume-planner async` voor de volledige D1-solver en `--volume-planner incremental` voor D2. Met `topology` en `frontier` zijn de tussenstappen afzonderlijk meetbaar. [D1-referentie](../2026-12-01-async-volume-planner/README.md)

| Planner | Cameratopologie | 2:1-balans | Buurrelaties en lokale groepen |
| --- | --- | --- | --- |
| `async` | Volledige opbouw | Volledige bladscans | Bestaande graaf en jagged arrays |
| `topology` | Cameradelta’s | Volledige bladscans | Bestaande graaf en jagged arrays |
| `frontier` | Cameradelta’s | Werkfront | Bestaande graaf en jagged arrays |
| `incremental` | Cameradelta’s | Werkfront | Compacte buurkeys en groepen vanuit bladdelta |

## Correctheid en grenzen

De worker onderhoudt de cameragestuurde splits en de benodigde balanssplits in afzonderlijke structuren. Behouden roots buiten de wijziging en subbomen die in beide detailvensters volledig zijn verfijnd, blijven beschikbaar. Voor afwijkende roots bezoekt de planner de relevante takken. Alleen bladeren naast toegevoegde of verdwenen splits worden bijgewerkt. De vensterberekening en de gewenste detailregels worden gedeeld met de volledige solver.

Een split op niveau L veroorzaakt waar nodig steun voor een split op niveau L+1 aan de overkant van het omvattende vlak. De voorouders van die buur krijgen ook steun. Elke afhankelijkheid loopt naar een hoger niveau. Daardoor kan het werkfront per niveau afwerken, inclusief het verwijderen van steun wanneer een split verdwijnt. Bij verschuiving van de rootgrens komen ook de getroffen randroots in het werkfront. Daardoor kan een oude balanssplit verdwijnen bij coarsening. Bij overschrijding van de werkfront- of metadatagrens probeert de worker dezelfde aanvraag met de volledige solver. [Topologieplanner](../../../World/VolumeTopologyPlanner.cs)

De regel dwingt dezelfde minimale balansafsluiting af als de bladscan. Als een blad op niveau L-1 aan een blad van niveau L+1 of hoger zou grenzen, ligt zijn ouder op de buitenzijde van de omvattende cel op L+1. De split van die ouder activeert de benodigde split aan de overkant. Buiten het geselecteerde rootbereik en bij de echte Y-grens geldt de bestaande afwezigheid van een buur.

Per buurrelatie bewaart de cache één vlakgeordende reeks brickkeys, met een teller voor elk van de zes zijden. De laatste gewenste cut en het epoch van de publicatiebasis kunnen een index behouden. Voor die basis bewaart de worker alleen het epoch en de gepakte relaties. Toegevoegde of verdwenen bladeren invalideren de betrokken buurrelaties. De overige pagina’s worden gedeeld. De groepengraaf en meshstaging vragen dezelfde gepakte relatie op. De meshplanner zoekt de actuele voxelgrids op bij het plannen van de meshtaak. Als de echte publicatiebasis gelijk is aan de vorige gewenste cut, gebruikt de groepengraaf de bladdelta direct. Bij een hybride of afwijkende basis bepaalt ze eerst de setverschillen en loopt ze daarna dezelfde transitieve afhankelijkheden af. [Buurcache](../../../World/VolumeFacePlan.cs) · [Groepsplanner](../../../World/VolumePublication.cs)

`--incremental-volume-smoke` vergelijkt 216 opeenvolgende snapshots in ondiepe en hoge werelden, inclusief negatieve Y-coördinaten. De test vergelijkt bladkeys, bladdelta’s en geordende buurrelaties. Cameraroutes bevatten ook coarsening, gewijzigde vensters en teleports. De publicatieregressie houdt uploads tegen, controleert de tussenpartities, verwerpt een verouderd resultaat na een edit en vergelijkt de exacte selectie nadat de camera stilstaat.

## Meetmethode

~~~powershell
dotnet build -c Release
dotnet exec bin/Release/net10.0/Voxelith.dll --incremental-volume-smoke
./Benchmarks/Run-VolumePlannerMatrix.ps1 -Repeats 1 -PriorityOnly -IsolateD2 -Reference async -Candidate incremental
./Benchmarks/Run-VolumePlannerMatrix.ps1 -Reference async -Candidate incremental
./Benchmarks/Read-VolumePlannerMatrix.ps1 -Directory artifacts/benchmarks/d2-<run>
~~~

De geïsoleerde vergelijking gebruikt de hoge verticale wereld, verticale stress en Alpine 15 × 15 op de RTX 2070 SUPER met dezelfde routes en instellingen als D1. Bij lokale publicatie worden de vier workerplanners naast elkaar gemeten. Bij volledige publicatie worden de D1- en D2-eindvarianten gemeten. De volledige matrix gebruikt vijf gepaarde herhalingen voor alle acht routes en beide publicatiemodi. De lange stresstest duurt 63 seconden.

`WorkerTotalMs` telt de gemeten wall-clocktijd binnen alle workerberekeningen op. Planadoptie loopt van dispatch tot installatie op de hoofdthread. `ReferenceFaceQueries` telt vlakaanvragen in de volledige balanceringsscans. `BalanceVisits` telt behandelde splits in het werkfront. Die twee tellers hebben verschillende eenheden. `RootsReused` en `LeavesReused` beschrijven hergebruik tegenover de vorige gewenste cut. `FacesRetained` telt relaties die over een topologieversie heen in de cache blijven. `FacesReused` telt ook cachehits tussen groepengraaf en staging binnen dezelfde versie. Allocaties tellen tijdelijke objecten mee. GC-tijden meten procespauzes die samenvallen met de betreffende werkfase. De schatting van residente planningmetadata is afzonderlijk gerapporteerd.

## Afzonderlijke optimalisaties

Per cel staat totale workertijd in ms en gemiddelde workerallocatie per plan in MiB. Deze lokale vergelijking heeft één run per cel.

| Route | D1 async | Alleen cameradelta’s | Ook het balanswerkfront | Ook buurcache en compacte groepen |
| --- | ---: | ---: | ---: | ---: |
| Vertical 65.536 hoog | 402,3 / 4,72 | 458,5 / 5,15 | 388,8 / 4,61 | 321,3 / 1,63 |
| Vertical stress | 400,1 / 4,78 | 465,1 / 5,17 | 368,7 / 4,31 | 301,6 / 1,56 |
| Alpine 15 × 15 | 306,4 / 0,67 | 387,2 / 0,77 | 179,1 / 0,53 | 188,3 / 0,27 |

Op deze routes was cameradelta alleen trager. Het bijwerken en opnieuw materialiseren van de cameracut voegde werk toe terwijl de volledige balansscan bleef draaien. Het werkfront bracht de workertijd terug. De buurcache en compacte componenten brachten vooral de allocatie per plan verder omlaag. Voor Alpine was de totale workertijd van de eindvariant in deze enkele run iets hoger dan die van `frontier`. Met volledige publicatie daalde de totale workertijd voor hoog, stress en Alpine respectievelijk van 246,7 naar 210,3 ms, van 201,3 naar 190,7 ms en van 247,7 naar 165,6 ms. Geen pilotvlucht kwam boven 16,67 ms. De geïsoleerde runs dateren van vóór de wijziging die de publicatiebasis uitsluitend op epoch bewaart. De volledige matrix gebruikt die wijziging. [Afzonderlijke metingen](isolated.csv)

## Drie prioriteitsroutes

Per cel staat eerst de volledige D1-worker en dan D2. Totale workertijd per run, gemiddelde allocatie per plan, p99,9 en herstel zijn medianen uit vijf runs. Het maximale frame komt uit alle vijf runs.

| Route | Publicatie | Workertijd (ms) | Allocatie per plan (MiB) | Vlucht-p99,9 (ms) | Max. vluchtframe (ms) | Herstel (s) |
| --- | --- | ---: | ---: | ---: | ---: | ---: |
| Vertical 65.536 hoog | full | 252,3 / 212,6 | 5,09 / 1,38 | 5,79 / 4,70 | 11,31 / 17,72 | 1,15 / 1,19 |
| Vertical 65.536 hoog | local | 407,8 / 328,7 | 4,72 / 1,60 | 5,38 / 4,66 | 12,15 / 9,68 | 1,24 / 1,24 |
| Vertical stress | full | 208,0 / 203,9 | 4,66 / 1,47 | 5,76 / 5,24 | 11,40 / 12,34 | 0,41 / 0,27 |
| Vertical stress | local | 385,1 / 304,2 | 4,55 / 1,58 | 5,67 / 5,25 | 12,83 / 10,62 | <0,01 / 0,45 |
| Alpine 15 × 15 | full | 245,8 / 168,8 | 1,49 / 0,42 | 3,75 / 3,70 | 7,02 / 6,45 | 0,04 / 0,04 |
| Alpine 15 × 15 | local | 301,1 / 188,2 | 0,62 / 0,28 | 3,95 / 3,76 | 6,61 / 7,75 | 0,03 / 0,03 |

Op de hoge route met volledige publicatie zat van het frame van 17,72 ms 17,41 ms in het voorafgaande renderpad. Het interval bevatte 0,0003 ms gemeten planinstallatie en 0,0245 ms totale streamingtijd. De trace meet het grootste deel van deze uitschieter binnen de renderaanroep. De onderliggende oorzaak binnen die aanroep is niet verder vastgesteld. De mediane p99,9 daalde in alle zes prioriteitsconfiguraties.

De dertig D2-runs op deze routes gebruikten samen 189.524 werkfrontbezoeken. De dertig D1-runs deden 60.259.350 vlakaanvragen in de volledige balansscans. D2 hergebruikte cumulatief 56.760 camerawortels en 2.438.817 bladkeys. De buurcache behield 2.191.092 relaties over versiegrenzen en beantwoordde 2.356.732 aanvragen uit de cache. De worker registreerde 840.773 nieuwe relaties. Een cachehit kan uit een eerdere versie komen of uit eerder werk in dezelfde versie.

Op deze routes overschreed D2 het installatiebudget in 268 van 190.344 bemonsterde frames. Bij D1 was dit 285 van 190.718. De maxima inclusief laden waren respectievelijk 4,28 en 5,07 ms. De geschatte gecombineerde planningsmetadata piekte op 14,41 MiB bij D2 en 10,44 MiB bij D1. De procespauzes die samenvielen met de planningworker telden over de dertig runs op tot 93,89 ms bij D2 en 551,20 ms bij D1.

## Langdurige stresstest

De lokale D2-route liep 63 seconden en registreerde 37.004 vluchtframes. P99,9 was 5,40 ms en het maximum 11,77 ms. De historische D1-run kwam op 4,84 en 9,80 ms. Beide runs behielden cameradekking. De exacte selectie was na stilstand bij D2 binnen 0,56 s terug. De D1-run mat 0,28 s. De D2-worker verwerkte 147 plannen met 834,99 ms totale workertijd en 253,24 MiB totale allocatie. In de historische D1-run alloceerde de worker 818,97 MiB over 152 plannen. De mediane werkbelasting en hersteltijd op de korte routes zijn gebaseerd op vijf herhalingen. Voor de lange route gaat het om één run per versie.

Er waren 27 installaties boven 1 ms in 34.309 bemonsterde frames. Het hoogste installatieverbruik was 3,52 ms inclusief laden. De geschatte gecombineerde planningsmetadata piekte op 13,26 MiB. De arena piekte op 64 MiB. D2 registreerde nul staging-annuleringen, verworpen plannen en solverfallbacks op deze route.

## Resultaat volledige matrix

De 160 vergelijkingsruns omvatten 16 route- en publicatiecombinaties, steeds vijf keer per planner. In alle zestien combinaties daalden de mediane totale workertijd per run en de gemiddelde allocatie per plan. Over de tachtig korte runs per planner daalde de totale workertijd van 19,26 naar 13,07 seconden, ongeveer 32%. De workerallocatie daalde van 5,73 naar 1,92 GB, ongeveer 67%. Procespauzes tijdens workerberekeningen daalden van 835,44 naar 175,21 ms over dezelfde runs.

Over de tachtig D2-runs en de lange stresstest samen was het hoge renderframe van 17,72 ms de enige overschrijding van 16,67 ms. De planningindicator uit D1 markeerde nul overschrijdingen. Er waren 684 installaties boven 1 ms op 475.383 bemonsterde frames, circa 0,14%. De hoogste installatie bleef 4,28 ms inclusief laden. De grootste schatting van gelijktijdige planningsmetadata bleef 14,41 MiB. De hoogste workerduur was 105,45 ms en de hoogste adoptielatency vanaf dispatch 300,45 ms inclusief laden. Er waren nul solverfallbacks, budgetfallbacks of vluchtframes buiten de actieve cameradekking.

[Matrix met 160 vergelijkingsruns en de lange stresstest](matrix.csv). De lokale logs staan in `artifacts/benchmarks/d2-20261201T173755`. De oorspronkelijke D1-matrix is afzonderlijk bewaard.

## Aanbevolen standaard

`incremental + full` is de beste kandidaat. Bij de drie prioriteitsroutes had volledige publicatie telkens minder totale workertijd dan lokale publicatie met D2. P99,9 verschilde bij de drie routes maximaal 0,06 ms tussen beide publicatiemodi. Op hoge, stress- en Alpine-routes waren de mediane hersteltijden met volledige publicatie 1,19, 0,27 en 0,04 s. Met lokale publicatie waren die 1,24, 0,45 en 0,03 s. Lokale publicatie blijft bruikbaar als onafhankelijke groepen eerder beschikbaar moeten komen. De CLI houdt beide publicatiemodi en de bestaande veilige standaardinstellingen beschikbaar.

## Vulkan en regressies

De Release-build slaagde zonder waarschuwingen. De incrementele pariteits- en publicatietest slaagde, samen met de bestaande async-, volume-, verticale, sectie-, Alpine-, planner-, save-, streaming-, grafische en Vulkan-lifetime-smokes.

De Vulkan-validatielaag was actief voor beide verticale D2-publicatiemodi, Alpine local, de D2-zichttest en de grafische smokes. De Verify-runs vergeleken 7.748.970 GPU-kandidaten en acht arenakopieën. De zichttest registreerde opnieuw 58 axiale en 178 diagonale LOD 6-pixels op 2.056–2.096 voxels. Er waren nul Vulkan-validatiefouten en -waarschuwingen. [Lokale validatielogs](../../../artifacts/benchmarks/d2-validation-20261201T181357)
