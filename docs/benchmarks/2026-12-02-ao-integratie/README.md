# Voxel-AO in de interactieve volumetrische renderer

AO is beschikbaar als opt-in. De grootste zichtbare winst zit aan de voet van rotswanden, in binnenhoeken en onder uitstekende voxels. De grootste gemeten kosten zitten in de extra vlakverdeling van Alpine. De handmatige acceptatie staat open. De [eerste proef op een vaste kaart](../2026-12-02-voxel-ao/README.md) blijft beschikbaar in checkpoint `255a062`.

![Alpine vanaf dezelfde positie, links zonder verduistering en rechts met AO op sterkte 0,60](alpine-ao.png)

De twee GPU-opnamen tonen dezelfde gepubliceerde geometrie en textures. Alleen de sterkte verschilt. Met F8 is deze vergelijking in de demo te herhalen.

## Geometrie, brondata en publicatie

- Op LOD 0 vult de bestaande sectionworker per blootgesteld vlak het greedy masker met richting, materiaal, celgrootte en vier geordende hoekwaarden. Op LOD 1 rastert hij de geselecteerde cellen op maximaal 32³ lokale eenheden. De daadwerkelijke celgrootte en de zes vlakmaterialen komen van het geselecteerde grid, ook bij afgesneden cellen langs de wereldgrens. Vlakzichtbaarheid volgt de bezetting van de geselecteerde vlakbuur. De vier AO-monsters per hoek komen uit de oorspronkelijke voxelbezetting op wereldcoördinaten.
- Een tegenoverliggend bezet paar in de vier broncellen geeft toegankelijkheid 0. Anders is die 3 min het aantal bezette cellen. Op een blootgesteld detailvlak volgt hieruit de klassieke regel voor twee zijvoxels en de hoekvoxel. Alleen gelijke geordende signaturen worden samengevoegd. Voor hoekvolgorde ABCD kiest de mesher diagonaal BD bij A+C > B+D. Hij bouwt de driehoeken één keer vanuit het vlakmasker. Het workerpool bewaart de bronhalo, het vlakmasker, het L1-materiaalveld en de uitvoercapaciteit voor volgende jobs.
- `VoxelGpuVertex` is een afzonderlijk uploadtype met lokale integerpositie, twee lage toegankelijkheidsbits in X en de ongewijzigde 32-bit oppervlaktewaarde. De stride is 16 bytes met 24 bits voor het GPU-materiaalslot. Gewone CPU-vertices houden hun positie. In de integerpipeline worden gewone terreinmeshes bij het schrijven naar GPU-geheugen met niveau 3 gecodeerd. Het kruisvizier bewaart de fractionele positie voor zowel vulling als omtrek. Culling en bounds gebruiken de brickpositie. De arena kopieert dezelfde vertexbytes bij verhuizing.
- L0- en L1-jobs delen 27 respectievelijk 64 onveranderlijke bronverwijzingen. Buiten de wereld is de bron bekend leeg. Voor ontbrekende residente data genereert een worker de oorspronkelijke sectie met de edits uit de snapshot. Volledig lege en uniforme vaste bronsecties gebruiken gedeelde maskers. Een gemengd sectiemasker gebruikt 512 bytes bitpayload. Eén afzonderlijke oplopende bezettingsrevisie beveiligt de transactie. Een wijziging tussen lucht en vast vervangt het cache-item en maakt ook actieve rand- en hoekburen vuil. Bij twee vaste materialen blijft dat cache-item geldig.
- Bij beweging met AO wisselt de volledige selectie atomair, ook als `--volume-publication local` is gevraagd. Lokale groepen volgen normaal alleen vlakafhankelijkheden. Een edit bij ongewijzigde selectie kan de eigenaar en alle betrokken buren in één transactie vervangen. Een worker mag met zijn oude snapshot eindigen. De publicatie controleert of revisie, grids, upload en transactie nog actueel zijn. De oude dekking blijft zichtbaar tot de wissel.

## Bereik en budget

`--ao on --ao-radius 48 --ao-strength 0.6` activeert de volumetrische route. Radius 16–96 is in wereldvoxels, sterkte 0–1. Het kleinste detailvenster begrenst de actieve radius tot de gegarandeerde L0/L1-dekking. In de buitenste 16 wereldvoxels neemt het effect geleidelijk af met afstand tot het oog. Een tweede verzwakking werkt bij 0,15–0,65 wereldvoxel per schermpixel. Bricks worden rond de sectiefocus voorbereid. Toetreden heeft één sectie marge, behouden twee. Grovere niveaus en de eerste grove teleportdekking gebruiken de gewone geometrie.

