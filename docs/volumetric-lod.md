# Fase 4 · Volumetrische LOD

## Selectie en opslag

De horizontale sleutel en de vier XZ-kinderen komen uit `LodTile`. Elk XZ-knooppunt heeft afzonderlijk adresseerbare Y-bricks. De sleutel is `(level, tileX, tileZ, brickY)`. Eén brick heeft 16³ samples op een kubisch raster met zijde `2^level`. De wereldcoördinaten zijn uitgelijnd, ook onder Y = 0. De vaste afstandsplanner gebruikt niveaus 0–3. Een brick die een echte wereldgrens op Y doorsnijdt, splitst door tot detail zodat de grens op hele voxels wordt toegepast.

De planner bekijkt alleen de 128³-hoofdvolumes rond de camera en het detailvenster. Hij verfijnt het bijbehorende driedimensionale deel en houdt stroken op tussenliggende resoluties. De bestaande sectieplanner levert de XYZ-grenzen van het detailvenster en de verticale hysteresis. Bij kamerabeweging blijven ongewijzigde grids en meshes beschikbaar voor hergebruik. De totale wereldhoogte bepaalt alleen waar de verticale grenzen liggen.

Bekend lege en homogene grids gebruiken geen dichte array. De generator levert alleen samples binnen de gevraagde brick en kan lege of homogene verticale banden direct classificeren. Voor LOD 1 en 2 wordt binnen die brick op hele voxels bemonsterd. LOD 3 bemonstert om de twee voxels. De grove bezettingsdrempel is een kwart van de samples om dunne, voldoende brede structuren een kans te geven. Bronoppervlakken stemmen per zijde over het materiaal. Per lijn krijgt een blootgesteld bronvlak voorrang, met de dichtstbijzijnde vaste voxel als terugval. Gelijke stemmen volgen het bestaande stabiele materiaal-ID. Een grove cel met edits wordt op hele voxels bemonsterd. Daardoor kan een edit de grove cel beïnvloeden, met de resolutie van het grove raster als ondergrens. Cellen kleiner dan dit raster kunnen in de grove voorstelling verdwijnen.

Detailgrids nemen waar mogelijk de bestaande, onveranderlijke sectiedata over. De raycast en editlogica gebruiken de onafhankelijke detailresidentie uit fase 3. V2 bewaart dezelfde exacte XYZ-sectie-edits. Grove grids en meshes zijn afgeleid en worden opnieuw opgebouwd bij herladen.

## Publicatie en naden

De actieve selectie is een partitie van de gedekte ruimte. Tijdens het bouwen van een nieuwe selectie blijven de vorige meshes actief. Vervangende grids, grensmeshes en lege resultaten mogen in verschillende volgorde afkomen. De tekenlijst wisselt pas wanneer alle vervangende resultaten klaar en de niet-lege meshes geüpload zijn. Dezelfde regel geldt bij verfijnen en terugschakelen. De vorige meshes worden daarna uit de vertexarena vrijgegeven via het bestaande framefencepad.

De greedy mesher bouwt de binnenvlakken. Op de zes buitenvlakken vergelijkt de grensmesher de bezetting van beide volumes op een gemeenschappelijk raster. Alleen de solide kant emitteert een vlak waar de overkant lucht is. Dit knipt een grof vlak waar slechts een deel van de fijnere buurcelrij bezet is. Twee solide kanten delen geen intern vlak. De vlakmaterialen worden uitsluitend op de producerende zijde gekozen. Beide kanten van een veranderende grens zitten in dezelfde publicatie. Aan de buitenkant van de actieve dekking en aan echte wereldgrenzen sluit een blootgesteld vlak tegen lucht. Dat maakt de rand van de eindige representatie zichtbaar als de camera ertegenaan kijkt.

Bij een edit in een ongewijzigde selectie bouwen alleen de getroffen leaves en hun vlakburen nieuwe meshes. Gewijzigde data invalideert de brick op alle niveaus. Een resultaat uit een afgebroken selectie of een oudere editrevisie wordt nooit actief. Meshes die uitsluitend beschikbaar zijn voor de volgende selectie hebben een eigen render-ID en komen pas na de wissel in de tekenlijst.

## Budgetten en grenzen

