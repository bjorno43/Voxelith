# Puntlichten op open terrein

De gewone volumetrische werelddemo gebruikt standaard een budget van **32 geselecteerde lampen** zodra de lichtstand actief is. Acht is het goedkopere profiel en 64 de bovengrens. De enige verandering aan de selectieregel uit de [halproef](../2026-12-02-puntlichten/README.md) is een scorebonus van 12% voor een nog geldige bron uit het vorige frame. In de dichte nederzetting met 512 lampen verminderde dit bij budget 32 het aantal vervangingen van 63 naar 51. Er ging nog **80,3% van de lineaire directe lichtbijdrage** verloren ten opzichte van alle bronnen. Een globale lijst is bruikbaar voor lokale demonstratielampen. Bij veel kleine, verspreide bronnen hangt de kwaliteit sterk af van welke lichtvlekken de lijst halen.

![GPU-weergave van dezelfde nederzetting met 512 geregistreerde bronnen, van linksboven naar rechtsonder met budget 8, 32, 64 en alle bronnen](selectiebudget.png)

Boven staan budget 8 en 32, onder budget 64 en de offline alle-bronnenreferentie. De drie budgetbeelden gebruiken de oorspronkelijke scores zonder historie op hetzelfde camerastandpunt. Het vierde beeld combineert acht daadwerkelijke GPU-passes met elk hoogstens 64 lampen. De bijdragen zijn na sRGB-decodering in lineaire ruimte opgeteld, met één keer omgevingslicht. Daardoor worden de lichtvlekken in de verte zichtbaar. De hal en de oorspronkelijke renderer zijn nog afzonderlijk startbaar.

## Zichtbare bijdragen en wissels

De vaste nederzetting heeft lage huizen met overhangende daken, wegen en gras. De helft van de bronnen is over het hele gebied verdeeld. De andere helft vormt acht groepen. De eerste 128 lampen zijn ook de eerste 128 van de 512-fixture. Iedere bron hangt boven de plaatselijke ondergrond of het dak. De kwaliteitscamera vliegt 22,4 voxels heen en terug in 141 standen met stappen van 0,32 voxel langs X, een kleine beweging langs Z en een geleidelijke draaiing.

Per stand leest de proef kleur en D32-diepte van de echte Vulkan-renderer op 480 × 270. Op elke zesde rij en kolom worden een zichtbare wereldpositie en vlaknormaal gereconstrueerd. We meten vlakke terreinmonsters binnen 180 voxels. Lucht, kruisvizier en onbetrouwbare normaalreconstructies bij silhouetten vallen buiten de telling. Het omgevingsbeeld levert de getextureerde lineaire reflectie per sample. De offline som berekent voor **iedere geregistreerde lamp** dezelfde diffuse bijdrage als de shader. Deze proef meet 340.480 zichtbare oppervlaktemonsters per bronaantal. Op de 32-lichtencontrole bleef de hoogste fout-p95 per stand onder 0,81 sRGB8-stap per kanaal. Op de middelste stand week de som over alle lampen op p95 hoogstens 1,21 stap af van de onafhankelijke GPU-som in batches.

‘Bijdragend’ telt een geselecteerde bron als minstens één oppervlaktemonster 0,002 lineaire luminantie aan direct licht ontvangt. Gemiddeld haalden 72,4 van alle 128 en 318,4 van alle 512 bronnen die grens. ‘Verlies’ is het weggelaten aandeel van de opgetelde **directe** lineaire luminantie, vóór verzadiging. Het is geen percentage verlies van de totale waargenomen beeldhelderheid. De ruwe gegevens bevatten ook de aantallen met een positieve bijdrage onder de zichtbaarheidsdrempel.

Voor een lijstwissel worden de vorige en nieuwe selectie op **dezelfde huidige ontvangers** doorgerekend. Zo valt de perspectiefverandering uit het verschil. ‘Sprong’ telt het percentage pixelmonsters over de 140 stappen waarvan de weergegeven helderheid meer dan 2 of 10 van de 255 codestappen verandert. De laatste kolommen geven de hoogste sprong-p99 van één stand en het maximale individuele verschil. De eerste gevulde lijst telt niet als wissel.

