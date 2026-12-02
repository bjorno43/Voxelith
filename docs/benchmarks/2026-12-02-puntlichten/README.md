# Gekleurde puntlichten op dezelfde terreinmeshes

Op de RTX 2070 SUPER kostte de oorspronkelijke renderer 0,116 ms GPU-tijd in de demonstratiehal op 1920 × 1080. Bij 512 kandidaatlichten steeg dit naar 0,203 ms met acht geselecteerde bronnen, 0,514 ms met 32 en 0,948 ms met 64. Iedere belichte timingrun bevatte 2.640 verplaatsingen van een bron en nul nieuwe terreinmeshtaken of meshpublicaties. Voor een eerste integratie adviseren we een budget van 32 bronnen, met acht als goedkoper profiel. De gewone wereldrenderer behoudt zijn bestaande pad. [Technisch ontwerp](../../puntlichten.md)

![Links de oorspronkelijke renderer, rechts dezelfde hal met weinig omgevingslicht, een warme fakkel en twee gekleurde bronnen](vergelijking.png)

De linker en rechter GPU-opname gebruiken dezelfde camera, meshes, textures, mipmaps en optionele voxel-AO. Rechts staat het omgevingslicht op 0,055. Het oranje blok heeft eigen emissie. De warme bron ernaast kan tijdens het vliegen worden verplaatst.

## Meetopstelling

Een vaste camera kijkt naar de trappen, houten sokkels en overhang van een afgesloten hal. Het beeld bevat 2.073.472 terreinpixels op ruim twee miljoen pixels totaal. Acht gepubliceerde LOD 0-bricks en drie LOD 1-bricks in de drawlijst bevatten samen 450 driehoeken en 21.600 bytes terreinvertices. We draaien de gewone volumestreamer ook tijdens de meting. In de volledige reeks controleert de proef per frame de terreinrevisie, meshjobs, generaties, commits, publicaties, drawlijst, vertexbytes en het aantal meshuploads.

De vijf afzonderlijke Release-processen draaiden achtereenvolgens op driver 621.01. Twee gebruikten de oorspronkelijke renderer zonder lichtresources. Twee gebruikten GPU-culling met een tegengestelde volgorde van de twaalf lichtconfiguraties. Eén doorliep dezelfde reeks met CPU-culling. Iedere rij heeft 48 opwarmframes en 192 meetframes per proces, met ongecapte presentatie, textures, viermaal anisotropie, zes mipniveaus en voxel-AO. Beeld- en dieptecontroles en de afzonderlijke Vulkan-validatieruns vallen buiten de timingvensters.

## Tijd en upload per frame

Geregistreerd telt alle bronnen. Kandidaat telt helderheidsdragende bronnen waarvan het invloedsvolume de conservatieve frustumtest haalt. Selectie is het werkelijke aantal shaderrecords. De extra kandidaten in de 512/8-rij staan achter de camera. In de 512/512-rijen overlappen de lichtvolumes bij de camera. Elke terreinpixel doorloopt alle geselecteerde records. De selectie houdt nog geen rekening met de zichtbaarheid van individuele ontvangers.

Alle tijden zijn in ms. GPU is het gemiddelde tussen de bestaande Vulkan-timestamps rond het opgenomen renderwerk. CPU is bronmutatie plus de bestaande upload- en record/submit-tijden. De selectie en de gemapte bufferschrijfactie vallen binnen CPU. Het frame-interval omvat ook wachten, presentatie en de streamingpomp. De tabel middelt beide afzonderlijke runstatistieken, behalve ‘max’ dat het hoogste gemeten frame van beide neemt. De CSV bevat ook de individuele GPU-p95 en de CPU-cullingrun. [Volledige meetmatrix](matrix.csv)

