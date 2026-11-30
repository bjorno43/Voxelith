# Mijlpaal B – legacywerelden op twee LOD-paden

De route `legacy-volume-match-v1` vergelijkt Hills, Flat en Alpine op seed 1337. Elk paar gebruikt dezelfde startpositie, blikrichting en cameravlucht, dezelfde vier materiaalbewerkingen van een zichtbare voxel op een XZ-hoek, 1920 × 1080, Immediate, GPU-frustumculling, FOV 1,05 rad en een far clip van 4.662 voxels. De vlucht duurt negen seconden en komt terug bij de start. De horizontale detailvensters zijn 7 × 7 en 15 × 15. De volumetrische selectie vraagt 2.048 voxels horizontaal en 512 boven en onder de camera met verticale detailradius 3. Dat laatste detailvenster omvat hier de volledige hoogte rond de edit. De legacyrenderer gebruikt zijn bestaande XZ-selectieregels voor circa twee kilometer bereik. Het verschil in de werkelijke selectie maakt deel uit van de vergelijking.

Release, RTX 2070 SUPER, driver 621.01. Eén run per combinatie, met validatie uit tijdens de prestatiemeting. GPU-verificatie en laagvalidatie draaien afzonderlijk.

~~~powershell
dotnet build -c Release
foreach ($radius in 3, 7) {
    foreach ($world in 'hills', 'flat', 'alpine') {
        foreach ($mode in 'legacy', 'volume') {
            dotnet exec bin/Release/net10.0/Voxelith.dll --compat-benchmark $world $mode --detail-radius $radius
        }
    }
}
~~~

Elke run schrijft `summary.json` en `frames.csv` naar `artifacts/benchmarks/compat-*`. De CSV registreert tijden, positie, residentie, geometrie, geheugen en cumulatieve streamingtellers per frame. [Matrix met de twaalf samenvattingen](matrix.csv)

## Meetdefinities

- Actief en resident zijn bij het kolompad aantallen detailkolommen en grove tegels, bij het volumepad aantallen bricks inclusief geldige lege volumes. De maxima per LOD kunnen op verschillende frames vallen. Een nul voor grove roosterpayload bij het kolompad betekent dat het grove voxelrooster tijdens meshing tijdelijk bestaat.
- Actieve meshpayload meet arena-allocaties van de actieve tekenlijst vóór frustumculling. Overige geüploade payload omvat gestagede meshes en bij het kolompad ook geüploade reservetegels en cache. De gecombineerde piek telt beide per frame op. Arenareservering omvat vrije capaciteit. Getekende driehoeken zijn de piek tijdens de vlucht na culling.
- Eerste dekking is de eerste presentatie met terrein. Initieel volledig en volledig herstel vereisen een afgeronde selectie en een lege uploadwachtrij, vanaf de start respectievelijk het einde van de vlucht. Upload tot presentatie meet nieuwe, geüploade meshes die actief werden. Edit tot presentatie vereist dat de aangepaste mesh het bedoelde materiaal over het geraakte bovenoppervlak bevat en voor het eerst met die mesh wordt gepresenteerd. De camera kijkt bij de vier edits naar dat oppervlak.
- De throughput is het verschil van de cumulatieve tellers tijdens de negen seconden vlucht. Detailgeneratie meet kolommen of secties. Grove volumeroosters en niet-lege uploads hebben afzonderlijke tellers. CPU-tijd omvat streaming op de hoofdthread plus upload, opname en indiening van het frame. GPU-tijd komt uit timestamps. Frametijdpercentielen en gemiddelde CPU- en GPU-tijd gebruiken uitsluitend de vlucht.

## Correctheid en beeld

`--volume-smoke` vergelijkt detailmaterialen en zichtbare vlakdekking van de drie werelden met het kolompad. De rastertest bemonstert de feitelijke driehoeken op gemengde X-, Y- en Z-grensvlakken, twee punten per vlakvak. Dit vangt ontbrekende of dubbele dekking en de eerdere verschoven quadhoek. De suite test ook negatieve Y, exacte grenzen, asynchrone publicatie en grensbewerking. De drie v1-fixtures lezen een expliciete luchtbewerking uit een kolom-save, schrijven op XZ- en verticale sectiegrenzen, laden de secties uit, halen ze opnieuw op en openen het opgeslagen bestand via beide paden.

De grove profieltest gebruikte een gelijk gepositioneerde LOD 6-tegel met 4.096 neerwaartse monsters. Voor Hills raakten beide paden alle 4.096 stralen, met maximaal 16 voxels hoogteverschil. Voor Flat raakten beide alle stralen op dezelfde hoogte, met gras bovenop het volumetrische terrein. Voor Alpine raakten 224 stralen de kolom-LOD en 3.280 de volumetrische LOD, met maximaal 64 voxels verschil. De grove hoogte en aanwezigheid van terrein kunnen in Alpine dus sterk verschillen. LOD 1-fixtures tonen blootgestelde rotsplafonds, sneeuw en gebladerte. Kleine grotten, overhangen en vegetatie kunnen op hogere LOD’s samenvallen met hun omgeving. De regressies zijn automatisch uitgevoerd. De eerdere handmatige acceptatie betrof de fase 4-naadcorrectie.

