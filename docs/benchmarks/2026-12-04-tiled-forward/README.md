# Tiled forward lighting op voxelterrein

De globale lijst met 32 lampen blijft het interactieve profiel. Met 128 lampen in de nederzetting benadert een lokale lijst de alle-bronnenreferentie. Bij 512 lampen in dezelfde straten raken bijna alle lijsten vol. Bij 512 kleine verspreide lampen behoudt de tegelproef alle gemeten directe bijdrage en daalt de GPU-tijd. De ruimtelijke verdeling en de bereiken van de lampen bepalen welk resultaat je krijgt.

![Nederzetting met 512 lampen vanuit dezelfde camera. Boven globaal 32 en tegels met cap 32. Onder tegels met cap 64 en alle bronnen.](vergelijking.png)

Pose 70 van de 1080p-probe. Links boven staat de globale selectie zonder historie. Beide tegelbeelden gebruiken 32 × 32 native pixels. De referentie rechts onder telt acht echte GPU-passes in lineaire ruimte op. De huizen halverwege de straat maken zichtbaar hoeveel directe verlichting zelfs bij cap 64 nog ontbreekt.

## Methode

De nederzetting, lampen en camera's komen uit `cb3db96`. Iedere run gebruikt 2.048 × 512 voxels LOD-afstand, detailradius 3 op beide assen, incrementele planning, volledige publicatie en textures. De 192 native timingframes per proces gebruiken GPU-culling en AO uit. We meten de volledige terrainpass via GPU-timestamps en de frametijden tussen opeenvolgende rendercallbacks inclusief streaming en presentatie. De selectie, tegellijstopbouw en kopie naar coherent gemapt geheugen hebben afzonderlijke CPU-timers. De globale selectietijd omvat het vullen van de geselecteerde records. De tegelproef voert geen compute-dispatch voor verlichting uit.

De matrix omvat 56 basisruns, zeven herhalingen in omgekeerde volgorde voor de dichte ultrawide-nederzetting en zes runs voor bijzondere bronverdelingen. Hardware was een GeForce RTX 2070 SUPER met driver 621.01. Eén GPU en korte routes zijn voldoende om deze hypothese te toetsen. Verschillen van enkele honderdsten milliseconde en losse frametijdpieken zijn geen betrouwbare rangschikking. De twee resoluties hebben verschillende zijverhoudingen en tonen dus verschillende ontvangers.

Kwaliteit is apart gemeten op 141 vaste camera's per configuratie. De diepte- en kleurprobes van 480 × 270 en 688 × 284 gebruiken de tegelgrenzen van respectievelijk 1920 × 1080 en 3440 × 1420. De offline referentie berekent voor **elke geregistreerde bron** de directe verlichting op vlakke, zichtbare oppervlaktemonsters binnen 180 voxels. Er zijn 340.430 respectievelijk 503.042 geldige monsters per route. Behoud is de som van de geselecteerde lineaire directe luminantie gedeeld door de som over alle bronnen. Omgevingslicht, emissie en de sRGB-weergave tellen daarin niet mee. De helderheidsfout en zichtbare sprongen gebruiken juist de weergegeven luminantie in sRGB8-stappen. Voor opeenvolgende camera's wordt dezelfde ontvanger teruggeprojecteerd en op oude diepte gecontroleerd. De sprong meet uitsluitend het effect van veranderde lijstinhoud op die ontvanger.

## Zichtbare bijdrage in de nederzetting

Getallen zijn percentages van het directe licht. De globale profielen gebruiken de bestaande 12% scorebonus voor eerder geselecteerde bronnen. De tegelproef ordent kandidaten per frame op de oorspronkelijke basisscore, met stabiele ID bij een gelijke score.

| Lampen | Raster | Globaal 8 | Globaal 32 | Globaal 64 | 16 / 32 | 16 / 64 | 32 / 32 | 32 / 64 |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| 128 | 1080p | 27,9 | 50,1 | 87,4 | 97,2 | 100,0 | 96,4 | 100,0 |
| 128 | 1420p | 33,3 | 54,8 | 87,7 | 97,2 | 100,0 | 96,7 | 100,0 |
| 512 | 1080p | 6,8 | 19,7 | 40,7 | 22,8 | 54,1 | 22,8 | 53,9 |
| 512 | 1420p | 6,6 | 20,1 | 38,9 | 22,9 | 52,1 | 22,9 | 51,9 |

Bij 128 bronnen en 32-pixeltegels op 1080p daalde de gemiddelde helderheidsfout van 10,45 naar 0,88 stappen. De grootste individuele fout was nog 181,32 stappen. Bij 512 bronnen daalde het gemiddelde met dezelfde instellingen slechts van 56,37 naar 53,53. Het aandeel gematchte ontvangers met een selectiesprong boven twee stappen steeg van 2,29% naar 3,90%. Met cap 64 daalde de gemiddelde fout naar 28,38, maar bleef het sprongpercentage 4,08%. Hogere totale lichtopbrengst garandeert dus geen rustiger beeld tijdens de vlucht. De CSV bevat ook de hoogste p95 over de afzonderlijke camera's, de maximale fout en sprongen boven tien stappen. [Kwaliteitsmetingen per profiel](quality.csv)

