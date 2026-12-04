# Bewegende zonneschaduwen op Alpine · 4 december 2026

Bjorn zag tijdens de acceptatie van `025c2f5` golven over individuele voxelranden terwijl de grote schaduw de zon correct volgde. Op een stilstaande, volledig geladen Alpine-scène reproduceert de oorspronkelijke shader dit gedrag. Het interactieve profiel gebruikt nu **twee D32-kaarten van 1024², gewogen 2 × 2 PCF en 128 voxels schaduwafstand**. De atlas groeit van 2 naar 8 MiB. Bjorn heeft dit profiel in checkpoint `1f43194` op Alpine getest. De golven waren zwakker, maar het terrein zag er bij bewegende zon nog uit alsof het door hitte vervormde. De handmatige acceptatie van dit profiel is niet geslaagd. [Vervolgmeting van samenhangende golven en voxelranden](../2026-12-04-zonschaduw-voxelranden/README.md)

[Bewegende vergelijking op ware pixelschaal, links 512² nearest en rechts 1024² PCF2](alpine-rand.mp4) · [Temporele resultaten per cascadegebied](kwaliteit.csv) · [Helderheid in het uiteindelijke ultrawidebeeld](ultrawide.csv) · [Raam en contactschaduwen](raam.csv)

## Wat beweegt er?

De camera staat op (42, 76, 79), kijkt naar het terrein bij (28, 53) in XZ en blijft na het laden staan. Seed 1337, volumetrische LOD tot 2.048 × 512 voxels, detailradius 3 op beide assen. De klok begint om 08.00 uur. Elke bewegende reeks beslaat twee seconden in 121 beelden bij 60 vaste stappen per seconde. Een dag duurt 120 seconden op snelheid 1×. De pauzeproef omvat 12 beelden. Bij uitgeschakelde schaduwen beweegt de zon 24 beelden lang door.

De 640 × 360-beeldtest leest de zichtbaarheid uit de productieshader. Uit het werkelijke dieptebeeld komen 3.402 vaste, naar de zon gekeerde ontvangers. Een onafhankelijke DDA-straal door de gepubliceerde LOD-geometrie bepaalt per ontvanger en tijdstip of direct zonlicht wordt afgedekt. Bij gelijke opeenvolgende DDA-uitkomst meten we de verandering in lineaire zichtbaarheid. Bij een veranderde uitkomst registreren we de bewegende rand apart. Onbekende stralen worden geteld en uitgesloten. Alle gemeten stralen op deze route hadden een bekende uitkomst.

| Tijdsfactor | Beeldparen met een echte randpassage | Sprongen > 50 procentpunt op stabiele stralen, oud | Nieuw |
| --- | ---: | ---: | ---: |
| 0,25× | 85 | 1.808 | 516 |
| 1× | 328 | 6.187 | 1.596 |
| 4× | 876 | 12.737 | 1.763 |

Bij 1× hadden 407.912 beeldparen dezelfde DDA-uitkomst. De RMS-stap in zichtbaarheid daalde van 0,1222 naar 0,0590 op een schaal van 0 tot 1. Bij een echte passage bedroeg de gemiddelde absolute stap 0,280 en 0,378. De gesloten referentiemuur, de DDA en het opnieuw openen van het hutraam controleren dat een stabieler beeld ook werkelijk op een bewegende lichtgrens reageert.

- **Schaduwraster.** De lichtbasis roteert bij een stilstaande camera. In de oorspronkelijke 512²-run versprong de gesnapte XY-projectie bij 1× in 46 van 120 stappen voor de binnenste cascade en in 22 voor de buitenste. De vaste referentiepunten wisselden respectievelijk 59 en 32 keer van texel. Eén binaire dieptevergelijking kan daarbij in één frame van volledig licht naar volledig donker gaan. Bij de ontvangers die minstens één keer de halflichtgrens kruisten, was de p95 29 kruisingen in twee seconden. Er is geen vaste frequentie van vijf hertz voor de hele scène.
- **Cascadeovergang.** 1.460 ontvangers lagen in de binnenste cascade, 387 in de mengband en 1.555 in de buitenste cascade. Hun afstand tot de camera en hun menggewicht bleven gelijk. De oorspronkelijke sprongen traden in alle drie de gebieden op. De CSV per frame bevat de lichtbasis, gesnapte projectie, ontvangerpositie, texelcoördinaten en cachetellingen.
- **Zelfschaduw en precisie.** Op Flat zijn 3.629 horizontale ontvangers binnen 40 voxels gemeten op een vlak zonder bovenliggende occluders. Alle zes profielen gaven op ieder gemeten frame volledige zichtbaarheid. Bij gepauzeerde zon veranderde op Alpine geen enkele gemeten zichtbaarheid. Met schaduwen uit bleef deze exact één. Dit lokaliseert het gemelde verschijnsel bij de bewegende schaduwrasterisatie op deze coördinaten. Precisie van de terreinprojectie ver van de oorsprong blijft een afzonderlijke beperking.

