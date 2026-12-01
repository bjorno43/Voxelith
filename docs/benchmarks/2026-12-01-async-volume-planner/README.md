# D1 · Volledige volumetrische planner op een worker

De plannerkeuze is onafhankelijk van `--volume-publication full|local`. Met `--volume-planner async` plant de engine op één worker. De synchrone planner blijft standaard. Beide plannen met dezelfde rootselectie, hiërarchische splits en 2:1-balancering. Ook de graaf voor lokale groepen is dezelfde. [Technisch ontwerp](../../volume-planning-design.md) · [Mijlpaal C](../2026-12-01-volume-publication/README.md)

~~~powershell
dotnet build -c Release
dotnet exec bin/Release/net10.0/Voxelith.dll --async-volume-smoke
./Benchmarks/Run-VolumePlannerMatrix.ps1
./Benchmarks/Read-VolumePlannerMatrix.ps1 -Directory artifacts/benchmarks/d1-<run>
~~~

De matrix kent acht routes, twee publicatiemodi en twee planners, telkens met vijf onafhankelijke processen. De eerste reeks bevat de hoge verticale wereld, verticale stress en Alpine 15 × 15. De lange stresstest herhaalt de route zeven keer voor 63 seconden vlucht. De GPU-runs zijn serieel. De volgorde van de modi wisselt per ronde. De hoge en stressroute gebruiken 15 × 15 × 11 detailsecties en 2.048 XZ en 1.024 Y zicht. De legacywerelden gebruiken hun instellingen uit C. Resolutie, seed, GPU-culling en Immediate zijn dezelfde.

[Matrix met 160 vergelijkingsruns en één lange stresstest](matrix.csv). De lokale logs staan in `artifacts/benchmarks/d1-20261201T162518`.

## Overdracht en budget

De worker krijgt een gepubliceerde, leesbare cut, een begrensde onveranderlijke set dirty brickkeys, een aanvraag-ID, een topologie-epoch en de editrevisie. De hoofdthread houdt de grids en Vulkan-meshes in eigendom. Het resultaat en zijn lege stageadministratie gaan via één taak naar de hoofdthread. Nieuw camerawerk vervangt één wachtende aanvraag. Een lopend plan kan afmaken zolang het nog bruikbare dekking kan bieden. Verwerping vindt plaats bij ongeldige revisie, basis of dekking. Teleports buiten het bereik krijgen als volgende aanvraag een grove selectie. De oude tekenlijst blijft actief tot de beschikbare vervanging is gecontroleerd.

De hoofdthread verwerkt installatie, validatie, tekenlijstopbouw, hybride index en cache-opruiming in stappen. De stopwatch telt de streamingupdates en de extra verwerking vlak vóór de render bij elkaar op. De scheduler stopt vrijwillig rond 0,8 ms voor een doelbudget van 1 ms. Afhankelijkheden worden in kleine stappen getoetst. Tekenlijsten gebruiken pagina’s van 128 meshes. Een partiële transactie bereidt de gewijzigde indexpagina’s voor en publiceert de nieuwe toestand in één stap. Een kleine pagina kopieert maximaal 64 sleutels. De grovere fallback blijft één transactie. Opschoning retireert de oude meshes via de bestaande rendererwachtrij. De actieve index wordt alleen na herstelde en gevalideerde grensdekking vervangen.

De worker telt mee in het bestaande volumewerkbudget. Het resultaat heeft een conservatieve metadataschatting met een harde grens van 16 MiB per resultaat. Daarnaast blijven de bestaande limieten voor bricks, actieve meshpayload en arena gelden. De meetmatrix rapporteert de gecombineerde schatting voor actieve, gestagede en voorbereide metadata. Allocaties per fase zijn apart gemeten. Die cijfers omvatten tijdelijk werk en zijn daardoor geen meting van residente metadata. GC-pauzes zijn procesbreed en beschrijven de overlap met de worker of hoofdthreadfase. Ze zijn geen twee onafhankelijke pauzetellers.

`async-plans.csv` registreert resultaten en installaties per aanvraag. De latency begint bij dispatch op de worker. `publication.csv` bevat het werkelijk verbruikte installatiebudget per frame en de bestaande renderfasen. Een frame boven 16,67 ms met synchrone planning of meer dan 1 ms installatie wordt gemarkeerd voor analyse. De trace kan tonen hoeveel tijd de gemarkeerde fasen in dat frame in beslag namen.

## Drie prioriteitsroutes

Per cel staat eerst `sync` en dan `async`. P99,9, herstel en edit-to-present zijn medianen. Het maximum is over vijf herhalingen.