## Tegelbezetting en bijzondere gevallen

De volgende tellingen zijn voor de **native timingvlucht** op 3440 × 1420, met 32-pixeltegels en cap 32. De gemiddelden en percentielen wegen iedere schermtegel in ieder frame even zwaar. Een overvolle tegel telt opnieuw wanneer hij in een volgend frame overvol is. Elke regel omvat 933.120 tegelwaarnemingen.

| Wereld en bronnen | Kandidaten gem. / p95 / max | Lijst gem. / p95 / max | Overvolle tegels | Geweigerde paren |
| --- | ---: | ---: | ---: | ---: |
| Nederzetting 128 | 25,0 / 39 / 49 | 23,9 / 32 / 32 | 180.857 | 979.885 |
| Nederzetting 512 | 103,7 / 159 / 193 | 32,0 / 32 / 32 | 933.120 | 66.889.527 |
| Alpine 512 | 52,3 / 105 / 139 | 27,9 / 32 / 32 | 624.903 | 22.786.711 |
| Vertical 512 | 2,6 / 7 / 64 | 2,6 / 7 / 32 | 6.991 | 50.333 |

Het aantal lichtevaluaties op **zichtbaar terrein** is afzonderlijk geschat met de exacte maskerlengte op iedere geldige kwaliteitsprobe. Bij 128 lampen en 32-pixeltegels op 1080p loopt de shader gemiddeld 27,12 bronnen langs bij cap 32 en 28,28 bij cap 64. Bij 512 lampen wordt dat 32,00 en 63,95. Dit meet de shaderlus op die ontvangers. Overdraw, lucht en helpers aan driehoeksranden zijn geen onderdeel van de schatting.

| Bijzondere proef op 1080p | Globaal 32 behouden | Tegel 32 / cap 32 behouden | Evaluaties per terreinmonster met tegels | GPU globaal / tegels (ms) |
| --- | ---: | ---: | ---: | ---: |
| Eén licht met bereik 160 | 100% | 100% | 1,00 | 0,153 / 0,177 |
| 512 sterk overlappende lichten | 5,75% | 5,70% | 32,00 | 0,591 / 0,828 |
| 512 verspreide lichten met bereik 5 | 63,19% | 100% | 6,80 | 0,593 / 0,351 |

De kleine lampen hebben dezelfde deterministische kleuren en hangen elk boven de plaatselijke ondergrond of het dak. Hun XZ-posities zijn zonder clusters over de nederzetting verdeeld. Geen enkel bron-tegelpaar werd in hun kwaliteits- of timingvlucht geweigerd. Bij de sterk overlappende fixture werden op de kwaliteitsroute juist 138.067.200 paren geweigerd. De proef controleert per ontbrekende bijdrage op een bemonsterde ontvanger dat de geprojecteerde bron inderdaad de desbetreffende tegel bereikt én dat de lijst vol is.

## Tijd en ruimte

GPU-gemiddelden in ms voor de eerste native run. G8/G32/G64 zijn de globale budgetten. De tegelkolommen geven tegelzijde in pixels en maximumaantal bronnen per tegel.

| Wereld en bronnen | Raster | Globaal 8 | Globaal 32 | Globaal 64 | 16 / 32 | 16 / 64 | 32 / 32 | 32 / 64 |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| Nederzetting 128 | 1080p | 0,23 | 0,59 | 1,03 | 0,72 | 0,74 | 0,72 | 0,77 |
| Nederzetting 128 | 1420p | 0,52 | 1,33 | 2,47 | 1,60 | 1,67 | 1,65 | 1,70 |
| Nederzetting 512 | 1080p | 0,23 | 0,59 | 1,04 | 0,88 | 1,56 | 0,88 | 1,58 |
| Nederzetting 512 | 1420p | 0,51 | 1,34 | 2,43 | 2,04 | 3,68 | 2,02 | 3,60 |
| Alpine 512 | 1080p | 0,41 | 0,98 | 1,76 | 1,38 | 1,97 | 1,34 | 2,08 |
| Alpine 512 | 1420p | 0,90 | 2,30 | 4,09 | 3,04 | 4,32 | 2,99 | 4,35 |
| Vertical 512 | 1080p | 0,49 | 1,20 | 2,12 | 0,53 | 0,55 | 0,52 | 0,54 |
| Vertical 512 | 1420p | 1,04 | 2,74 | 5,07 | 1,13 | 1,11 | 1,08 | 1,11 |

In de herhaalde dichte ultrawide-vlucht kostten globaal 32, tegel 32 / cap 32 en tegel 32 / cap 64 respectievelijk 1,33, 2,03 en 3,62 ms GPU. De eerste run liet dezelfde volgorde zien. De frame-p99 voor die drie profielen was in de eerste run respectievelijk 8,97, 5,82 en 7,97 ms en bij herhaling 5,51, 7,33 en 8,87 ms. De GPU-timestamps zijn voor deze vergelijking beter herhaalbaar dan de p99 van de hele streamingroute. [69 native runs inclusief CPU-selectie, lijstopbouw, upload, bufferbytes en frame-p50/p95/p99/max](matrix.csv)

