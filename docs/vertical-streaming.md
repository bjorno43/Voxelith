# Fase 3 · Onafhankelijke verticale sectiestreaming

Dit verslag bewaart de detailreferentie van fase 3. De nieuwe wereld `vertical` gebruikt inmiddels de [volumetrische LOD van fase 4](volumetric-lod.md). De opdracht `--vertical-benchmark` blijft de detailroute meten.

`SectionStreamer` plant een begrensd venster van 16³-secties rond de camera. XZ hergebruikt de rechthoekverschillen van de kolomplanner. Op Y voegt de streamer alleen binnenkomende lagen toe en ruimt hij uitgaande lagen op. Ook na een diagonale sprong blijft de overlap van de vorige en nieuwe vensters resident. Bij een verticale grens blijft het vorige middelpunt gelden tot de camera twee voxels voorbij de grens komt. Het venster stopt bij de wereldgrenzen.

De standaardradius is 3 op XZ en 3 op Y. Met de maxima 16 en 8 kan het venster op zijn grootst 33 × 33 × 17 = 18.513 residente secties bevatten. Het theoretische maximum voor de dichte voxelpayload is dan ongeveer 72,3 MiB. Lege en homogene secties hebben geen voxelarray. Sparse, door de speler gemaakte edits blijven ook na eviction in de wereldsessie en tellen apart mee.

Er staan maximaal twaalf jobs tegelijk uit, waarvan maximaal zes generatiejobs. De hoofdthread verwerkt resultaten in het bestaande updatepad en publiceert ten hoogste twaalf meshresultaten per update. De update gebruikt de bestaande renderergrens van 64 wachtende mesh-updates voor nieuwe vertexdata. Verwijderingen zijn lege updates en annuleren een eventuele upload zodra er nog geen GPU-mesh bestaat. Verouderde generatieresultaten buiten het venster worden weggegooid. De eigen sectie en maximaal drie geraakte vlakburen krijgen bij een edit een nieuwe meshrevisie. Een buur die binnenkomt of vertrekt invalideert aangrenzende meshes. Een meshjob werkt op onveranderlijke snapshots en publiceert uitsluitend bij een actuele revisie.

Voxelresidentie is onafhankelijk van meshpublicatie. Een lege mesh kan een geldig, actueel resultaat zijn. Een bestaande mesh kan tijdens een revisie zichtbaar blijven totdat het nieuwe resultaat klaar is. De renderer gebruikt lokale 16³-coördinaten met de absolute XYZ-oorsprong van de sectie en cullt op de individuele sectiegrenzen. Hij hergebruikt de vertexarena en indirecte drawcommando’s.

Binnen de wereld betekent een ontbrekende sectie *onbekend*. Bij meshing blijft de grens naar onbekende data open totdat een bekende buur beschikbaar is. Raycasts in sectiemodus stoppen voordat ze door onbekende data gaan. Buiten de wereldgrenzen is lucht bekend. Het sectievenster heeft voorlopig geen grove dekking buiten het venster. Tijdens snelle beweging kunnen ook binnen het venster tijdelijk gaten of oudere sectieranden zichtbaar zijn. De bestaande quadtree gebruikt nog de verticale semantiek van de legacy-kolommen. Fase 4 voegt volumetrische dekking en overgangen toe. Hills, Flat en Alpine gebruiken standaard dit bestaande kolompad met LOD. Met `--vertical-radius` kunnen ze optioneel zonder grove fallback per sectie streamen.

## Savecontract

De formatversie volgt het generatorcontract. Hills, Flat en Alpine blijven v1 schrijven, ook wanneer de speler voor sectiestreaming kiest. V1 blijft leesbaar met de bestaande kolomoffsets. Laden vertaalt die naar de interne sectieadressen. Een v1-save krijgt op die manier volledige leescompatibiliteit zonder automatische herschrijving naar v2.

Nieuwe sectie-native werelden zoals `vertical` gebruiken v2. Het bestand bevat `schemaVersion: 2`, `world` met seed, generator-ID en -versie, `sectionSize: 16`, `minY`, `maxYExclusive` en `sections`. Per groep `(x, y, z)` volgen `voxels` met `index` en `material`. De lokale index is `(localY * 16 + localZ) * 16 + localX` en loopt van 0 tot 4095. Sectie-Y kan negatief zijn. Materiaal 0 bewaart expliciete lucht. De loader valideert de grenzen, groepsadressen, indices en geregistreerde materialen. Hij verwerpt dubbele groepen en voxels. De opgeslagen grenzen moeten overeenkomen met de geregistreerde generatorversie.

Beide formaten bewaren uitsluitend edits ten opzichte van deterministisch gegenereerde voxels. Ongewijzigde secties worden opnieuw gegenereerd. Het bestaande savepad schrijft en flusht een tijdelijk bestand naast de save voordat het de vorige versie vervangt. Het overzetten van een bestaande wereld naar een andere generator of andere grenzen blijft een aparte migratie.

## Metingen

Gemeten op 30 november 2026 in Release op de RTX 2070 SUPER met driver 621.01, 1920 × 1080, Immediate en GPU-frustumculling. De vaste route `vertical-xyz-v1` (seed 1337) laadt het startvenster, wisselt vier keer het materiaal van een zichtbare platformvoxel aan een verticale sectiegrens en vliegt in drie etappes horizontaal, verticaal en diagonaal terug. Elke etappe duurt drie seconden. Normale en hoge wereld hebben dezelfde data op de route. Het experiment wijzigt de grenzen van [−1024, 3072) naar [−32768, 32768).

