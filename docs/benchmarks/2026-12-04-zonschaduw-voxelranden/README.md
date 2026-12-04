# Bewegende schaduwen aan voxelranden op Alpine

Bjorn testte `1f43194` op Alpine. Het 2×2-PCF-profiel maakte de afzonderlijke sprongen kleiner. Rijen blokken lichtten bij bewegende zon nog steeds achtereenvolgens op, wat de indruk gaf van hittegolven. Daarmee is de handmatige acceptatie van dat profiel afgerond met een onvoldoende. De nieuwe opvraag heet `--sun-filter voxel` en is de standaard in een gewone wereld met `--sun`. Op 4 december 2026 heeft Bjorn dit voxelprofiel in checkpoint `9a6752e` handmatig geaccepteerd op Alpine. Het golvende patroon over de blokken was verdwenen. Alleen aan de buitenrand van de grote schaduw die met de zon meebeweegt, zag hij nog een lichte trilling.

[Vergelijkingsvideo op ware pixelschaal, links 1f43194 en rechts het voxelprofiel](alpine-vergelijking.mp4) · [Meetwaarden per beeldgebied](beeldvakken.csv) · [Eerdere PCF-proef](../2026-12-04-zonschaduwranden/README.md)

## Oorzaak en correctie

De schaduwkaart bevat de diepte van een oppervlak dat de zon vanaf het centrum van een texel ziet. Langs een blokrand kan die straal een blok raken waar de straal vanaf de zichtbare terreinpixel langs gaat. Bij een roterende projectie gebeurt dat op opeenvolgende blokken in eenzelfde richting. PCF middelt de binaire antwoorden van naburige texels. De dieptecorrectie per texel houdt een vlakke ontvanger correct verlicht, maar kan aan een silhouet niet beslissen of de straal van die ontvanger het naburige blok raakt.

Het voxelprofiel gebruikt de bestaande D32-atlas. Voor een potentieel blokkerende diepte reconstrueert de shader het rasterpunt in het coördinatenstelsel van de camera met een gehele oorsprong. Het kader bestaat uit de twee projectieassen, texelafstand en diepte langs de zonrichting. Een kleine verschuiving het oppervlak in identificeert de eenheidsvoxel aan de binnenkant van het getroffen vlak. De shader toetst de voorwaartse zonnestraal vanaf de ontvanger tegen die kubus. De toets gebruikt scheidende assen en vereist geen deling door richtingscomponenten. Ook grove gepubliceerde, kubische LOD-cellen hebben vlakgrenzen op dit gehele rooster.

Eerst worden de vier omliggende texels onderzocht. Een bevestigd blok geeft meteen schaduw. Vier vrije dieptetests geven licht, vier afgedekte dieptetests houden de dekking gesloten. Bij gemengde antwoorden zonder bevestigd blok controleert de shader maximaal vijf extra texels. Alle opvragen blijven binnen hun eigen atlascel, ook in een cascadetransitie. De zon beweegt continu. Er is geen beeldhistorie of tijdvertraging. Alleen de directe bijdrage van de zon gebruikt deze opvraag.

**Grens van de methode.** De reconstructie kent uitsluitend de eerst geraakte, gepubliceerde terreingeometrie in de bemonsterde texels. Een occluder kan tussen de samples vallen. Een echte rand kan iets scherper over een pixel bewegen. Bij een schaduwtexel breder dan één wereldvoxel kiest die cascade het bestaande PCF2-pad. Op de uiterste instelling van één kaart van 256² over 256 voxels gaf een proef zonder deze begrenzing op Alpine meer foutief verlichte ontvangers (1.753 tegenover 733 over zes opnamen). Met de begrenzing komen alle opgenomen beelden in dat profiel exact overeen met PCF2. Het interactieve profiel van twee kaarten van 1024² over 128 voxels blijft in beide cascades ruim onder de grens. De atlas gebruikt nog steeds 8 MiB en de dieptepass, casterselectie, cache en terreinmeshes zijn behouden.

## Groepsgewijze helderheidswisselingen