| Registraties | Budget | Bonus | Bijdragend | Verlies | In / uit | Sprong >2 | Sprong >10 | Hoogste p99 | Hoogste pixel |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| 128 | 8 | uit | 5,8 | 72,1% | 20 / 20 | 0,65% | 0,11% | 26,0 | 50,1 |
| 128 | 8 | 12% | 5,7 | 72,1% | 13 / 13 | 0,30% | 0,06% | 38,6 | 60,9 |
| 128 | 32 | uit | 19,8 | 49,8% | 25 / 25 | 0,52% | 0,15% | 40,5 | 153,8 |
| 128 | 32 | 12% | 19,8 | 49,9% | 20 / 20 | 0,28% | 0,08% | 83,5 | 153,3 |
| 128 | 64 | uit | 43,7 | 12,6% | 22 / 22 | 0,19% | 0,05% | 12,2 | 127,6 |
| 128 | 64 | 12% | 43,7 | 12,6% | 17 / 17 | 0,13% | 0,03% | 12,3 | 95,0 |
| 512 | 8 | uit | 7,1 | 93,0% | 32 / 32 | 2,88% | 0,86% | 87,4 | 176,6 |
| 512 | 8 | 12% | 7,0 | 93,2% | 22 / 22 | 1,58% | 0,50% | 135,0 | 176,1 |
| 512 | 32 | uit | 26,0 | 80,5% | 63 / 63 | 2,74% | 0,74% | 88,2 | 154,5 |
| 512 | 32 | 12% | 25,9 | 80,3% | 51 / 51 | 2,29% | 0,65% | 92,1 | 148,0 |
| 512 | 64 | uit | 48,8 | 59,3% | 81 / 81 | 1,87% | 0,55% | 63,5 | 92,7 |
| 512 | 64 | 12% | 48,7 | 59,3% | 67 / 67 | 1,32% | 0,35% | 60,6 | 89,6 |

De bonus vermindert voor alle zes budget/bronaantal-combinaties het aantal wissels en het aandeel zichtbaar verspringende monsters. Het weggelaten directe licht bleef binnen 0,24 procentpunt van de oorspronkelijke score. Een enkele felle vlek kan nog in één frame wegvallen. Ook de slechtste p99 per stand kan stijgen wanneer een wissel pas later plaatsvindt. De bonus is geen temporele overgang van de lichtsterkte.

## Kosten met bewegende camera

De 56 timingruns gebruiken de RTX 2070 SUPER met driver 621.01. Alle runs gebruiken textures, 4× anisotropie, zes mipniveaus, GPU-culling en incremental + full. De opstelling heeft een detailvenster van 7 × 7 × 7. Na initiële streaming en opwarming verandert de proef eerst 48 keer uitsluitend de lichtbronnen. Daarna vliegt de camera een vaste route van 192 frames met richtingsverandering en sectieovergangen. De streamer blijft gedurende de hele meting actief. Twee onafhankelijke processen per configuratie draaien in tegengestelde matrixvolgorde. Validatie en beeldteruglezingen gebeuren apart.

De tabellen middelen de statistieken van beide herhalingen. ‘Max’ is het hoogste individuele frame. GPU-tijd komt uit de bestaande Vulkan-timestamps rond het renderwerk. CPU-selectie meet de frustumtest, rangschikking en het vullen van de geselecteerde records. De framepercentielen bevatten ook streaming, wachten en presentatie. De volledige CSV geeft beide herhalingen, de ongestabiliseerde selectie, statische GPU-kosten en afzonderlijke p50/p95/p99/max. [Volledige timingmatrix](matrix.csv)

### Nederzetting op 1920 × 1080

De timingroute gebruikt 256 × 128 voxels LOD-afstand en de gestabiliseerde lijst. Aantallen zijn gemiddelden en tijden zijn in ms.

| Registraties | Budget | Kandidaten | Geselecteerd | CPU-selectie | GPU | Frame p50 | Frame p95 | Frame p99 |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| 128 | 8 | 92,6 | 8,0 | 0,036 | 0,235 | 1,24 | 2,15 | 2,97 |
| 128 | 32 | 92,6 | 32,0 | 0,097 | 0,605 | 1,62 | 2,96 | 5,52 |
| 128 | 64 | 92,6 | 64,0 | 0,088 | 1,103 | 2,16 | 3,74 | 5,27 |
| 512 | 8 | 391,2 | 8,0 | 0,122 | 0,234 | 1,34 | 2,31 | 3,14 |
| 512 | 32 | 391,2 | 32,0 | 0,117 | 0,603 | 1,65 | 2,97 | 3,66 |
| 512 | 64 | 391,2 | 64,0 | 0,123 | 1,086 | 2,12 | 3,59 | 4,55 |

### Alpine en Vertical op 2.048 × 512 voxels

Beide werelden gebruiken seed 1337, 512 lampen, dezelfde lichtposities per wereld en budget 32. Bij AO aan is radius 48 aangevraagd. De resoluties zijn 1920 × 1080 en 3440 × 1420. De referentie maakt de oorspronkelijke pipeline aan zonder lichtbuffers. Alle tijden zijn in ms.