Voor de dichte ultrawide-vlucht met cap 32 kostte projecteren en sorteren bij 32-pixeltegels 0,140 ms, het opbouwen van de lijsten 0,180 ms en de gemapte kopie 0,015 ms. Gemiddeld werd 247 kB per frame geschreven, met een piek van 306 kB. Bij 16-pixeltegels waren die tijden 0,212, 0,599 en 0,059 ms en was de gemiddelde upload 936 kB. De complete GPU-lichtbuffers besloegen respectievelijk 2,50 en 9,47 MiB. De vooraf gereserveerde CPU-arraypayload voor de tegelplanner was 2,81 en 9,85 MiB, exclusief arrayheaders en het gedeelde lichtregister. Globaal 32 schreef 1.056 bytes per frame in een buffer van 2.080 bytes met daarnaast 144 bytes voor materiaalemissie. De CSV-kolom `cpuArrays` telt de extra arrays van de tegelplanner. De tegelpercentielen zijn leeg bij het globale profiel. De tegelmaskers reserveren ruimte voor het harde registermaximum van 4.096 lampen. In elk frame wordt alleen het benodigde aantal woorden per tegel geschreven.

## Correctheid en vervolg

De projectietest controleert beide tegelgroottes, gedeeltelijke randtegels, een bol rondom het oog, een doorsneden near plane, een middelpunt buiten beeld, een bol achter de camera en verschoven wereldcoördinaten. Een zwakke 513e lamp blijft zichtbaar in haar eigen tegel. Bij 4.096 samenvallende bronnen wordt de cap deterministisch toegepast. Alle geregistreerde overflow-aantallen en geweigerde paren op de kwaliteitsroute zijn onafhankelijk uit de geprojecteerde rechthoeken nagerekend.

Elke native route vergeleek de initiële en uiteindelijke meshpayload en de hash van de uiteindelijke drawkeys tussen profielen. In de geïsoleerde reeks van 48 toevoegingen, wijzigingen en verwijderingen bleven terreinmeshtaken, meshuploads en beide voxelrevisiedelta's nul. De bestaande tests voor onder meer volumetrische selectie, grenzen, saves, materialen, textures, AO en Vulkan-resourcelevensduur slaagden. Vulkan-validatie met synchronisatiecontrole draaide afzonderlijk op Alpine en Vertical met AO, en op de kwaliteitsroute met CPU- en GPU-culling. Beide cullingpaden leverden identieke tegel- en referentiebeelden op de controlepose. De hoogste p95-afwijking tussen tegelshader en analytische probe was 0,90 sRGB8-stap per kanaal. De afzonderlijke globale wereldlichten- en halcontroles zijn eveneens herhaald.

De beperking op dicht terrein zit vooral in de overlap op het scherm. 16-pixeltegels leveren daar slechts enkele tienden procentpunt meer direct licht op dan 32-pixeltegels. Beide missen informatie over de afstand van de ontvanger. Een volgende beperkte proef kan de beschikbare bronruimte eerst op diepte verdelen en de winst op dezelfde ontvangers toetsen. Behoud ook de volledig overlappende fixture om de grens van die aanpak te meten. Schaduwselectie kan later een eigen budget krijgen. [Ontwerp en budgetten](../../tiled-forward.md)

## Reproductie

Voer deze commando's vanaf de repositoryroot uit op een Vulkan-systeem. Zet voor de afzonderlijke validatierun `VOXELITH_VULKAN_VALIDATION=1`, `VK_LAYER_VALIDATE_SYNC=1` en wijs `VK_LAYER_PATH` naar de beschikbare Khronos-laag.

```powershell
dotnet build -c Release
dotnet exec bin/Release/net10.0/Voxelith.dll --tile-light-smoke
python Benchmarks/run_tile_lights.py artifacts/benchmarks/tiled/timing timing
python Benchmarks/run_tile_lights.py artifacts/benchmarks/tiled/quality quality
python Benchmarks/summarize_tile_quality.py artifacts/benchmarks/tiled/quality artifacts/benchmarks/tiled/quality.csv
python Benchmarks/run_tile_lights.py artifacts/benchmarks/tiled/validation checks
```

Per kwaliteitsstand bevat het archief energie, helderheidsfouten, reprojectiesprongen, tellingen en een compacte overflowregistratie. In `overflow.bin` staan little-endian 32-bit standnummer, aantal overvolle tegels en aantal geweigerde paren. Bij overflow volgen het recordaantal en de records in prioriteitsvolgorde, elk met een 32-bit runtime-ID en vier inclusieve 16-bit tegelgrenzen (links, rechts, boven, onder). Voor een tegel zijn alle overlappende ID's na de cap de geweigerde bronnen. Het samenvattingsscript verifieert de tellingen. [Ruwe meetgegevens en validatielogs](metingen.zip)