## Filter en dieptevergelijking

`nearest` kiest één texel. `pcf2` interpoleert vier binaire vergelijkingen bilineair. `pcf3` weegt negen vergelijkingen met een scheidbare kwadratische B-spline. Elke variant begrenst de integer texelcoördinaat in X en Y **binnen de huidige cascade** voordat de atlasoffset wordt opgeteld. De verschuiving voor de receiver-plane-correctie wordt berekend aan de hand van precies dat begrensde texelcentrum. Zo vertegenwoordigen opgeslagen diepte en ontvangervlak hetzelfde punt. Het teken van de bestaande correctie klopte. De tolerantie blijft 0,003 voxel in de richting van de vlaknormaal.

Alleen de directe bijdrage van de zon gebruikt het resultaat. De filters delen de bestaande schaduwprojectie, casters, cache en atlaslayout. Bij een bewegende, bijdragende zon worden beide kaarten bijgewerkt. Bij stilstaande zon leveren ze cachehits. De camera, geometrie en uploads bleven tijdens de temporele meetreeksen stabiel.

## Helderheid en kosten op 3440 × 1420

De ultrawideopname gebruikt de uiteindelijke terrainshader met textures, AO, 32 geselecteerde puntlichten en één puntlichtschaduw. De lampen staan stil om de zon afzonderlijk te meten. Voor elk van de 121 beelden is op dezelfde wereldtijd een tweede beeld met alleen de zonneschaduw uit opgenomen. Het verschil in lineaire RGB-luminantie is het gemeten schaduwsignaal. Op 1.220 vaste ontvangers leverde de DDA 146.278 stabiele paren en 122 echte randpassages.

De kolom *terugloop* telt per periode met gelijke DDA-uitkomst alle absolute helderheidsstappen op en trekt de netto begin-eindverandering af. Een monotone verandering draagt nul bij. Dit maakt zichtbaar wanneer een filter grote sprongen opdeelt in kleinere, maar de helderheid nog steeds herhaaldelijk op en neer gaat.

| Resolutie en filter | Harde sprongen in zichtbaarheidsproef bij 1× | RMS-stap in het belichte beeld | Terugloop per 1.000 stabiele beeldparen | GPU ms, middag, tweede meetronde |
| --- | ---: | ---: | ---: | ---: |
| 512² nearest | 6.187 | 0,02810 | 2,92 | 3,972 |
| 512² PCF2 | 2.364 | 0,01607 | 3,10 | 4,061 |
| 512² PCF3 | 1.905 | 0,01462 | 3,18 | 4,095 |
| 1024² nearest | 3.726 | 0,02169 | 1,95 | 3,978 |
| **1024² PCF2** | **1.596** | **0,01273** | **2,06** | **4,117** |
| 1024² PCF3 | 1.313 | 0,01147 | 2,12 | 4,228 |

De twee 512²-filters temperen afzonderlijke sprongen, maar verhogen de opgetelde helderheidsterugloop op deze opname. Alleen de resolutie verhogen laat nog 49 sprongen van meer dan 0,5 in de uiteindelijke lineaire luminantie over. Met 1024² PCF2 waren dat er nul, tegenover 67 met het oorspronkelijke profiel. De RMS-stap daalt 55% en de terugloop 29%. De negen taps van PCF3 geven nog iets kleinere afzonderlijke stappen en een iets hogere terugloop. Daarom gebruiken we vier taps. Subtexelranden houden een eindige filterbreedte en kunnen bij beweging nog variëren.

De GPU-timing is afzonderlijk van beeldreadback en validatie uitgevoerd op een RTX 2070 SUPER, driver 621.01. De gewone Alpine-route gebruikt dezelfde textures, AO en 32 lampen, met één bewegende puntlichtschaduw tijdens de tijdfasen. Elke meetronde bevat 128 frames per routefase. De tweede ronde doorliep de zes profielen in omgekeerde volgorde. Het eerste oorspronkelijke middaggemiddelde lag op 6,456 ms en bij herhaling op 3,972 ms. Beide rondes staan in de ruwe tabel. [GPU-tijd, CPU-tijd, atlasbytes en frametijdpercentielen](timing.csv)