De camera staat stil op volledig geladen Alpine-terrein, seed 1337. De test rendert 121 tijdstippen bij 60 vaste stappen per seconde. Voor elk gekleurd beeld wordt op dezelfde wereldtijd een tweede beeld met alleen zonneschaduw uit gerenderd. Het gemeten signaal is het verschil in lineaire displayluminantie. De camera, textures, AO, 32 puntlichten en de ene puntlichtschaduw blijven gelijk. Het beeld is 3440 × 1420. De volledige ochtenduitsnede van de PCF2-referentie is voor alle 121 frames bytegelijk aan de opname uit de vorige acceptatieronde.

In twee vooraf vastgelegde uitsneden van 384 × 216 op rots en gras nemen we om de vier pixels een ontvangstpunt. Een DDA-straal door de gepubliceerde voxelgeometrie bepaalt voor ieder tijdstip of het punt fysiek zonlicht ontvangt. Alleen punten met een bekende, gedurende de hele opname gelijke uitkomst tellen mee voor de vakken. Zo blijft de groep ontvangers constant. Hun getekende helderheidsstappen worden eerst mét teken gemiddeld binnen een vak van 16 × 16 of 32 × 32 pixels. Tegenovergestelde veranderingen heffen elkaar op. Een gemeenschappelijke oplichting blijft meetbaar. De terugloopmaat trekt per vak de netto eindverandering af van de totale variatie.

| 16 × 16 beeldvakken | Vakken | Stappen boven 1 procentpunt, PCF2 → voxel | p99-stap in procentpunten, PCF2 → voxel |
| --- | ---: | ---: | ---: |
| Rots, 08.00 uur | 258 | 1.916 → 36 | 2,491 → 0,028 |
| Gras, 08.00 uur | 300 | 1.126 → 0 | 1,719 → 0 |
| Rots, 15.00 uur | 117 | 49 → 0 | 0,252 → 0,090 |
| Gras, 15.00 uur | 53 | 0 → 0 | 0,106 → 0,106 |

De helderheidsterugloop op de ochtendrots daalde 97,5%. Voor vakken van 32 × 32 daalde die daar 97,8%. In de middag had het gras al weinig terugloop. Daar waren slechts twee voldoende gevulde 32 × 32-vakken. De 16 × 16-meting omvatte 53 vakken. De **grootste incidentele ochtendstap** op de rots steeg van 6,32 naar 9,68 procentpunt. De verbetering zit in het verdwijnen van veel samenhangende, herhaalde wisselingen. Een zeldzame lokale sprong blijft mogelijk. [Alle vakgroottes, maxima en aantallen](beeldvakken.csv)

## Geometrische correctheid

Bij normale zonsnelheid hielden 407.912 opeenvolgende receiverparen in de zichtbaarheidsproef dezelfde DDA-uitkomst. Daar daalden sprongen groter dan een halve zichtbaarheid van **1.596 naar 63**. Foutief als verlicht geclassificeerde monsters daalden van 425 naar 59, foutief donkere monsters van 2.727 naar 37. De DDA vond in beide runs 328 echte randpassages. De gemiddelde gemeten zichtbaarheidsstap bij zo'n passage steeg van 0,378 naar 0,912. Dat past bij een geometrische rand die de zon blijft volgen. De langzame (0,25×) en snelle (4×) routes en de controles met pauze en schaduwen uit zitten in dezelfde regressie. De vlakke onbedekte ontvangers op Flat bleven volledig verlicht.

In de hut kregen **57 van 57** ontvangers licht door het open raam, nul na sluiten en opnieuw 57 na heropenen. Het hele beeld van de gesloten hut kwam byte voor byte overeen met ambient en emissie. In de drie raamopnamen waren er geen fouten tegen de centrale referentiestralen op de gecontroleerde ontvangers. Bij zonsopkomst bleven negen foutief verlichte en één foutief donkere ontvanger over. Bij zonsondergang bleven vijf foutief verlichte ontvangers over, alle vijf met een occluder buiten beeld. De proef controleert de uiteindelijke volumetrische LOD-geometrie.

