# Puntlichtschaduwen op volumetrisch terrein

**Voorstel voor een eerste interactieve proef is één schaduwlamp met zes gecachte D32-beelden van 256 × 256.** Op Alpine bij 3440 × 1420 kostte één bewegende schaduwlamp in de hoofdmeting 1,036 ms totale GPU-tijd, tegenover 0,800 ms voor dezelfde acht lampen zonder schaduw. De atlas reserveerde 1,5 MiB. Bij stilstaande bron en terrein waren er nul dieptedraws. De globale lichtlijst met budget 32 blijft het gewone interactieve profiel. [Technisch ontwerp](../../puntlichtschaduwen.md)

![Drie opnamen van dezelfde vloer. Links het oorspronkelijke licht, midden het licht door een deur, rechts de schaduw van één voxel in de opening.](deurproef.png)

De lichtbron en scheidingsmuur staan achter de camera. Links bereikt de lamp de hele vloer. In het midden begrenst de geprojecteerde deuropening de lichtbundel. Rechts staat één extra voxel in die opening. De oranje gloeisteen behoudt zijn emissie.

## Geometrische correctheid

De technische binnenruimte bevat twee scheidingswanden, deuropeningen, een plafond en een overhang. In de volledige detailselectie was de vaste vloerprobe achter de gesloten muur donker in alle vier de opnamen. De deurprobe kreeg achtereenvolgens licht bij openen, schaduw na plaatsen, weer licht na verwijderen en schaduw na verplaatsen van de lamp. Undo herstelde het framebufferbeeld byte voor byte. In de open opname op 256² hielden casters buiten het camerafrustum bij 13.141 van 13.160 betrokken ontvangers het licht tegen. De aparte DDA-fixtures toetsen ook de tweede kamer, de onderzijde van de overhang, het plafond, hoekdoorgangen en het beginpunt op een voxelvlak.

De kwaliteitsroutes gebruiken opnamen van 640 × 360. Voor elke derde pixel in beide richtingen reconstrueren we uit D32 de positie en een asnormaal op een vlak. Alleen ontvangers met een meetbare directe rode bijdrage (minimaal acht sRGB-codewaarden) en een betrouwbare normaal doen mee. De middenwaarde tussen een gepaarde ambientopname en een opname met onbelemmerd licht bepaalt of de GPU de ontvanger beschaduwt. Twee aparte DDA-stralen gaan vanaf dezelfde ontvanger naar het licht, één door oorspronkelijke voxels en één door de gepubliceerde LOD-cellen. De offline referentie mag ontbrekende bronsecties uit de generator met de vastgelegde edits reconstrueren. De afzonderlijke residentiemeting geeft voor dezelfde ontbrekende sectie *onbekend* terug.

| Beeldzijde | Atlas per lamp | Mismatch met gepubliceerde geometrie, binnen | Mismatch op Alpine |
| --- | ---: | ---: | ---: |
| 128 | 0,375 MiB | 0,861% | 1,193% |
| 256 | 1,5 MiB | 0,337% | 0,688% |
| 512 | 6 MiB | 0,145% | 0,248% |

Dit zijn ontvangergewogen percentages over open, edit, undo en bronverplaatsing bij beide detailvensters. Alle 48 opnamen samen leveren 821.595 classificaties op, met herhaalde ontvangers. De tabel omvat zowel gemiste schaduw als onterechte verduistering. Op Alpine in de open opname op 256² in volledig detail waren 27 van 774 verwachte schaduwpunten te licht en 78 van 13.403 verwachte lichtpunten te donker. Rasterisatie van de dieptebeelden, silhouetranden en strijkhoeken blijven meetbaar. 512² verbeterde de totale overeenkomst in beide scènes en vraagt viermaal zoveel atlasruimte. [Volledige kwaliteitsmetingen](quality.csv)

In het kleine detailvenster liepen in de open kameropname op 256² 8.749 stralen door meerdere resoluties. Daarvan weken 16 GPU-classificaties af van de gepubliceerde bezetting. Op Alpine waren dat 72 van 5.287. Los daarvan verschilden de oorspronkelijke en gepubliceerde geometrie van elkaar voor 712 van de 21.746 kamerontvangers en 177 van de 14.324 Alpine-ontvangers. Een hogere kaartresolutie kan die laatste vormverschillen niet oplossen.

