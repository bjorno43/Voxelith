# Eén interactieve schaduwlamp in de volumetrische wereld

Met `--point-shadows` kan één van de geselecteerde puntlichten harde schaduwen werpen. Het standaardprofiel voor schaduwen gebruikt zes D32-vlakken van 256 × 256, samen 1,5 MiB. Bij ongewijzigde lamp en terrein waren alle 2.304 gemeten frames cachehits en waren er nul dieptedraws. Een bewegende lamp gebruikte dezelfde terreinvertices en veroorzaakte nul extra terreinmeshtaken of uploads. [Ontwerp en cachevoorwaarden](../../puntlichtschaduwen.md)

## Bouwtest

![Links de gemarkeerde voxel in de scheidingsmuur, midden de vloer achter de gesloten muur, rechts dezelfde vloer met een lichtvlek door de opening.](bouwtest.png)

~~~powershell
dotnet run -c Release -- --world saves/schaduwbouw.json --generator shadow-room --point-shadows --ao on
~~~

De camera kijkt bij de eerste start naar het rode blok. Klik om de muis te vangen. Pak met de middelste muisknop het materiaal, verwijder met links het blok en kijk naar de vloer aan je eigen kant. Rechtsklik op een binnenrand van de opening om het blok terug te plaatsen. Gebruik **H** voor een directe vergelijking met dezelfde verlichting zonder schaduwen. Met **T** en dan **J** kies je een nieuwe lamp. **G** verplaatst de laatst geplaatste lamp vijf voxels voor je. **K** wijst de cameralamp aan. **L** schakelt de volledige lichtpipeline om. De besturing geldt ook in een eigen volumetrische save. De kamer bewaart bouwwijzigingen tussen sessies. Een nieuwe bestandsnaam geeft de oorspronkelijke gesloten bouwtest terug.

De geautomatiseerde proef doorliep dezelfde richtstraal, plaats- en verwijderfuncties, bediening en renderer met textures en AO. Het openen maakte 3.840 pixels in de vloeropname minstens acht rode codewaarden lichter. Sluiten herstelde het volledige gesloten beeld byte voor byte. Een lamp buiten de buitenmuur leverde 14.348 pixels op waar het schaduwvrije beeld lichter was. De proef forceerde ook een GPU-kopie van de vertexarena terwijl de kaart actief was. Zowel de cachehit na verhuizing als het opnieuw tekenen na verplaatsen en terugzetten van de bron gaven het oorspronkelijke gesloten beeld. Op 4 december 2026 bevestigde Bjorn dat zijn handmatige playtest van de interactieve puntlichtschaduwen in checkpoint `98f4549` is geslaagd. De pixelaantallen hierboven komen uit de afzonderlijke geautomatiseerde bouwtest.

## Alpine en Vertical

GeForce RTX 2070 SUPER, driver 621.01, Release, seed 1337, textures aan, GPU-frustumculling, incremental + full, 2.048 × 512 voxels LOD-afstand en detailradius 3 horizontaal en verticaal (7 × 7 × 7 secties). De twee beeldformaten zijn 1920 × 1080 en 3440 × 1420. De geometrie en camera’s zijn identiek voor acht of 32 geselecteerde lampen. In beide gevallen is één lamp aangewezen. De referentie gebruikt de bestaande globale lichtshader. In totaal zijn 13.824 frames gemeten in 32 runs. De twee herhalingen liepen in omgekeerde volgorde, zonder validatielaag of beeldteruglezing. Per run volgden na opwarming drie fasen van 144 frames. Eerst staat alles stil, daarna beweegt alleen de bron en ten slotte vliegt alleen de camera met richtingswissels. Teleports en edits zijn apart gemeten.

Elke cel bevat het gemiddelde van de twee runs in milliseconden, eerst schaduwvrij en daarna 256². De CPU-kolom omvat het terrein- en camerawerk voorafgaand aan de draw, uploads en opnemen/indienen. De frame-p99 is het gemiddelde van de p99 per run en omvat ook wachten en presenteren. De afzonderlijke p50, p95, maxima, CPU-selectie, CPU-opnamekosten en dieptepass staan in de [volledige meetmatrix](timing.csv).