Het bronbudget `--ao-masks` telt maximaal 4.096 secties. Vooraf wordt de omhullende sectiedoos met de verticale wereldgrenzen doorsneden. Past die doos niet, dan kan de hele selectie direct zonder AO verder. Dit is conservatief. Een dunbevolkte doos kan in werkelijkheid minder maskers nodig hebben. Annulering laat maximaal acht lopende jobs met elk maximaal 64 bronverwijzingen uit een oude snapshot uitdraaien. De gemeten bitpayload hieronder sluit dictionaryplaatsen, objectheaders, lui opgebouwde snapshots en die oude verwijzingen uit. De workerpool staat afzonderlijk in de meetgegevens.

Een onbeschikbare bronhalo of meer dan 65.532 AO-vertices voor één brick laat de streamer dezelfde selectie zonder AO opnieuw aanbieden. Ook bij overschrijding van de bestaande 64 MiB selectielimiet door AO probeert de streamer eerst diezelfde topologie zonder AO. Een mislukte aanvraag blijft geregistreerd tot een andere aanvraag of edit. De limieten van acht workers en 256 MiB voor de arena blijven van kracht. Start zonder AO-opties om ook het bron- en maskerwerk uit te schakelen. F8 en `--ao-strength 0` schakelen alleen de verduistering om.

## Gepaarde streamingvluchten

RTX 2070 SUPER, driver 621.01, seed 1337, sRGB-textures met 4× anisotropie, GPU-frustumculling, incrementele planner en volledige publicatie. Er zijn 24 afzonderlijke processen, twee herhalingen per combinatie met omgekeerde volgorde van de drie modi. De 1080p-route heeft horizontale/verticale detailradius 1/2 en AO-radius 32. Bij 3440 × 1420 zijn dat 3/3 en 48. De hardwareframebuffer is bij iedere draw gecontroleerd. De beperkte integratieroute gebruikt 256 voxels horizontale en 128 verticale LOD-afstand. De bestaande twee-kilometerproef blijft een afzonderlijke regressie.

De streamer vliegt heen, keert tijdens lopend werk om, vliegt verder, teleporteert en keert terug. Vertical bezoekt ook Y=−117. Vier bewerkingen bij het eerste standpunt wisselen verwijderen of plaatsen en undo af. Edit-to-present eindigt zodra de eerste draw met de vervangende eigenaarsmesh is aangeboden voor presentatie. Een afzonderlijke kleurteruglezing bevestigt het gewijzigde beeld en het exacte herstel. Fysieke scan-out valt buiten de timer. De geometriecijfers tellen de hele gepubliceerde startselectie, inclusief meshes buiten het frustum.

| Wereld en framebuffer | Modus | Driehoeken bij start | Vertexpayload MiB | Worker ms/job | Tijdelijk KiB/job | Publicaties/s | GPU ms | Vlucht p99 / max ms |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| Alpine 1920 × 1080 | off | 52.736 | 2,41 | 3,06 | 65,3 | 352 | 0,126 | 1,81 / 3,25 |
| Alpine 1920 × 1080 | integrated | 87.390 | 4,00 | 3,86 | 48,8 | 327 | 0,150 | 1,95 / 3,69 |
| Alpine 1920 × 1080 | pilot | 88.216 | 4,04 | 5,41 | 168,1 | 303 | 0,157 | 2,31 / 8,16 |
| Alpine 3440 × 1420 | off | 156.960 | 7,19 | 2,63 | 59,0 | 437 | 0,254 | 2,79 / 5,04 |
| Alpine 3440 × 1420 | integrated | 202.662 | 9,28 | 2,29 | 39,1 | 421 | 0,301 | 3,11 / 4,26 |
| Alpine 3440 × 1420 | pilot | 204.320 | 9,35 | 2,80 | 126,6 | 436 | 0,305 | 3,05 / 3,81 |
| Vertical 1920 × 1080 | off | 57.650 | 2,64 | 1,83 | 35,0 | 404 | 0,155 | 1,97 / 3,02 |
| Vertical 1920 × 1080 | integrated | 61.382 | 2,81 | 2,08 | 36,1 | 391 | 0,168 | 2,11 / 3,90 |
| Vertical 1920 × 1080 | pilot | 61.416 | 2,81 | 2,11 | 43,9 | 403 | 0,169 | 2,24 / 4,40 |
| Vertical 3440 × 1420 | off | 148.290 | 6,79 | 0,88 | 28,7 | 384 | 0,330 | 3,13 / 6,22 |
| Vertical 3440 × 1420 | integrated | 151.568 | 6,94 | 1,09 | 27,9 | 366 | 0,373 | 3,15 / 7,60 |
| Vertical 3440 × 1420 | pilot | 151.612 | 6,94 | 1,01 | 34,8 | 370 | 0,373 | 3,30 / 8,23 |