## GPU-kosten

De gewone Alpine-sessie draaide op de RTX 2070 SUPER (driver 621.01), 3440 × 1420, met textures, AO, 32 geselecteerde lampen, één puntlichtschaduw en 2.048 × 512 voxels LOD-afstand. Na één volledige opwarmroute wisselden PCF2 en voxel in A/B/B/A-volgorde. Elke tabelwaarde combineert 256 frames per profiel en fase. De beeldreadbacks en Vulkan-validatie draaiden afzonderlijk van deze meting. [Tijdmetingen per herhaling](timing.csv)

| Route | GPU PCF2 → voxel, ms | Frametime p95, ms | Frametime p99, ms |
| --- | ---: | ---: | ---: |
| Stilstaande camera en zon | 2,873 → 3,259 | 6,927 → 7,467 | 7,190 → 7,755 |
| Bewegende middagzon | 3,966 → 4,605 | 8,485 → 9,346 | 8,709 → 9,912 |
| Dag-nachtcyclus | 3,315 → 3,646 | 8,156 → 8,879 | 8,568 → 9,646 |
| Vlucht | 3,615 → 4,056 | 8,307 → 8,847 | 8,967 → 9,951 |

Bij de bewegende middagzon kost de correctie gemiddeld 0,639 ms GPU-tijd. De zonnedieptepass zelf ging van 1,003 naar 1,010 ms. De CPU-tijd ging van 0,229 naar 0,246 ms. Bij stilstaande zon kwamen beide kaarten uit de cache. De actieve terreinmeshes waren in alle vier runs 9.156.768 bytes bij terugkeer op de startpositie. De statische, tijd- en lampfasen controleerden dat de lichtwijzigingen geen extra terreinmeshing of uploads veroorzaakten. PCF2 blijft beschikbaar als goedkoper profiel.

## Regressies

Release, AoPilot en QualityPilot bouwden zonder waarschuwingen. De achttien CPU-smoketests en de QualityPilot-volumetest slaagden. CPU- en GPU-culling leverden op Alpine en Vertical met de voxelopvraag dezelfde zeven controlebeelden per wereld. In de historische zonnedemo bleven de opnamen exact gelijk aan de gearchiveerde build, inclusief de vergelijking van 229.959 terreinpixels buiten het kruisvizier. Het gewone demovenster meldde het nieuwe standaardprofiel en reageerde op P, Y en H. De 56 Vulkan-validatielogs met geladen instance- en devicelaag bevatten geen validatiefouten, waarschuwingen of synchronisatiegevaren.

## Opnieuw uitvoeren

~~~powershell
dotnet build -c Release
python -B Benchmarks/run_sun_waves.py artifacts/benchmarks/sun-wave/images wave
python -B Benchmarks/run_sun_waves.py artifacts/benchmarks/sun-wave/timing timing
~~~

De modi `verify` en `coverage` gebruiken [de bestaande Vulkan-validatie-instellingen](../2026-12-04-wereldzon/README.md). Ze controleren onder meer de geometrische referentiestralen, de hut, Flat, de twee cullingpaden op Alpine en Vertical, edits, kaartcache en één of vier cascades bij grotere texels. [Ruwe meetgegevens en validatiebewijzen](metingen.zip)

### Handmatige test

~~~powershell
dotnet run -c Release -- --world saves/alpine-zon.json --generator alpine --sun --hour 8 --day-seconds 120 --time-paused --sun-size 1024 --sun-filter voxel --ao on --textures on --point-shadows --light-budget 32 --lod-horizontal 2048 --lod-vertical 512
~~~

Zoek dezelfde getrapte helling als bij je vorige playtest en wacht tot het terrein is geladen. Houd de camera stil en druk op **P**. Met **Y** kun je de zonneschaduw apart uitschakelen. De titel toont bij actieve schaduwen `2x1024/128 Voxel`. Het oude startcommando met expliciet `--sun-filter pcf2` selecteert nog altijd het vorige profiel.