- De streamer houdt één actieve en één vervangende partitie bij, met maximaal 32.768 bricks per partitie. Buiten die twee worden grids vrijgegeven. Er zijn maximaal acht volumewerkjobs tegelijk in uitvoering, inclusief jobs voor een afgebroken selectie. Plannings- en publicatiestappen verwerken een beperkt aantal items per update.
- De renderer gebruikt de bestaande gedeelde vertexarena en GPU-frustumculling. De payload is begrensd op 64 MiB per selectie. Overschrijding bij detail houdt de oude selectie actief en vraagt grove dekking aan. De arena zelf groeit tot maximaal 256 MiB. Een groei kan de eerdere buffer tijdelijk naast de nieuwe reservering laten bestaan. De bestaande allocator heeft geen online compactie. Een grove selectie of arena die ook het harde maximum zou overschrijden geeft een foutmelding.
- De gevolgde volumes zijn lokaal rond de camera. Binnen zes secties van de rand krijgt uitbreiding met grove dekking voorrang boven verdere verfijning. De actieve partitie blijft staan tijdens die voorbereiding. Eerste aankomst en een verre teleport krijgen ook eerst een grove selectie. Bij een teleport blijft de vorige partitie actief op de oude locatie. De bestemming kan tot de eerste grove publicatie tijdelijk open zijn.
- Voxelrepresentatie verandert zichtbaar met resolutie. Dunne structuren, kleine gaten en fijn materiaal kunnen op afstand verdwijnen. Er is geen error-based verfijning. Hills, Flat en Alpine behouden hun bestaande LOD en kunnen met `--vertical-radius` nog het detailpad uit fase 3 gebruiken.

## Verificatie en reproductie

`--volume-smoke` controleert alle zes naden met bezetting op een gemengd raster. De test houdt uploads tegen om te verifiëren dat de vorige selectie actief blijft en telt elk bijbehorend 16³-gebied eenmaal bij verfijnen en coarsenen. Dezelfde test controleert geometrie rond een grot, oppervlaktematerialen per zijde, een zwevend platform in de echte generator, negatieve wereldgrenzen, snelle richtingsveranderingen, een teleport, verouderde resultaten en v2-edits aan weerszijden van een verticale resolutiegrens.

### Handmatige acceptatie van de naadcorrectie

Op 30 november 2026 heeft de gebruiker de gecorrigeerde volumetrische LOD uitgebreid handmatig getest. De eerder waargenomen driehoekige gaten waren verdwenen. Tijdens deze playtest zag de gebruiker geen nieuwe visuele problemen.

De greedy mesher past nu dezelfde rasterstap toe op alle hoeken van een grensvlak. De aparte regressietest controleert de uitgegeven driehoeken op alle zes zijden, met gelijke en gemengde LOD-niveaus, een getrapte rotswand en terrein uit `vertical`. De test vond vóór de correctie ontbrekende dekking op een LOD 2/1-naad en slaagde na de correctie. De oorspronkelijke fase 4-metingen hieronder blijven de historische benchmarkreferentie.

### Testopdrachten

~~~powershell
dotnet build -c Release
dotnet exec bin/Release/net10.0/Voxelith.dll --volume-smoke
dotnet exec bin/Release/net10.0/Voxelith.dll --volume-benchmark
dotnet exec bin/Release/net10.0/Voxelith.dll --volume-benchmark tall
dotnet exec bin/Release/net10.0/Voxelith.dll --volume-benchmark tall --detail-radius 7 --vertical-radius 5
dotnet exec bin/Release/net10.0/Voxelith.dll --volume-benchmark stress
dotnet exec bin/Release/net10.0/Voxelith.dll --volume-benchmark verify
~~~

De standaard- en hoge route gebruiken dezelfde camerabeweging en vier edits als de [fase 3-referentie](vertical-streaming.md). De stressroute bevat twee teleports buiten het lokale venster en een snelle richtingswisseling. De GPU-verificatie controleert indirecte commando’s en arenakopieën. De benchmark controleert na iedere presentatie dat alle geselecteerde, niet-lege IDs in de renderer aanwezig zijn.

## Metingen

Gemeten op 30 november 2026 in Release met de RTX 2070 SUPER, driver 621.01, 1920 × 1080, Immediate en GPU-frustumculling. De tabel gebruikt de route `vertical-xyz-v1` met seed 1337. De wereldgrenzen veranderen van [−1024, 3072) naar [−32768, 32768). De lokale werelddata blijft gelijk. De fase 3-waarden komen uit de oorspronkelijke detailruns zonder grove meshes.