Tijden en percentages gebruiken de mediaan van twee runstatistieken, behalve de maxima. Tijdelijk geheugen is de allocatie op de meshworker min de uiteindelijke vertexpayload, inclusief opbouw of groei van herbruikbare buffers. Workerduur is inclusief het bouwen of afwachten van gedeelde bronmaskers. De pilot gebruikt zijn oorspronkelijke tweede passage op de basismesh met dezelfde bron, radius, shader en streamer. De referentieadapter kopieert zijn oorspronkelijke vertex-uitvoer naar de getypeerde uploadarray. Dit telt mee bij de allocaties van de pilot. Publicaties/s telt nieuw afgehandelde meshes tijdens gemeten routeframes.

| Geïntegreerde AO | Piek bronitems / bitpayload KiB | Maskerbouw per route¹ | Piek workerpool MiB | Eerste / volgende edit ms | Teleport / terugkeer ms | Vlucht p50 / p95 ms |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| Alpine 1920 | 520 / 170,0 | 1406 / 213,5 ms | 3,41 | 24,13 / 7,91 | 131,84 / 102,80 | 1,07 / 1,46 |
| Alpine 3440 | 642 / 208,5 | 1859 / 172,5 ms | 3,28 | 30,48 / 10,57 | 233,00 / 355,97 | 2,18 / 2,67 |
| Vertical 1920 | 1000 / 79,0 | 1881 / 102,5 ms | 2,25 | 27,02 / 6,45 | 273,22 / 143,09 | 1,07 / 1,53 |
| Vertical 3440 | 1728 / 104,0 | 2639 / 109,3 ms | 2,07 | 28,19 / 11,23 | 739,25 / 636,82 | 2,21 / 2,67 |

¹ Aantal unieke materialisaties tijdens de route en totale opbouwtijd op de betrokken workers. Tijdelijk onbekende residente secties kunnen een generatoraanroep kosten. De cache verwijdert verafgelegen maskers. De telling omvat daarom ook heropbouw bij terugkeer.

De actieve vertexpayload bij de vijf tot rust gekomen stops bereikte maximaal 9.727.776 bytes met geïntegreerde AO. De arena reserveerde maximaal 16 MiB in de matrix. Geen gewone route vereiste AO- of geometriebudgetterugval. De grootste geïntegreerde vluchtframetijd was 7,60 ms. Inclusief koude start was het maximum 280,89 ms. Teruglezingen voor de diagnostische beelden zijn uit de frametimeverdeling gehouden. De beperkte reeks laat kleine timingverschillen tussen herhalingen toe. [Alle configuraties met p50/p95/p99, editlatency, bronkosten en residentie](matrix.csv) · [Meetresultaten per proces en validatielogs](metingen.zip)

### Afzonderlijke controles

Bij 1920 × 1080 en detailradius 1/2 gaf een gevraagde AO-radius van 48 op beide werelden een actieve radius van 46. De piek was 596 bronitems op Alpine en 1.440 op Vertical. Met detailradius 3/3 en AO-radius 32 waren het 407 en 729 items. Op Alpine gaf een budget van nul 52.736 startdriehoeken, nul bronmaskers, nul AO-jobs en elf selecties die de AO-voorcontrole oversloegen via de AO-vrije terugval. De geometrieplanner had nul budgetfallbacks. Sterkte nul hield 87.390 driehoeken en 352 AO-jobs over de route, met identieke bemonsterde kleurkanalen bij schakelen. De schaakbordregressie forceert de vertexlimiet. Een tweede generator kan de oorspronkelijke data van een diagonale halo niet leveren terwijl het grove oppervlak wel beschikbaar is. In beide tests wordt de verwachte volledige bladselectie met geldige naden gepubliceerd.

### Helderheid bij streaming

De meting houdt de beeldcamera vast en bemonstert één pixel per 8 × 8 pixels. Per selectie delen we de lineaire Rec.709-luminantie met AO door de luminantie van dezelfde geometrie zonder verduistering. De vergelijking gebruikt terrein met een D32-diepteverschil van maximaal 0,0000005. Silhouetwijzigingen worden apart geteld. Dit is een steekproef van zichtbare pixels.

