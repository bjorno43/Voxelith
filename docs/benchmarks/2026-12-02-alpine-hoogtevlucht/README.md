# Alpine-hoogtevlucht bij een leeg residentievenster

Op checkpoint `99e2e75` verloor Alpine bij stijgen van Y=113 naar Y=114 in één publicatie alle bricks op LOD 0–5. Er bleven 25 bricks op LOD 6 over. Onder de wereld trad dezelfde fout op tussen Y=−50 en −51. De gepubliceerde selectie viel bij beide grenzen terug op de wortels van de LOD-boom. De teller voor budgetterugval bleef nul.

## Reproductie

Alpine, seed 1337, vaste X/Z van de demospawn (28, 88), horizontale detailradius 16, verticale detailradius 3 en afstand 2.048/512. De vlucht gebruikt de normale streamingpomp, asynchrone incrementele planner, volledige atomaire publicatie en Vulkan met GPU-culling. Iedere renderstap verplaatst de camera één voxel. Op 25 vaste punten wacht de proef op sectieresidentie, installatie, uploads en publicatie. Elke CSV registreert nieuwe publicaties die de renderlus waarneemt én een afzonderlijke regel voor elke tot rust gekomen selectie. Alleen de meetpunten zijn tussen processen op hetzelfde tijdstip in de route uitgelijnd.

`resident_min/max` en `planner_min/max` zijn inclusieve **sectiecoördinaten**, `y` is de camerahoogte in **voxels**. Een minimum groter dan het maximum betekent een leeg interval. De aantallen per niveau omvatten de hele actieve dekking, inclusief geldige lege bricks. `central_lod` meet de brick van het gegenereerde oppervlak op de X/Z van de camera, of de bodem bij vliegen onder de wereld. De GPU-diepteproef bemonstert het hele gerenderde beeld van 640 × 360 pixels en bewaart de checksum van de ruwe D32-waarden. Bij Y=0 kijkt de camera vanaf de ondergrens omlaag en bevat dat meetbeeld uitsluitend de achtergrond.

| Stijgend op Alpine | Residentievenster | Nieuw plannervenster | Oude actieve bricks L0…L6 | Nieuwe actieve bricks L0…L6 |
| ---: | --- | --- | --- | --- |
| Y=113 | 3…3 | 3…9 | 2312, 511, 68, 38, 36, 34, 13 | 2312, 511, 68, 38, 36, 34, 13 |
| Y=114 | 4…3 (leeg) | 4…10 | 0, 0, 0, 0, 0, 0, 25 | 0, 800, 68, 38, 36, 34, 13 |
| Y=146 | 6…3 (leeg) | 6…12 | 0, 0, 0, 0, 0, 0, 25 | 0, 0, 144, 44, 36, 34, 13 |
| Y=178 | 8…3 (leeg) | 8…14 | 0, 0, 0, 0, 0, 0, 25 | 0, 0, 0, 64, 36, 35, 13 |
| Y=242 | 12…3 (leeg) | 12…18 | 0, 0, 0, 0, 0, 0, 25 | 0, 0, 0, 0, 36, 23, 17 |
| Y=370 | 20…3 (leeg) | 20…26 | 0, 0, 0, 0, 0, 0, 25 | 0, 0, 0, 0, 0, 16, 21 |
| Y=626 | 36…3 (leeg) | 36…42 | 0, 0, 0, 0, 0, 0, 25 | 0, 0, 0, 0, 0, 0, 25 |

Bij Y=113 waren 1.089 detailsecties resident, bij Y=114 nul. De oude planner ging op die ene stap van 3.012 naar 25 actieve bricks. Met de correctie blijven 989 bricks over. De 2.312 LOD 0-bricks zijn vervangen door 289 LOD 1-bricks van elk acht kinderen. De aantallen op LOD 2–6 blijven op die stap exact gelijk. Onder de wereld doorloopt de bodem achtereenvolgens LOD 0 bij Y=−50 en LOD 1, 2, 3, 4 en 5 bij −51, −83, −115, −179 en −307. Na terugkeer naar de spawn is de dieptebuffer weer identiek aan die bij vertrek.

## Oorzaak en correctie