| Wereldhoogte en venster | Piek resident | Voxelpayload | Sectie-key/value | Meshpayload | Arenareservering |
| --- | ---: | ---: | ---: | ---: | ---: |
| 4.096 · 7 × 7 × 7, twee runs | 343 | 0,594 MiB | 9,38 KiB | 1,872 MiB | 4 MiB |
| 65.536 · 7 × 7 × 7, twee runs | 343 | 0,594 MiB | 9,38 KiB | 1,872 MiB | 4 MiB |
| 65.536 · 15 × 15 × 11, één run | 2.475 | 1,852 MiB | 67,68 KiB | 3,856 MiB | 8 MiB |

| Wereldhoogte en venster | Vlucht p50 / p95 / p99 / p99,9 (ms) | Gem. CPU / GPU (ms) | Laden / herstel (s) | Resident geworden / gepubliceerd per vluchtseconde | Edit-to-present (ms) |
| --- | --- | --- | --- | --- | --- |
| 4.096 · 7 × 7 × 7 | 0,89 / 1,04–1,05 / 1,15–1,16 / 1,40–1,47 | 0,053 / 0,031–0,032 | 0,62–0,63 / 0,11 | 389 / 1.097–1.100 | 5,12–12,59 |
| 65.536 · 7 × 7 × 7 | 0,89 / 1,02–1,05 / 1,17 / 1,36–1,50 | 0,052–0,054 / 0,031 | 0,59–0,62 / 0,11–0,12 | 389–390 / 1.098 | 5,23–11,62 |
| 65.536 · 15 × 15 × 11 | 0,93 / 1,11 / 1,25 / 2,19 | 0,070 / 0,048 | 2,37 / 1,26 | 1.008 / 1.315 | 5,71–6,73 |

De zestien keer hogere wereld had bij gelijk venster dezelfde gemeten residentiepiek en dezelfde payloads voor voxels, sectiemetadata en meshes. De grotere venstermeting bereikte de verwachte grens van 2.475 secties en twaalf jobs. Sectie-key/value telt alleen de payload van residente dictionary-sleutels en -waarden. Arrayheaders, interne dictionarystructuren, gereserveerde capaciteit en tijdelijke workersnapshots vallen buiten dit getal. De arenagrootte is apart gemeten als gereserveerde buffercapaciteit.

Publicaties per seconde tellen ook remeshes en geldige lege resultaten. De CPU-tijd omvat streamingupdates, mesh-uploads, command recording en submit. De GPU-tijd komt uit Vulkan-timestamps. Edit-to-present loopt tot een geslaagde presentaanroep met de ingediende, gecontroleerde sectiemesh. Monitorlatentie valt buiten die meetgrens. Iedere run bevat vier edits.

De bestaande Hills- en Alpine-routes draaiden afzonderlijk met hun standaard kolompad en quadtree-LOD op 3440 × 1420 en 7 × 7 detailkolommen. Hun vlucht-p99 was 2,63 en 2,48 ms. De verschillende camera’s, LOD-paden en resolutie maken deze cijfers afzonderlijke regressiereferenties.

## Verificatie

De Release-build slaagde zonder waarschuwingen. `--vertical-smoke`, `--section-smoke`, `--save-smoke`, `--planner-smoke` en `--alpine-smoke` slaagden. De verticale smoketest vergelijkt ook gegenereerde Hills- en Alpine-secties met hun legacy-kolommen en controleert meshbytes voor dezelfde sectie na unload/reload. Een geautomatiseerde start en normale afsluiting van de demo bevestigde dat `vertical` v2 aanmaakt en opnieuw opent en Hills in sectiemodus een v1-save schrijft.

De aparte Vulkan-verificatierun controleerde 1.141.749 kandidaatcommando’s en één vertexarenakopie. Die run, `--smoke`, `--stream-smoke` en `--vulkan-lifetime-smoke` draaiden met de Khronos-laag 1.4.369 en impliciete lagen uit. De loader bevestigde de actieve laag en de logs bevatten nul validatiefouten en -waarschuwingen. De uitvoer staat in `artifacts/benchmarks/vertical-validation-20261130T213933/` en de aparte benchmarkmetingen in `vertical-verify-7-5-20261130T203948516Z`.

### Reproduceren

~~~powershell
dotnet build -c Release
dotnet exec bin/Release/net10.0/Voxelith.dll --vertical-smoke
dotnet exec bin/Release/net10.0/Voxelith.dll --vertical-benchmark
dotnet exec bin/Release/net10.0/Voxelith.dll --vertical-benchmark tall
dotnet exec bin/Release/net10.0/Voxelith.dll --vertical-benchmark tall --detail-radius 7 --vertical-radius 5
dotnet exec bin/Release/net10.0/Voxelith.dll --vertical-benchmark verify --detail-radius 7 --vertical-radius 5
~~~

De volgende mappen onder `artifacts/benchmarks/` bevatten de ruwe meetgegevens. Elke verticale run bevat `frames.csv` en `summary.json`.

- `vertical-standard-3-3-20261130T203432350Z` en `vertical-standard-3-3-20261130T203522762Z`
- `vertical-tall-3-3-20261130T203534628Z` en `vertical-tall-3-3-20261130T203546429Z`
- `vertical-tall-7-5-20261130T203601147Z`
- `profiler-capture-uncapped-7x7-gpu-study-batched-20261130T203610846Z` en `alpine-capture-uncapped-7x7-gpu-study-batched-20261130T203620820Z`