| Geregistreerd | Kandidaat | Selectie | Upload B | GPU | CPU | Selectie + upload | Frame p50 | Frame p95 | Frame p99 | Frame max |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| Referentie | 0 | 0 | 0 | 0,116 | 0,061 | 0,000 | 0,951 | 1,322 | 1,514 | 2,061 |
| 0 | 0 | 0 | 32 | 0,128 | 0,055 | 0,000 | 0,948 | 1,257 | 1,370 | 1,557 |
| 1 | 1 | 1 | 64 | 0,129 | 0,055 | 0,001 | 0,944 | 1,297 | 1,488 | 1,618 |
| 8 | 8 | 8 | 288 | 0,203 | 0,051 | 0,001 | 1,011 | 1,363 | 1,594 | 1,881 |
| 32 | 8 | 8 | 288 | 0,203 | 0,049 | 0,001 | 1,007 | 1,283 | 1,566 | 1,885 |
| 32 | 32 | 32 | 1056 | 0,516 | 0,050 | 0,002 | 1,313 | 1,672 | 1,916 | 2,230 |
| 128 | 8 | 8 | 288 | 0,203 | 0,051 | 0,001 | 1,010 | 1,367 | 1,527 | 1,620 |
| 128 | 128 | 32 | 1056 | 0,515 | 0,054 | 0,006 | 1,315 | 1,658 | 1,993 | 2,078 |
| 512 | 0 | 0 | 32 | 0,128 | 0,051 | 0,004 | 0,934 | 1,246 | 1,339 | 1,422 |
| 512 | 8 | 8 | 288 | 0,204 | 0,055 | 0,004 | 1,016 | 1,313 | 1,594 | 1,841 |
| 512 | 512 | 8 | 288 | 0,203 | 0,060 | 0,013 | 1,019 | 1,311 | 1,494 | 1,787 |
| 512 | 512 | 32 | 1056 | 0,514 | 0,067 | 0,017 | 1,327 | 1,787 | 1,970 | 2,177 |
| 512 | 512 | 64 | 2080 | 0,948 | 0,102 | 0,043 | 1,791 | 2,333 | 2,523 | 5,183 |

Bij acht daadwerkelijk geselecteerde bronnen bleef de GPU-tijd tussen 0,203 en 0,204 ms bij 8 tot 512 registraties. Voor 512 kandidaatlichten en 32 plaatsen kostte de selectie inclusief schrijven gemiddeld 0,017 ms. De hoogste gemeten frametijd was 5,183 ms bij 64 plaatsen. Met CPU-culling en dezelfde 512 kandidaten kostten 8, 32 en 64 plaatsen respectievelijk 0,221, 0,508 en 0,938 ms GPU-tijd. De beeldchecksums van beide cullingpaden kwamen overeen.

De actieve lichtpipeline reserveert één uniformbuffer van 2.080 bytes en een statische emissietabel van 160 bytes voor de tien GPU-slots in deze scène. Dit zijn logische buffergroottes. De Vulkan-driver kan geheugenallocaties verder uitlijnen. De uploads in de tabel zijn bytes die de host naar de coherente mapping schrijft. Bij omschakelen naar de referentiepipeline schrijft de demo nul lichtbytes. Bij starten zonder lichtcontext zijn beide extra buffers nul bytes. De terreinvertex blijft 16 bytes met een 24-bit materiaalslot.

## Geometrie, kleur en precisie