Alpine beslaat voxels 0…63, ofwel secties 0…3. Door de bestaande hysteresis van twee voxels blijft het verticale centrum tijdens het stijgen tot en met Y=113 in sectie 6. Op Y=114 wordt het sectie 7. Het oorspronkelijke plannervenster gebruikte dezelfde doorsnede met de wereld als de sectiestreamer. Daardoor kreeg de volledige én de incrementele solver het lege interval 4…3. De intersectietest verwierp dan ook alle aanleidingen tot verfijning waarvoor verder weg nog een LOD-marge geldt.

Het residentievenster is nog steeds de doorsnede met de wereld. De planner krijgt het volledige cameravenster rond hetzelfde centrum met hysteresis. Beide solvers meten de verticale afstand tot het deel van een brick binnen de wereldgrenzen. Dat is relevant bij een wereld van 64 voxels en een LOD 6-brick van 1.024 voxels hoog. De ongebruikte ruimte boven het terrein zou anders de verfijning aan die kant te lang vasthouden. De marges per niveau, de horizontale selectie, 2:1-balancering en de bestaande zichtafstanden blijven van kracht. De resolutie verandert in discrete kubische stappen. [Vensterberekening](../../../World/SectionStreamer.cs) · [Gedeelde verfijningsregel](../../../World/VolumeBrick.cs)

## Verificatie

- De vlucht is op de RTX 2070 SUPER voor én na de correctie met textures uit en aan (4× anisotropie) uitgevoerd. Binnen iedere versie kwamen op alle 25 meetpunten de zeven aantallen, de meshbytes en de dieptechecksums overeen. Op Y=114 verschilden de checksums tussen de oude en de gecorrigeerde versie. Zo is de geometrische verandering ook na GPU-culling en rasterisatie teruggevonden.
- De maximale gemeten actieve selectie was 5.035 bricks en 51.614.208 bytes meshpayload. De grootste gemeten arenareserve was 128 MiB. De limieten blijven 32.768 bricks, 64 MiB selectiemeshes en 256 MiB arena. De vier vluchten telden nul budgetterugvallen en nul overstappen van de incrementele naar de volledige solver.
- De regressie doorloopt beide wereldgrenzen met verticale radiussen 1, 3 en 8, inclusief een volledig negatieve wereld en wereldgrenzen midden in een sectie. Ze controleert de verwachte niveaus 0–6, vensters na een radiuswijziging en hysteresis bij omkeren. De volledige en incrementele solver leveren bij elk punt dezelfde bladkeys en hetzelfde aantal extra balansbricks. De GPU-vlucht vergelijkt de werkelijk gepubliceerde selectie bij elke stop ook met de volledige solver. [CPU-regressie](../../../Tests/IncrementalVolumeSmoke.cs) · [GPU-vlucht](../../../Benchmarks/AlpineAltitudeFlight.cs)
- Release en QualityPilot bouwden zonder waarschuwingen. Volume-, publicatie-, async-, incrementele planner-, sectie-, Vertical-, Alpine- en plannerregressies slaagden, inclusief vlakdekking op zes zijden, negatieve grenzen, stale werkresultaten en saveherstel.

De vier vluchten en de bestaande 2-km-zichtproef draaiden met de Khronos-laag en synchronisatievalidatie. De vijf loaderlogs bevestigen de laag op instance en device. Er zijn geen validatiefouten, waarschuwingen of synchronisatiemeldingen gevonden.

## Herhalen

~~~powershell
dotnet build -c Release
dotnet exec bin/Release/net10.0/Voxelith.dll --incremental-volume-smoke
python Benchmarks/run_altitude_flight.py artifacts/benchmarks/hoogtevlucht
~~~

De vergelijker schrijft per textuurmodus de publicatie- en meetpuntregels en controleert de dieptechecksums. Voor de nulmeting is dezelfde vlucht aan een aparte checkout van `99e2e75` toegevoegd via de CLI-ingang `--alpine-altitude-flight <csv>`. Gebruik daar bij het uitlezen van beide vensters de toenmalige eigenschap `sections.TargetBox`. De baseline draaide de oorspronkelijke enginecode. Geef de gebouwde DLL aan het script met `--binary`. [Ruwe traces en Vulkan-logs](metingen.zip)