De blauwe bijdrage van een onafhankelijke bron bleef per pixel gelijk terwijl een rode bron werd beschaduwd. Bij ontoereikend bereik bleef het volledige beeld met de resterende bron, ambient en emissie intact. De AO-validatieroutes controleren dezelfde beelden met CPU- en GPU-culling. De vaste camera, constant gebleven voxelrevisies en nul extra terreinmeshtaken en uploads isoleren de gevolgen van lichtbeweging.

## DDA en bronresidentie

Bij volledige detailresidentie volstond een staplimiet van 64 in alle open referentiebeelden. De kamer vroeg 250.792 celbezoeken voor 21.063 ontvangers, Alpine 221.536 voor 14.177 ontvangers. Met 16 stappen bereikten respectievelijk 4.534 en 6.056 stralen hun eindbeslissing niet. Met het kleine detailvenster eindigden bij budget 64 respectievelijk 15.184 en 13.741 stralen op onbekende bronbezetting. De bestaande AO-maskers bieden een compacte lokale bron. In deze twee complete referenties was de bitpayload 16 en 31,5 KiB voor 125 onderzochte sectieposities, exclusief index en objectmetadata.

De C#-straallus over de open ontvangers bij budget 64 duurde 90,21 ms in de kamer en 55,43 ms op Alpine. De opbouw van de volledige maskerset kostte respectievelijk 1,58 en 2,46 ms. De CSV geeft per stand het aantal stappen en de onbesliste, vrije en geblokkeerde stralen. De kwaliteits-CSV bevat apart de kosten van maskeropbouw inclusief eventuele offline generatie. De proef voert de reconstructie en referentiestralen na de opname uit. GPU-DDA, hiërarchisch overslaan en een eigen GPU-bezettingscache blijven ontwerpopties. Een GPU-kostenverhouding tussen DDA en de atlas is met deze meting niet vastgesteld. Het grote aandeel onbekende brondata bij een kleine detailradius weegt voor de eerste integratie zwaarder dan een hypothetische shadersnelheid. [DDA per opname en stapbudget](dda.csv)

## Kosten van de diepteatlas

GeForce RTX 2070 SUPER, driver 621.01, Release, textures aan, GPU-frustumculling, incremental + full, zichtafstanden 2.048 × 512 voxels. De kamer en Alpine seed 1337 gebruiken elk een vaste camera. De referentie gebruikt de bestaande globale lichtshader met dezelfde acht geselecteerde lampen. In drie fasen staan alle lampen stil, beweegt één lamp, of bewegen alle acht. Elke fase telt 128 frames na opwarming. De hoofdvergelijking omvat 40 configuraties en 15.360 meetframes. De eerdere reeks van 36 configuraties staat apart in het archief en geeft een indicatie van de spreiding. AO en Vulkan-validatie zijn afzonderlijk uitgevoerd.

| Eén bewegende schaduwlamp op 256² | GPU zonder (ms) | GPU met (ms) | GPU dieptepass (ms) | CPU upload + opnemen/submit met (ms) | Frame-p99 zonder / met (ms) |
| --- | ---: | ---: | ---: | ---: | ---: |
| Binnen, 1920 × 1080 | 0,142 | 0,195 | 0,011 | 0,189 | 2,18 / 2,55 |
| Binnen, 3440 × 1420 | 0,318 | 0,540 | 0,011 | 0,133 | 4,42 / 4,72 |
| Alpine, 1920 × 1080 | 0,356 | 0,553 | 0,056 | 0,138 | 2,77 / 3,23 |
| Alpine, 3440 × 1420 | 0,800 | 1,036 | 0,056 | 0,176 | 4,43 / 5,14 |

Per frame met één bewegende schaduwlamp waren gemiddeld 75 dieptedraws en 2.556 extra vertices nodig in de kamer. Op Alpine waren dat 92 draws en 84.766 vertices. Het zijn herhaalde draws uit de bestaande vertexarena. De terreinmeshpayload bleef 16.128 respectievelijk 9.003.264 bytes. De aparte dieptetimestamp omvat de updates en atlasbarrières. De GPU-totalen omvatten ook cameraculling, materiaal- en lichtshader en het raadplegen van de atlas. De verschillen tussen afzonderlijke runs bevatten ook meetvariatie. [Volledige matrix met CPU-selectie, commandoregistratie, p50/p95/p99/max en editkosten](timing.csv)