| Wereld | Breedte | AO | GPU ref. | GPU licht | CPU-selectie | p99 ref. | p50 licht | p95 licht | p99 licht | Max licht |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| Alpine | 1920 | uit | 0,263 | 0,978 | 0,096 | 3,24 | 1,96 | 3,28 | 4,32 | 8,08 |
| Alpine | 1920 | aan | 0,295 | 1,058 | 0,095 | 2,52 | 2,09 | 3,57 | 6,39 | 9,87 |
| Alpine | 3440 | uit | 0,529 | 2,345 | 0,080 | 4,26 | 4,13 | 6,19 | 7,94 | 11,72 |
| Alpine | 3440 | aan | 0,603 | 2,443 | 0,083 | 4,48 | 4,33 | 6,29 | 6,84 | 11,26 |
| Vertical | 1920 | uit | 0,291 | 1,218 | 0,055 | 3,56 | 2,20 | 3,70 | 4,64 | 9,73 |
| Vertical | 1920 | aan | 0,312 | 1,260 | 0,096 | 3,24 | 2,32 | 3,89 | 5,82 | 8,40 |
| Vertical | 3440 | uit | 0,599 | 2,816 | 0,081 | 4,50 | 4,61 | 6,80 | 8,01 | 13,11 |
| Vertical | 3440 | aan | 0,665 | 2,896 | 0,064 | 4,37 | 4,78 | 7,11 | 8,50 | 11,21 |

De hoogste arenareservering over alle routes was 32 MiB. Geen route registreerde een terugval wegens het LOD- of AO-budget. De lichtuniformbuffer reserveert 2.080 bytes, met 1.056 geschreven bytes per frame bij 32 geselecteerde lampen. De emissietabel gebruikt 16 bytes per GPU-materiaalslot. Vertexstride, materiaalcapaciteit en streamingbudgetten zijn behouden.

In elke timingrun gaven de 48 stationaire toevoegingen, verplaatsingen, aanpassingen en verwijderingen **nul extra terreinmeshtaken, nul meshuploads en nul wijzigingen aan voxel- of bezettingsrevisie**. Tijdens de vlucht is reguliere streaming gemeten. Bij gelijke configuratie kwamen de initiële meshbytes en uiteindelijke getekende brickkeys overeen. Zonder AO kwamen ook de uiteindelijke meshbytes exact overeen. Bij Alpine met AO lagen die tussen 10.750.752 en 11.102.400 bytes. De AO-nabijzone hanteert een extra sectie voor eerder behouden bricks. Verschillend getimede tussenpublicaties kunnen daardoor bij dezelfde eindselectie andere AO-onderverdelingen behouden. De gepaarde frametijden meten dus het gedrag van de hele bewegende scène. De stationaire lichtmutaties isoleren de invloed op meshing.

## Gebruik, controles en beperkingen

Start een gewone volumetrische wereld met `--point-lights` en eventueel `--light-budget 8`. Ook zonder de vlag schakelt **L** de lichtpipeline in tijdens een volumetrische sessie. **T/G/R/X** bedienen het plaatsen, verplaatsen, verkleuren en verwijderen van tijdelijke lampen. **F** bestuurt de cameralamp. Alleen wereld- en materiaalbewerkingen zijn persistent. [Startcommando en bediening](../../../README.md#puntlichten-in-je-eigen-wereld)

De puntlicht-, AO-, planner-, geometrie-, streaming-, materiaal- en saveregressies en de vorige Vulkan-halproef zijn behouden. De validatieroutes controleren de echte device-laag en GPU-culling op Alpine en Vertical met AO. In de gewone applicatie zijn tijdelijke Alpine-v1-, Vertical-v2- en Alpine-v3-sessies geopend, via de venstertoetsen bediend, gesloten en heropend. De opgeslagen bytes bleven gelijk. De v3-sessie gebruikte een catalogus met een emissief materiaal. [Meetbestanden, routes per stand en validatielogs](metingen.zip)

De meting betreft één GPU, korte routes en één vaste verdeling per bronaantal. Camerabeweging bij lichtbudgetverzadiging kan zichtbare lokale sprongen geven. Terrein blokkeert nog geen direct licht. De lichtposities gebruiken een camera-relatieve oorsprong. De bestaande absolute float-projectie van terrein leverde in de hal bij ±33.554.432 voxels geen bruikbare terreindiepte meer. Volledige camera-relatieve terreinrendering is een eigen toekomstige mijlpaal. [Precisiecontrole van de oorspronkelijke projectie](../2026-12-02-puntlichten/README.md)

~~~powershell
dotnet build -c Release
dotnet exec bin/Release/net10.0/Voxelith.dll --point-light-smoke
python Benchmarks/run_open_lights.py artifacts/benchmarks/wereldlichten
# Met de lokale Khronos-laag
$env:VK_LAYER_PATH = (Resolve-Path obj/vulkan-validation).Path
$env:VOXELITH_VULKAN_VALIDATION = '1'
$env:VK_LAYER_VALIDATE_SYNC = '1'
$env:VK_LOADER_LAYERS_DISABLE = '~implicit~'
$env:VK_LOADER_DEBUG = 'layer'
python Benchmarks/run_open_lights.py artifacts/benchmarks/wereldlichten-checks --checks
~~~