- **Beweging.** Elke volledige belichte timingsrun verplaatste een bestaande licht-ID in elf configuraties gedurende 240 frames. Er kwamen nul meshtaken, meshuploads en publicaties bij. De tests controleren ook dat de lichtschakelaar het oorspronkelijke kleurbeeld exact terugbrengt. Het dieptebeeld bleef gelijk bij inschakelen van directe belichting.
- **Directe bijdrage.** De onafhankelijke controle reconstrueert vloerposities uit de GPU-dieptebuffer. Op 23.435 monsters binnen en 10.893 buiten het bereik week het rode kanaal hoogstens één sRGB8-stap af van de verwachte Lambert- en afstandsfactor. Een bron onder de vloer verlichtte het bovenvlak niet. Bij 426.938 terreinpixels droegen zowel de rode als de groene bron zichtbaar bij. De gecombineerde kanalen kwamen exact overeen met de afzonderlijke lichtbeelden.
- **Emissie en AO.** Met omgevingslicht nul bleven 14.437 heldere emissiepixels zichtbaar. De directe bijdragen en emissie bleven pixelgelijk bij omschakelen van AO-sterkte nul naar de ingestelde sterkte. Met alleen omgevingslicht verduisterde AO 9.952 terreinpixels met minstens twee stappen in het rode kanaal. De proef slaagde ook zonder textures en zonder AO-meshbouw.
- **Greedy vlakken en LOD.** De proef vergelijkt de lichtfactor per vloerfragment over grote greedy vlakken. Een aparte streamingrun verving de gemengde cut door fijnere geometrie en ging daarna terug. Op 66.963 monsters wisselde de eigenaar aantoonbaar van LOD 1 naar LOD 0 bij gelijke diepte. Na normaliseren voor de verschillende albedo’s was het absolute verschil in directe factor p99 0,0110 en maximaal 0,0225. Dit is gemeten via een 8-bit sRGB-uitvoer. Bij terugkeer naar de oorspronkelijke cut kwamen het volledige belichte beeld en de diepte byte voor byte terug.
- **Coördinaten.** Bij X = +1.048.576 en Z = −1.048.576 veranderde een bronverschuiving van 1/32 voxel 157.866 terreinpixels met minstens één roodstap. De CPU-selectie behield eveneens de fractie 0,125 bij assen van ±33.554.432. Op die uiterste positie leverde de oorspronkelijke GPU-terreinprojectie nul pixels met bruikbare terreindiepte in de hal op. Op deze afstand ontbreekt dus een end-to-end beeldbewijs. De terreinvertexshader projecteert nog met de bestaande float-wereldmatrix.
- **Lichtocclusie.** De diffuse vlaknormaal houdt een licht aan de achterzijde van een oppervlak tegen. Een massieve voxelplaat tussen een licht en een afzonderlijk ontvangend oppervlak werpt in deze proef geen schaduw. Onder de plaat ontvingen 480 bemonsterde vloerpunten direct licht van de bron erboven. Emissie maakt alleen het materiaal zelf zichtbaar.

## Regressies en herhaling

Release, AoPilot en QualityPilot bouwden zonder waarschuwingen. De register-, sectie-, verticale-streaming-, Alpine-, volume-, planner-, publicatie-, async-, incrementele-planner-, voxel-AO-, materiaal-, palet- en saveregressies slaagden. Op de GPU draaiden de oorspronkelijke rooktests voor textures, streaming, terrein, Vulkan-resourcelevensduur en de AoPilot-referentie. De bestaande zichtproef gaf opnieuw 58 axiale en 178 diagonale LOD 6-pixels boven 2.048 voxels. De interactieve lichtdemo startte en sloot met exitcode 0. De GPU-beeldproeven draaiden met expliciete Khronos-validatie en synchronisatiecontrole, met overeenkomstige beelden op GPU-culling, CPU-culling en directe draws. Er verschenen geen Vulkan-validatie- of synchronisatiemeldingen. [Resultaten, beeldchecksums en validatielogs](metingen.zip)

~~~powershell
dotnet build -c Release
dotnet exec bin/Release/net10.0/Voxelith.dll --point-light-smoke
python Benchmarks/run_point_lights.py artifacts/benchmarks/point-lights/timing
# Voor de projectkopie van Khronos-validatie
$env:VK_LAYER_PATH = (Resolve-Path obj/vulkan-validation).Path
$env:VOXELITH_VULKAN_VALIDATION = '1'
$env:VK_LAYER_VALIDATE_SYNC = '1'
$env:VK_LOADER_LAYERS_DISABLE = '~implicit~'
$env:VK_LOADER_DEBUG = 'layer'
python Benchmarks/run_point_lights.py artifacts/benchmarks/point-lights/checks --checks
~~~

De timings gelden voor één GPU, één resolutie en één dichtgevulde binnenruimte. Een bron die uit de top-32 valt kan bij kleine camerabewegingen zichtbaar uitspringen. Voor gebruik op kilometers open terrein willen we vooral meten hoeveel schermpixels de gekozen bronnen werkelijk raken en hoe vaak een zichtbare bron uit de lijst valt. Die meting kan een lokale lichtindeling motiveren. De eerdere AO-, texture- en streamingreferenties blijven afzonderlijk reproduceerbaar.