Een aanvullende A/B/B/A-vergelijking gebruikte vooraf één volledige opwarmroute. Over 256 middagframes per profiel ging de gemiddelde GPU-tijd van **3,958 naar 4,065 ms** (+0,107 ms). Het zonnedieptewerk bedroeg 0,995 en 1,029 ms, CPU-tijd 0,248 en 0,231 ms. De totale frametijd ging bij p95 van 8,45 naar 8,67 ms en bij p99 van 9,16 naar 9,04 ms. Met stilstaande zon waren de kaarten cachehits en bedroeg de GPU-tijd 2,762 en 2,938 ms. De herhalingen zijn bedoeld om de orde van grootte op deze GPU te meten. [Gepaarde meting in beide volgordes](gepaard.csv)

## Geometrische controles

Het open raam verlichtte met het gekozen profiel 56 van 57 vooraf vastgelegde vloerontvangers. Na sluiten waren alle 25.102 gecontroleerde ontvangers donker en kwam het volledige beeld van 640 × 360 pixels byte voor byte overeen met het beeld met alleen omgevingslicht en emissie. Na heropenen keerde het oorspronkelijke beeld byte voor byte terug. De 931 gecontroleerde contactmonsters in elk van deze drie opnamen kregen exact de ambientkleur. Nacht, emissie, het puntlicht en de bestaande schaduwcache blijven afzonderlijk getest.

Aan de rand van de open lichtvlek lagen vier geometrisch afgedekte meetpunten boven de historische helderheidsdrempel, tegenover 31 met het oude profiel. Er waren 15 te donker geclassificeerde punten tegenover tien. Bij strijklicht tijdens zonsopkomst lag één van 49 contactpunten boven halflicht. De centrale straal schampt een boom op het grondvlak. Van 64 subpixelstralen door dezelfde pixel bereiken er 28 de zon. PCF geeft daar 53% licht tegen een referentiedekking van 44%. Deze afwijking aan een silhouetrand is apart gehouden van licht door een gesloten muur. Bij zonsondergang bleven 40 van 4.087 door occluders buiten beeld afgedekte punten boven de historische drempel, evenveel als op het oorspronkelijke profiel.

## Regressies en validatie

Release, AoPilot en QualityPilot bouwden zonder waarschuwingen. De achttien CPU-smoketests en de afzonderlijke QualityPilot-volumecontrole slaagden. Bij de 52 bestaande Vulkan-regressies bleven de puntlichtschaduw, geometrie, culling en cachecontroles groen. Het expliciete nearest-profiel leverde dezelfde hut- en Alpine-referentiebeelden als de gearchiveerde proef, inclusief de vergelijking van 229.959 terreinpixels buiten het kruisvizier.

De zes filterprofielen doorliepen de vlakke controle, de temporele Alpine-test en de raamproef onder synchronisatievalidatie. In het nieuwe interactieve profiel gaven CPU- en GPU-culling op Alpine en Vertical dezelfde zeven beelden per wereld. Ook het gewone startcommando, de profielweergave en de toetsen P, Y en H zijn met een afzonderlijke testsave gecontroleerd. De logcontrole verifieerde de geladen Khronos-laag op instance en device en vond nul VUID's, synchronisatiegevaren, validatiefouten of validatiewaarschuwingen.

## Reproductie

~~~powershell
dotnet build -c Release
python -B Benchmarks/run_sun_filters.py artifacts/benchmarks/sun-filter quality
python -B Benchmarks/run_sun_filters.py artifacts/benchmarks/sun-filter native-images
python -B Benchmarks/run_sun_filters.py artifacts/benchmarks/sun-filter timing
python -B Benchmarks/run_sun_filters.py artifacts/benchmarks/sun-filter/paired paired
~~~

De modus `verify` van dezelfde runner gebruikt de Khronos-laag en synchronisatievalidatie. De instellingen en oorspronkelijke regressiecommando’s staan in het [verslag van de wereldzon](../2026-12-04-wereldzon/README.md). De visualisatieproef bewaart onbewerkte RGBA-uitsneden van 384 × 216 op 60 fps. De getalsmatige vergelijking gebruikt de oorspronkelijke framebufferwaarden. [Projectietraces, ruwe metingen en validatiecontrole](metingen.zip)

### Handmatige acceptatie

~~~powershell
dotnet run -c Release -- --world saves/alpine-zon.json --generator alpine --sun --hour 8 --day-seconds 120 --time-rate 1 --time-paused --sun-size 1024 --sun-filter pcf2 --ao on --textures on --point-shadows --light-budget 32 --lod-horizontal 2048 --lod-vertical 512
~~~

Kijk naar de kleine schaduwen langs een getrapte berghelling en wacht tot het terrein is geladen. Houd de camera stil. **P** start en pauzeert de zon. **Y** wisselt alleen zonneschaduwen. **−** en **=** halveren en verdubbelen de tijdsfactor. Start voor de vergelijking op dezelfde positie opnieuw met `--sun-size 512 --sun-filter nearest`. De wereldtijd en lichtinstellingen gelden per sessie.