| Route | Publicatie | Vlucht-p99,9 (ms) | Max. vluchtframe (ms) | Herstel (s) | Edit-to-present (ms) |
| --- | --- | ---: | ---: | ---: | ---: |
| Vertical 65.536 hoog | full | 6,23 / 7,33 | 27,40 / 15,70 | 3,57 / 1,27 | 16,8 / 9,3 |
| Vertical 65.536 hoog | local | 13,19 / 5,16 | 70,18 / 16,30 | 2,37 / 1,25 | 20,8 / 9,8 |
| Vertical stress | full | 4,08 / 5,88 | 23,15 / 15,39 | 1,94 / <0,01 | 16,5 / 8,4 |
| Vertical stress | local | 10,30 / 5,53 | 55,87 / 15,41 | 1,25 / 0,03 | 20,7 / 9,2 |
| Alpine 15 × 15 | full | 5,04 / 3,87 | 17,33 / 6,96 | 0,76 / 0,04 | 11,0 / 8,7 |
| Alpine 15 × 15 | local | 8,16 / 3,73 | 24,88 / 7,08 | 0,43 / 0,03 | 15,8 / 7,7 |

Alle dertig asynchrone vluchten bleven onder 16,67 ms. De mediaan van de streamingdoorvoer steeg in alle zes paren. Op de hoge lokale route ging de snelheid van 910 naar 1.876 grids per seconde en van 393 naar 878 uploads per seconde. Deze vergelijking omvat de worker én de extra verwerking vóór de render. De langzaamste eerste edit was per asynchrone modus incidenteel hoger dan bij sync. De individuele waarden staan in de matrix.

De teller registreerde 292 werkelijke overschrijdingen van 1 ms in 189.446 frames met installatiemetingen. Het gemeten maximum was 7,65 ms, inclusief laden. De stopwatch begrenst het starten van verdere stappen. JIT, GC en threadplanning kunnen de gemeten wall-clocktijd verlengen. De absolute bovengrens blijft daarom een meetpunt. De grootste schatting van gelijktijdige planningsmetadata was 10,44 MiB. Per run viel 0–14,85 ms procespauze samen met de gemeten hoofdthreadfase en 2,76–38,97 ms met de planworker. De grootste allocatie op een worker binnen één plan was 19,82 MiB. Die allocatie omvat tijdelijke werkobjecten.

## Langdurige stresstest

De lokale asynchrone route draaide 63 seconden met herhaalde richtingswissels en teleports. Over 38.309 vluchtframes was het maximum 9,80 ms en p99,9 4,84 ms. Alle vluchtframes hadden actieve cameradekking. Bij stilstand bereikte de streamer na 0,28 s de gewenste detailselectie. De worker startte 152 plannen. Het aantal staging-annuleringen en verworpen plannen was op deze route nul. De installatie overschreed 1 ms in 22 van 35.373 gemeten frames, met een maximum van 4,07 ms inclusief laden. Adoptielatency vanaf dispatch was 31,01 ms p95. De gecombineerde metadataschatting bleef onder 8,83 MiB en de arena piekte op 64 MiB.

## Resultaat volledige matrix

Alle 81 asynchrone runs bleven onder 16,67 ms voor het langzaamste vluchtframe. De hoogste waarde was 16,30 ms. Er waren 713 installaties boven 1 ms op 482.661 bemonsterde frames, circa 0,15%. Het maximale budgetverbruik bleef 7,65 ms, inclusief laden. De langste workerberekening duurde 134,78 ms. De hoogste adoptielatency vanaf dispatch was 429,80 ms inclusief opstarten. De verticale routes registreerden nul vluchtframes buiten actieve dekking en alle benchmarkruns bereikten hun exacte eindselectie. De regressietest dwingt verwerping van een oude workeruitkomst af. De benchmarkroutes zelf registreerden nul verworpen plannen.

## Vulkan en regressies

De asynchrone Verify-runs vergeleken 8.024.599 GPU-kandidaten en acht arenakopieën. De validatielaag was actief voor beide verticale publicatiemodi, Alpine local, de asynchrone zichttest en de grafische smokes. De zichttest registreerde opnieuw 58 axiale en 178 diagonale LOD 6-pixels op 2.056–2.096 voxels. De grafische verificatie gaf nul Vulkan-validatiefouten en -waarschuwingen. [Lokale validatielogs](../../../artifacts/benchmarks/d1-validation-20261201T170255)

De Release-build was schoon. De asynchrone publicatietest slaagde met gelijke bladkeys, geordende buurrelaties en lokale transactiegroepen op dezelfde snapshots. De test hield uploads tegen, verwierp een resultaat van vóór een nieuwe edit en controleerde de exacte cut nadat de camera tot stilstand kwam. Ook de bestaande publicatie-, volume-, verticale, sectie-, Alpine-, planner-, save-, streaming-, grafische en Vulkan-lifetime-smokes slaagden.