- Tegen de pilot was de p99 van de absolute afwijking overal nul, met een maximum van 1,71 procentpunt op Vertical bij 3440 × 1420. Beide renderden dezelfde bemonsterde silhouetten. De geometrie-audit controleert de hoekinterpolatie bovendien onafhankelijk van de GPU.
- Bij een verschuiving van de gestreamde selectie over 33 voxels met het AO-oog op de startpositie bedroeg de grootste p99 1,17 procentpunt. Bij 81 voxels horizontale verplaatsing plus een hoogte- en Z-verandering lag een groot deel van het oude standpunt buiten de nieuwe AO-dekking. Op Alpine 1080p was de p99 daar 47,27 procentpunt, met 2.041 van 9.562 gedeelde zichtmonsters boven tien procentpunt. Deze vergelijking combineert gewijzigde LOD en beschikbare AO-dekking. Het is geen frame-op-frame maat voor een vliegende camera.
- Een afzonderlijke GPU-reeks hield *zowel* geometrie als beeldcamera vast en schoof alleen het AO-oog in stappen van één wereldvoxel door de volledige overgang. In 56 stappen Alpine 1080p was de grootste p99 per stap 3,83 en het maximum 6,12 procentpunt. In 72 stappen Vertical 3440 × 1420 zonder textures waren die 2,44 en 4,67. Geen stap had een monster boven tien procentpunt. Het opnieuw beschikbaar komen van een volledige selectie na een teleport kan nog zichtbaar zijn. Dat verdient aandacht bij de handmatige vlucht. [Vergelijkingen per selectie](pixels.json) · [Alle individuele afstandsstappen](range.json)

### Regressies en reproductie

De nieuwe CPU-regressie vergelijkt alle zes 2:1-grenzen met de gewone volumemesher en oorspronkelijke voxeldata, inclusief materiaal, werkelijk celexponent, winding, exacte vlakdekking, diagonaal en vijf interpolatiemonsters per eenheidsvlak. Een afgesneden wereldband en horizontale oorsprongen op ±33.600.000 voxels maken lokale en absolute adressering onderscheidbaar. Dit is een CPU-precisiecontrole. De GPU-vluchten gebruiken de opgegeven routes. Zowel de synchrone als de asynchrone planner doorstaat een body-diagonale edit, een vertraagde upload met tussentijdse undo en een daaropvolgende vaste materiaalwissel.

De vier bemonsterde Alpine-kleur- en dieptebeelden kwamen byte voor byte overeen voor directe draws, indirect met CPU-culling en indirect met GPU-culling. De verificatiemodus vergeleek GPU-kandidaten met de CPU en controleerde twee arenakopieën. Beide kruisvizierdieptes bleven juist. De echte interactieve Release-demo startte met AO op Alpine en sloot via het normale vensterpad. Vulkan draaide met de Khronos-laag en synchronisatievalidatie. De regressies omvatten de oorspronkelijke AoPilot-scène, 201.348 textuurpixelchecks, resourcelevensduur bij sluiten, en de twee-kilometerdiepteproef met 58 axiale en 178 diagonale treffers. Alle 25 gepubliceerde Alpine-hoogtestops hadden dezelfde dieptehash en meshbytes met textures aan en uit, met nul budgetfallbacks. Het archief bewaart de testuitvoer en de regels die bevestigen dat de laag op instance en device geladen was. De volledige lokale Vulkan-logs bevatten geen validatiefouten, validatiewaarschuwingen of synchronisatiegevaren. De gewone render- en streamsmoketest draaiden eveneens onder validatie. De CPU-regressies voor secties, volumes, publicatie, planners, brede materialen, paletten en saves slaagden ook.

Voer dit uit vanuit de projectmap. De scripts gebruiken Python 3.10+ zonder externe pakketten. De 24 metingen gebruiken de reguliere Release- en AoPilot-build. De aparte validatie kan via de [Khronos-instellingen uit de shutdown-diagnose](../../vulkan-shutdown-diagnostics.md) worden herhaald.

~~~powershell
dotnet build -c Release
dotnet build -c AoPilot
dotnet exec bin/Release/net10.0/Voxelith.dll --voxel-ao-smoke
python Benchmarks/run_ao_integration.py artifacts/benchmarks/ao-integration/paired
python Benchmarks/run_ao_integration.py artifacts/benchmarks/ao-integration/controls --controls
dotnet exec bin/Release/net10.0/Voxelith.dll --ao-route alpine 1920 1080 artifacts/benchmarks/ao-integration/validation/verify verify --volume-lod6 --lod-horizontal 256 --lod-vertical 128 --detail-radius 1 --vertical-radius 2 --ao on --ao-radius 32
dotnet exec bin/Release/net10.0/Voxelith.dll --ao-route vertical 3440 1420 artifacts/benchmarks/ao-integration/validation/sync verify --volume-lod6 --lod-horizontal 256 --lod-vertical 128 --detail-radius 3 --vertical-radius 3 --ao on --ao-radius 48 --volume-planner sync --textures off
python Benchmarks/compare_ao_routes.py artifacts/benchmarks/ao-integration/paired artifacts/benchmarks/ao-integration/pixels.json --validation artifacts/benchmarks/ao-integration/validation
~~~