| Route en venster | Resident detail | Detailvoxels | Volumeroosters in cache | Payload van roosters | Meshpayload | Arena |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| Fase 3 · 4.096 en 65.536 hoog · 7 × 7 × 7 | 343 | 0,594 MiB | — | — | 1,872 MiB | 4 MiB |
| Fase 4 · 4.096 hoog · 7 × 7 × 7 | 343 | 0,594 MiB | 1.539 | 8,70 MiB | 6,10 MiB | 8 MiB |
| Fase 4 · 65.536 hoog · 7 × 7 × 7 | 343 | 0,594 MiB | 1.539 | 8,70 MiB | 6,10 MiB | 8 MiB |
| Fase 4 · 65.536 hoog · 15 × 15 × 11 | 2.475 | 1,859 MiB | 4.587 | 9,22 MiB | 6,48 MiB | 8 MiB |

De getallen zijn pieken. De cache bevat detailroosters en grove roosters van de actieve én volgende selectie. De payload telt de logische inhoud van die roosters, inclusief gedeelde detaildata die ook in de sectiestatistiek staat. Beide kolommen bevatten dus een overlap. Meshpayload omvat actieve en reeds gestagede meshes, arena is gereserveerde capaciteit. Dit zijn afzonderlijke metingen van de engine en buffercapaciteit.

| Route en venster | Vlucht p50 / p95 / p99 / p99,9 (ms) | Gem. CPU / GPU (ms) | Laden / herstel (s) | Grids / meshpublicaties per vluchtseconde | Edit-to-present (ms) |
| --- | --- | --- | --- | --- | --- |
| Fase 3 · 7 × 7 × 7 | 0,89 / 1,02–1,05 / 1,15–1,17 / 1,36–1,50 | 0,052–0,054 / 0,031–0,032 | 0,59–0,63 / 0,11–0,12 | — | 5,12–12,59 |
| Fase 4 · 4.096 hoog · 7 × 7 × 7 | 0,94 / 1,54 / 2,03 / 2,79 | 0,071 / 0,068 | 1,15 / 0,67 | 1.007 / 295 | 10,47–11,23 |
| Fase 4 · 65.536 hoog · 7 × 7 × 7 | 0,94 / 1,55 / 2,04 / 2,68 | 0,072 / 0,067 | 1,21 / 0,66 | 1.028 / 291 | 10,76–12,31 |
| Fase 4 · 65.536 hoog · 15 × 15 × 11 | 1,01 / 1,68 / 2,21 / 8,16 | 0,082 / 0,072 | 3,04 / 3,13 | 2.231 / 67 | 12,16–17,60 |

De zestien keer hogere wereld had hetzelfde gemeten piekgeheugen bij gelijk venster. De drie normale fase 4-runs registreerden nul vluchtframes met de camera buiten de actieve partitie. Dat controleert dekking op de positie van de camera, terwijl de aparte naadtest de individuele grensvlakken controleert. Tijdens snelle beweging kan de selectie achterlopen in verfijning. Dit is vooral zichtbaar in de hersteltijd van het ruimere venster. Grids per seconde tellen nieuw opgebouwde roosters en overgenomen detaildata. Meshpublicaties tellen nieuw geüploade, niet-lege meshes. Edit-to-present stopt bij de eerste succesvolle presentaanroep met de gecontroleerde gewijzigde mesh. Elke run bevat vier edits.

De stressroute teleporteerde naar een diepe tunnel en later terug naar het platform. De camera bevond zich na de twee teleports respectievelijk 45 en 40 ms buiten de actieve dekking. Samen zijn dat 64 frames in deze validatierun. De acht volumewerkjobs bleven begrensd, ook bij het afbreken van tussenliggende selecties.

De Release-build en negen smoketests slaagden. Een geautomatiseerde normale start en afsluiting van `vertical` leverde een v2-save op. De aparte volumetrische GPU-run controleerde 833.089 kandidaatcommando’s en één arenakopie. Die run, de teleporttest, de bestaande LOD-verificatieroute en de grafische smoketests leverden met de Khronos-laag actief en impliciete lagen uit nul validatiefouten en -waarschuwingen op.