De [mijlpaal A-metingen en referenties](../../volumetric-lod.md#mijlpaal-a--volumetrische-lod-06) blijven afzonderlijk staan voor de grote verticale testwereld en de publicatiewachttijden.

## Resultaten

Per cel staat eerst het kolompad, gevolgd door het volumetrische pad.

| Wereld | Detail XZ | Eerste dekking (s) | Initieel volledig (s) | Herstel na vlucht (s) | Vlucht-p99 (ms) | Gelijktijdige meshpiek (MiB) |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| Hills | 7 × 7 | 0,35 / 0,89 | 0,58 / 1,60 | 0,03 / 0,14 | 1,38 / 1,59 | 5,27 / 4,42 |
| Hills | 15 × 15 | 0,32 / 0,92 | 0,77 / 1,96 | 0,04 / 0,67 | 1,58 / 1,97 | 10,33 / 9,75 |
| Flat | 7 × 7 | 0,31 / 0,70 | 0,51 / 1,42 | 0,04 / 0,12 | 1,28 / 1,44 | 0,37 / 0,07 |
| Flat | 15 × 15 | 0,31 / 1,02 | 0,73 / 2,06 | 0,05 / 0,45 | 1,37 / 1,67 | 0,76 / 0,15 |
| Alpine | 7 × 7 | 0,35 / 0,47 | 0,82 / 1,66 | 0,07 / 0,25 | 1,32 / 1,69 | 13,41 / 11,40 |
| Alpine | 15 × 15 | 0,32 / 0,48 | 1,02 / 2,31 | 0,09 / 0,78 | 1,70 / 2,19 | 25,52 / 26,49 |

De volumetrische piek was 1.352 actieve en 2.058 residente bricks, beide bij Alpine. De 2:1-balancering voegde per run maximaal 96 nominale bricks aan een selectie toe. De grootste actieve meshpayload was 16,13 MiB. Overige geüploade meshes piekten op 15,77 MiB en de gezamenlijke piek was 26,49 MiB. Detailvoxelpayload piekte op 2,27 MiB in beide paden. Volumetrische roosters voegden maximaal 11,23 MiB toe. De arena piekte in beide paden op 32 MiB. Er waren nul budgetfallbacks. De harde maxima blijven 32.768 bricks per partitie, 64 MiB per meshselectie en een arena van 256 MiB.

Het volumepad genereerde 196–553 detailsecties en 370–639 grove of afgeleide roosters per seconde, met 470–664 niet-lege uploads per seconde. Het kolompad verwerkte 66–142 detailkolommen en 326–641 uploads per seconde. De gemiddelde gemeten hoofdthreadtijd per vluchtframe lag op 0,056–0,074 ms voor het kolompad en 0,070–0,104 ms voor het volumepad. De GPU-gemiddelden waren respectievelijk 0,085–0,340 ms en 0,053–0,340 ms. De vier gemeten zichtbare edits per run kwamen uit op 5,3–18,3 ms voor kolommen en 10,0–16,7 ms voor volumes.

Voor volumetrische meshes lag upload tot presentatie op 45,8–148,3 ms p50 en 100,0–399,4 ms p95. Het kolompad had 1,0–1,3 ms p50 en 719–2.112 ms p95. In die staart tellen ook vooraf geüploade reservetegels mee die pas later in beeld komen. De wachttijd en volledig herstel beschrijven verschillende delen van de planning. Gebruik de volledige partitiewisseling van A en dezelfde volumetrische route als referentie voor mijlpaal C.

## Regressies en Vulkan-validatie

De Release-build slaagde zonder waarschuwingen. Volume-, verticale, sectie-, Alpine-, planner-, save-, streaming-, renderer- en Vulkan-lifetime-smokes slaagden. Met `VK_LAYER_KHRONOS_validation` actief gaven de grafische smokes, de zichttest en vier GPU-verificatieruns nul validatiefouten en nul validatiewaarschuwingen. In de volumetrische runs vergeleek Verify 6.308.201 GPU-kandidaten en drie arenakopieën. De Alpine-kolomrun voegde 1.513.051 kandidaten en twee arenakopieën toe. De zichttest op `vertical` bevestigde weer 58 axiale en 178 diagonale LOD 6-pixels op 2.056–2.096 horizontale voxels.

De uitvoer van de verificatie staat lokaal in `artifacts/benchmarks/compat-validation-20261130T232236`. Gebruik `--compat-benchmark alpine volume verify` om de GPU-vergelijking te herhalen met de Vulkan-validatielaag geconfigureerd.