| Stilstaande schaduwlampen, 256² op ultrawide | 0 | 1 | 2 | 4 | 8 |
| --- | ---: | ---: | ---: | ---: | ---: |
| GPU kamer (ms) | 0,318 | 0,439 | 0,593 | 0,788 | 1,093 |
| GPU Alpine (ms) | 0,825 | 0,921 | 1,009 | 1,211 | 1,651 |
| Atlas (MiB) | 0 | 1,5 | 3 | 6 | 12 |

De dieptepass voor één bewegende Alpine-bron op ultrawide kostte bij 128², 256² en 512² gemiddeld 0,055, 0,056 en 0,064 ms. De corresponderende GPU-frametijden waren 1,006, 1,036 en 1,262 ms. Alle stilstaande rijen leverden cachehits. Na een voxelplaatsing of undo valideerde de proef de lokale mesh-ID's van de nieuw gepubliceerde geometrie. Op ultrawide Alpine kostte stabilisatie na de edit met één bron gemiddeld 28,46 ms inclusief terreinwerk en framegrenzen. De dieptepass zelf kostte gemiddeld 0,055 ms. Met acht bronnen waren dat 44,08 ms en 0,316 ms over alle betrokken rijen. Dit zijn twee edits per configuratie. De herstelmeting eindigt bij een stabiele publicatie en een actueel atlasbeeld.

Bij acht continu bewegende schaduwlampen maakt het vaste budget van twee rijupdates de overige zes lampen tijdelijk donker. Met vier bronnen wachten er twee. De planning rouleert, en na stilzetten zijn bij acht lampen vier updateframes voldoende. De lagere GPU-kosten die soms optreden bij acht bewegende bronnen gaan hier samen met zichtbaar verloren direct licht. Voor een vervolgmijlpaal rechtvaardigt dit een zelfstandig budget van één actieve schaduwlamp. Meerdere voortdurend bewegende schaduwlampen zouden eerst een acceptabel overgangsgedrag nodig hebben.

## Reproductie

Voer vanaf de repositoryroot de onderstaande opdrachten uit. Elke meetconfiguratie start een eigen verborgen Vulkan-venster. De timingroutes gebruiken geen beeldteruglezing. De kwaliteitsroutes schrijven verliesloze PPM-beelden en JSON met alle tellers. Ze lezen D32 terug voor de analyse van de ontvangers.

~~~powershell
dotnet build -c Release
dotnet exec bin/Release/net10.0/Voxelith.dll --point-shadow-smoke
dotnet exec bin/Release/net10.0/Voxelith.dll --point-shadow-study room probe 1 256 quality artifacts/benchmarks/shadow-door
python -B Benchmarks/run_point_shadows.py artifacts/benchmarks/shadows/final timing
python -B Benchmarks/run_point_shadows.py artifacts/benchmarks/shadows/quality quality
~~~

De validatiefase vereist de Khronos-laag en schakelt synchronisatievalidatie in. Ze vergelijkt de opgeslagen GPU- en CPU-cullingbeelden op bytegelijkheid, controleert afzonderlijke atlasrijen na herordening van de lichtlijst en oefent gedeeltelijke updates met acht bronnen.

~~~powershell
$env:VK_LAYER_PATH = (Resolve-Path obj/vulkan-validation).Path
$env:VOXELITH_VULKAN_VALIDATION = '1'
$env:VK_LAYER_VALIDATE_SYNC = '1'
$env:VK_LOADER_LAYERS_DISABLE = '~implicit~'
$env:VK_LOADER_DEBUG = 'layer'
python -B Benchmarks/run_point_shadows.py artifacts/benchmarks/shadows/validation verify
~~~

De zeven Vulkan-validatieruns van de schaduwproef bevestigden dat de Khronos-laag op zowel instance als device actief was. De controles vonden geen validatiefouten, waarschuwingen of synchronisatiemeldingen. De regressies omvatten de bestaande verlichting, tegels en clusters, textures, AO, LOD-grensmeshing, planning en publicatie, sectieopslag, materialen, saves, twee-kilometerzichtbaarheid en Vulkan-resourcelevensduur. Release, AoPilot en QualityPilot bouwden zonder waarschuwingen. De normale interactieve renderer gebruikt de globale lijst met het oorspronkelijke schaduwvrije renderpad. [Meetbestanden en validatiebewijs](metingen.zip)