De ruwe meetgegevens staan onder `artifacts/benchmarks/`. De drie reguliere fase 4-runs staan in `volume-standard-3-3-20261130T210728539Z`, `volume-tall-3-3-20261130T210741596Z` en `volume-tall-7-5-20261130T210758951Z`. De stress- en verificatieruns staan in `volume-stress-3-3-20261130T210811345Z` en `volume-verify-3-3-20261130T210824390Z`. Elke map bevat een `summary.json` en `frames.csv`. De bijbehorende testlogs staan in `volume-checkpoint-20261130T220715/`, `volume-cpu-tests-20261130T220143/` en `volume-final-20261130T220440/`.

## Mijlpaal A · Volumetrische LOD 0–6

De opt-in `--volume-lod6` gebruikt een root van 1.024³ voxels, met per brick een 16³-raster. De 64³-voxels van LOD 6 behouden dezelfde schaal op X, Y en Z. Het pad is beschikbaar voor `vertical` en de volumebenchmark. `--lod-horizontal` accepteert 128–2.048 voxels en `--lod-vertical` 128–1.024 voxels boven en onder de camera. De planner dekt de gevraagde rechthoek af met hele roots en één sectie marge. De daadwerkelijke buitenrand kan verder liggen door die uitlijning. De far clip omvat ook de diagonale XZ-afstand en de verticale marge. Het fijnere detailvenster is onafhankelijk instelbaar.

De planner splitst grovere bricks totdat elk paar vlakburen maximaal één niveau verschilt. De recursieve zoekindex bezoekt de vier kwadranten van de gedeelde zijde en levert ook bij negatieve coördinaten de aanrakingen op. Het grensraster bevat daardoor maximaal 32 × 32 vakken per zijde. De bestaande mesh- en publicatieregels gelden voor elke nieuwe partitie. Bekende lege resultaten, uploads en revisiecontrole blijven onderdeel van die wissel.

Vanaf LOD 4 blijft het maximale aantal basismonsters 64³ per brick. Elke bewerkte voxel draagt zijn werkelijke bezettingsdelta één keer bij. Een edit op een steekproefpunt vervangt het materiaal voor de oppervlaktestemming. De bezettingscorrectie trekt in dat geval eerst de gewogen verandering op dat punt af. Grove bezetting en materiaalkeuze blijven benaderingen van de bronwereld. Een onbemonsterde, kleine materiaalwijziging kan op afstand wegvallen.

`--volume-jobs` begrenst het configureerbare werkbudget op 1–8 volumewerkjobs. De bestaande maxima van 32.768 bricks per partitie, 64 MiB meshpayload per selectie en 256 MiB voor de arena blijven de harde grenzen. Het reguliere LOD 0–3-pad en de eerdere routes blijven direct beschikbaar. Lokale onderverdeling van grove cellen aan wereldgrenzen en compatibiliteit met de ondiepe v1-werelden horen bij mijlpaal B. De publicatie per wijzigingsgroep hoort bij mijlpaal C.

~~~powershell
dotnet run -c Release -- --volume-benchmark tall --volume-lod6 --lod-horizontal 2048 --lod-vertical 1024 --detail-radius 7 --vertical-radius 5
dotnet run -c Release -- --volume-sight --volume-lod6
~~~

### Acceptatiematrix

De 24 combinaties gebruiken `vertical-xyz-v1` met seed 1337 op de RTX 2070 SUPER, 1920 × 1080, Immediate en GPU-frustumculling. De horizontale afstanden zijn 1.024 en 2.048. De verticale afstanden zijn 256, 512 en 1.024. Per combinatie zijn de werelden van 4.096 en 65.536 voxels hoog gemeten met detailvensters van 7 × 7 × 7 en 15 × 15 × 11.

| Detailvenster | XZ-afstand | Vlucht-p99 | Herstel na vlucht | Extra bricks door 2:1, piek per run | Upload tot eerste presentatie, p95 |
| --- | ---: | ---: | ---: | ---: | ---: |
| 7 × 7 × 7 | 1.024 | 1,79–2,52 ms | 0,94–1,13 s | 420–476 | 0,45–0,56 s |
| 7 × 7 × 7 | 2.048 | 1,64–1,79 ms | 0,78–1,07 s | 420–476 | 0,46–0,51 s |
| 15 × 15 × 11 | 1.024 | 1,90–2,52 ms | 3,32–4,15 s | 434–504 | 1,65–2,10 s |
| 15 × 15 × 11 | 2.048 | 1,81–2,30 ms | 3,78–4,26 s | 406–434 | 1,63–2,10 s |