| Wereld | Beeldhoogte | Lichtbudget | GPU stil | GPU lamp beweegt | GPU camera vliegt | CPU lamp beweegt | Frame-p99 lamp beweegt |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| Alpine | 1080 | 8 | 0,530 / 0,601 | 0,539 / 0,661 | 0,475 / 0,538 | 0,069 / 0,146 | 2,01 / 2,18 |
| Alpine | 1080 | 32 | 1,202 / 1,329 | 1,208 / 1,377 | 1,042 / 1,144 | 0,077 / 0,146 | 2,78 / 2,96 |
| Alpine | 1420 | 8 | 1,086 / 1,207 | 1,084 / 1,275 | 0,994 / 1,122 | 0,087 / 0,168 | 3,61 / 3,80 |
| Alpine | 1420 | 32 | 2,656 / 2,924 | 2,680 / 2,980 | 2,360 / 2,639 | 0,100 / 0,143 | 5,19 / 5,56 |
| Vertical | 1080 | 8 | 0,543 / 0,583 | 0,538 / 0,596 | 0,477 / 0,510 | 0,229 / 0,250 | 2,14 / 2,22 |
| Vertical | 1080 | 32 | 1,322 / 1,426 | 1,316 / 1,450 | 1,162 / 1,248 | 0,083 / 0,115 | 2,85 / 3,13 |
| Vertical | 1420 | 8 | 1,134 / 1,204 | 1,143 / 1,233 | 1,030 / 1,075 | 0,084 / 0,123 | 3,59 / 3,71 |
| Vertical | 1420 | 32 | 3,026 / 3,188 | 2,968 / 3,152 | 2,630 / 2,764 | 0,098 / 0,131 | 5,52 / 5,60 |

Op Alpine waren er gemiddeld 103,1 dieptedraws en 99.678 opnieuw getekende vertices per frame met bewegende lamp. De dieptepass kostte gemiddeld 0,061 ms GPU. Op Vertical waren dat 26,0 draws, 10.598 vertices en 0,011 ms. Tijdens de cameravlucht met stilstaande bron vereisten lokale terreinpublicaties op Alpine 14 en op Vertical 0 kaartupdates op telkens 1.152 frames. De actieve terreinmeshpayload was in alle profielen 9.003.264 bytes op Alpine en 9.883.104 bytes op Vertical. Beide gebruikten een arena van 16 MiB.

Bij elk van de 32 voxelbewerkingen met schaduwen (plaatsen en weer verwijderen) werd precies één atlasrij vernieuwd. Vanaf de edit tot een stabiele terreinpublicatie met actuele kaart duurde het op Alpine gemiddeld 20,36 ms schaduwvrij en 21,04 ms met schaduwen. Op Vertical was dat 20,57 en 20,93 ms. Deze tijden omvatten remeshing, upload, publiceren en het bevestigen van de actuele kaart. Bij de lange teleports (4.608 voxels op X en −4.096 op Z, daarna terug) hadden de schaduwprofielen per teleport 14–27 frames met onvolledige dekking op Alpine en 33–62 op Vertical.

De hoogste p95/p99/max van de afzonderlijke schaduwfasen waren 5,66 / 6,79 / 6,95 ms op Alpine en 5,50 / 6,06 / 6,48 ms op Vertical. De CSV bevat ook de overeenkomende schaduwvrije runs en de spreiding tussen de twee herhalingen.

Het atlasgeheugen op deze GPU bedroeg 393.216, 1.572.864 en 6.291.456 bytes bij respectievelijk 128², 256² en 512² per vlak. Een schaduwvrij gestarte sessie reserveerde nul atlasbytes. Het eerste inschakelen bouwt de atlas en de Vulkan-pipelines synchroon. In de bouwtest onder validatie duurde het eerste inschakelen tot en met de teruggelezen opname 214,2 ms. Dit is een koude meting inclusief readback. Na uitschakelen blijft de atlas beschikbaar en gebruikt het terrein weer de oorspronkelijke lichtshader.

## Streaming, LOD en zichtbare afwijkingen

Een gewone bron met een bereik van 40 voxels bleef exact hetzelfde beeld geven als de schaduwvrije referentie. De ondersteunde schaduwzone per bron loopt van meer dan 1/32 tot en met 32 voxels. De vergelijking met een tweede, overlappende blauwe lamp bevestigde dat alleen de directe bijdrage van de aangewezen lamp verandert. Kleurwijzigingen behielden de kaart. Een tweede kandidaat met een hogere lichtscore behield zijn directe bijdrage terwijl de kaart bij de oorspronkelijke eigenaar bleef. Intrekken van de aanwijzing droeg de rij over en vernieuwde de kaart.