Over de matrix piekten de actieve partities op 5.032 bricks. De cache piekte op 9.694 roosters en 40,73 MiB logische roosterpayload. De maxima waren 26,77 MiB meshpayload per actieve selectie, 41,83 MiB gelijktijdige meshpayload en 64 MiB arenacapaciteit. Het maximum aan getekende terreintriangles per vlucht varieerde van 63.738 tot 98.250. De vlucht verwerkte gemiddeld 664–1.096 roosters en 202–410 niet-lege meshpublicaties per seconde. Er waren nul budgetfallbacks en nul vluchtframes met de camera buiten de actieve partitie. Dat kwalificeert de geteste `vertical`-routes binnen de bestaande limieten.

De uploadwachttijd loopt van de CPU-kopie naar de vertexarena tot de eerste succesvolle presentatie met de mesh op de actieve tekenlijst. Deze steekproef omvat nieuwe meshes die actief werden. Lege resultaten, hergebruikte meshes en geannuleerde selecties vallen buiten die meting. De langere staart bij het brede venster is een referentie voor mijlpaal C.

Het overzicht staat in `artifacts/benchmarks/volume6-matrix-20261130T224744/matrix.csv`. Elke genoemde runmap bevat zijn eigen `summary.json` en `frames.csv`. De oorspronkelijke fase 3- en fase 4-metingen blijven in hun bestaande mappen.

### Zichtbewijs op twee kilometer

`--volume-sight` leest de Vulkan D32-dieptebuffer uit voor zowel het volledige terreinbeeld als een tweede render met uitsluitend LOD 6. Alleen pixels met dezelfde diepte in beide beelden tellen mee. De test reconstrueert de wereldpositie en meet de horizontale afstand tot de camera. In `vertical` met seed 1337 bevestigde dit 58 zichtbare LOD 6-pixels in de axiale kijkrichting en 178 in de diagonale richting binnen 2.056–2.096 voxels. De gelogde voorbeeldpixels liggen op respectievelijk 2.067,4 en 2.056,2 voxels. De bewijsrun staat in `artifacts/benchmarks/volume6-checkpoint-20261130T225422/sight.log`.

De Release-build en de volumetrische, verticale, sectie-, save-, Alpine-, planner- en grafische smoketests slaagden. Vulkan-validatie gaf nul fouten en waarschuwingen bij de zichttest, de GPU-verificatieroute, de teleporttest en de grafische smoketest. De verificatieroute gebruikte een werkbudget van vier volumewerkjobs, verifieerde 4.122.314 kandidaatcommando’s en drie arenakopieën. De regressies omvatten LOD 6/5-grensvlakken aan alle zes zijden, negatieve coördinaten, de 2:1-buurindex, sparse edits op de bezettingsdrempel en de bestaande tests voor atomaire publicatie.

## Mijlpaal B – Hills, Flat en Alpine

De planner behoudt nominale bricks aan een verticale wereldgrens. Binnen zo’n brick gebruikt de voxelgrid kubische cellen in lagen op een gemeenschappelijk dyadisch raster. Het raster wordt alleen rond de grenzen opgebouwd. Betrokken lagen worden gesplitst tot opeenvolgende celgroottes maximaal een factor twee verschillen. Fijnere bricks volgen dezelfde laaggrenzen met hun eigen stapgrootte als bovengrens. Daardoor blijft de verhouding tussen effectieve vlakburen maximaal 2:1, ook als een brick meerdere celgroottes bevat.

Bij `[0,48)` bevat een verre brick een laag kubussen van 32 voxels en een laag van 16 voxels. Bij `[0,64)` past één laag kubussen van 64 voxels. Geometrie eindigt exact aan de geldige Y-grens. De renderer gebruikt conservatief het nominale brickvolume voor culling. De grensmesher rastert op de fijnste betrokken stap. Elke vaste cel emitteert alleen het deel van haar vlak dat aan lucht grenst, ook aan interne laaggrenzen. Greedy meshing voegt coplanaire vakken met hetzelfde materiaal samen.

De bestaande generatoradapter levert dezelfde detailvoxels, inclusief Alpine-bomen en grotten. Bij grove steekproeven in legacywerelden haalt de adapter blootgestelde boven- en ondermaterialen tussen steekproefpunten uit het kolommasker. De bezetting blijft benaderd. Dit behoudt bijvoorbeeld de graslaag van Flat op afstand, ook als geen enkel vast steekproefpunt op de grasvoxel valt. Grove silhouetten verschillen door de bezettingsdrempel, de uitlijning en de celgrootte.

Hills, Flat en Alpine gebruiken dezelfde v1-save met of zonder de opt-in. `vertical` gebruikt v2. De volledige atomaire partitiewisseling en de budgetten van A gelden ook voor B. De [compatibiliteitsbenchmark](benchmarks/2026-11-30-legacy-volume/README.md) bevat de gematchte metingen, automatische visuele controles en de resterende afwijkingen.

## Mijlpaal C – Transactionele meshpublicatie

De volumetrische LOD 0–6 biedt `--volume-publication local` als opt-in. De standaard `full` houdt de volledige partitiewisseling als referentie. Beide modi gebruiken dezelfde generator, aggregatie, mesher, gewenste selectie en budgetgrenzen.

De lokale planner verbindt oude en nieuwe bricks die hetzelfde volume bedekken. Een verwijderde, toegevoegde of gewijzigde brick wordt ook gekoppeld aan de eigenaars van zijn zes relevante grensvlakken. Gedeelde grensmeshes voegen componenten samen. Een component bevat daardoor alle verdwijnende volumes, vervangers, behouden maar gewijzigde grensmeshes en voltooide lege resultaten die samen moeten wisselen. Onafhankelijke componenten kunnen in een andere volgorde klaar zijn. Het werk begint zo dicht mogelijk bij de camera.

Een transactie controleert de editrevisie, de actuele gridreferenties van de eigen bricks en hun meshburen en de uploadstatus per niet-lege mesh. Tot dat moment blijven de oude meshes actief. Na publicatie gebruikt de renderer de nieuwe tekenlijst. Afgevoerde arena-allocaties worden via het bestaande fencepad vrijgegeven. Een geannuleerde selectie behoudt reeds gepubliceerde componenten. Latere plannen vertrekken dan vanaf die gemengde, actuele partitie. De dekking van gedeelde roots blijft tijdens de wissel intact.

De eerste grove partitie en een grove dekking na een verre teleport wisselen als geheel. De planner kan een volledige wisseling gebruiken als tussenstappen de bestaande brick- of meshgrens zouden overschrijden. Aaneengesloten veranderingen met gedeelde grensmeshes kunnen één grote component vormen. De [gematchte publicatiemeting](benchmarks/2026-12-01-volume-publication/README.md) beschrijft de invloed hiervan.

De uitsplitsing van de synchrone LOD-planning en het voorstel voor asynchrone en incrementele verwerking staan in het [planningsontwerp](volume-planning-design.md).

Mijlpaal D1 levert de worker en begrensde installatie als opt-in. De [D1-benchmark](benchmarks/2026-12-01-async-volume-planner/README.md) vergelijkt `sync` en `async` met beide publicatiemodi.

Mijlpaal D2 voegt `incremental` toe. De worker hergebruikt de cameracut en houdt balanssplits via een oplopend werkfront bij. Gepakte buurkeys worden gedeeld tussen de afhankelijkhedengraaf en meshstaging. [D2-ontwerp en benchmark](benchmarks/2026-12-01-incremental-volume-planner/README.md)

### Alpine als fixture voor error-based LOD

Dezelfde LOD 6-tegel met seed 1337 en index `(-1, 0)` geeft 224 geraakte neerwaartse stralen op het kolompad en 3.280 op het volumepad. De 4.096 monsters liggen op offsets 8, 24, …, 1.016 langs X en Z. De oorspronkelijke voxelkolommen geven 4.096 hits. De historische gemiddelden van 22,56 en 33,44 gebruikten Y=0 voor een miss. De huidige fixture telt voor het volumepad 816 ontbrekende en nul extra treffers. Op de 3.280 gedeelde treffers zijn de gemiddelde, p95- en maximale hoogtefout 38,45, 57 en 61 voxels. Deze waarden worden door `--volume-smoke` gerapporteerd. De [kwaliteitsproef](error-based-lod.md) voegt materiaal-, silhouet- en structuurmetingen toe.