Tijdens een verre teleport kan het hele bereik van de lamp buiten de gepubliceerde dekking liggen. Dan blijft de bron gewoon licht geven. Zodra een deel van het bereik bekend is, neemt de kaart alle gepubliceerde occluders daarin mee. Een afzonderlijke streaminggrens sneed door twee muren. De camera, lichtpositie en vergeleken zichtbare ontvangers waren gelijk vóór en na het inladen van de tweede kant. Van 6.731 overeenkomende ontvangers bleven er bij gedeeltelijke dekking 5.656 beschaduwd. Er waren 761 tijdelijke lichtlekken en nul ontvangers die onterecht donkerder werden dan in het complete beeld. Zowel bij 128² als bij 512² was het resultaat gelijk. Gedurende de overgang viel de bron geen enkel frame volledig terug op schaduwvrij licht. Een grotere atlas lost ontbrekende occluders niet op.

De gemengde LOD-route vergeleek het GPU-beeld met DDA op het gepubliceerde terrein én met de oorspronkelijke bronvoxels. In de open kameropname op 256² met AO weken 16 van 8.762 ontvangers met een straal door meerdere resoluties af van de gepubliceerde geometrie. Op Alpine waren dat 73 van 5.315. Over alle ontvangers van deze twee opnamen verschilden de bronvoxels en gepubliceerde geometrie onderling op respectievelijk 712 en 177 punten. De schaduw volgt de gepubliceerde vorm. In de volledig gedetailleerde kamer hield de muur buiten de camerafrustum bij 13.141 van 13.160 betrokken ontvangers licht tegen. Op Alpine in volledig detail waren 27 van 774 verwachte donkere ontvangers te licht en 78 van 13.445 verwachte lichte ontvangers te donker. Rasterisatie van de harde schaduwrand, bijna evenwijdige lichtstralen en occluders vlak aan de bron blijven zichtbare grenzen van deze methode.

## Reproductie

~~~powershell
dotnet build -c Release
python -B Benchmarks/run_world_shadows.py artifacts/benchmarks/world-shadows/comparison timing
~~~

De verificatie gebruikt de Khronos-laag en synchronisatievalidatie. Onderstaand voorbeeld gebruikt de lokale laag uit de referentieomgeving. Bij een Vulkan SDK-installatie kan `VK_LAYER_PATH` naar de bijbehorende map met laagmanifesten wijzen.

~~~powershell
$env:VK_LAYER_PATH = (Resolve-Path obj/vulkan-validation).Path
$env:VOXELITH_VULKAN_VALIDATION = '1'
$env:VK_LAYER_VALIDATE_SYNC = '1'
$env:VK_LOADER_LAYERS_DISABLE = '~implicit~'
$env:VK_LOADER_DEBUG = 'layer'
python -B Benchmarks/run_world_shadows.py artifacts/benchmarks/world-shadows/validation verify
python -B Benchmarks/run_point_shadows.py artifacts/benchmarks/world-shadows/pilot-regression verify
~~~

De negen integratieroutes omvatten de interactieve bouwtest, twee streaminggrenzen, twee echte vluchten met AO en de vier onafhankelijke beeldanalyses voor kamer en Alpine. De oude schaduwproef liep opnieuw in zeven configuraties. Op Alpine en in de kamer waren de drie opnamen van open, gesloten en schaduwvrij terrein byte voor byte gelijk tussen de interactieve selectie en de eerdere éénlampsproef met AO. De overige regressies omvatten zeventien CPU-smoketests en acht Vulkan-tests voor levensduur, textures, streaming, twee kilometer zichtbaarheid en de oudere lichtpaden. Bij alle 24 native verificaties was de Khronos-laag op instance en device geladen. Er verschenen geen validatiefouten, validatiewaarschuwingen of synchronisatiegevaren. De ruwe frametellers, kwaliteitsmetingen en relevante logregels staan in het [meetarchief](metingen.zip). [Oorspronkelijke puntlichtschaduwproef](../2026-12-04-puntlichtschaduwen/README.md)
