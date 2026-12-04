# Zonlicht en dag-nachtcyclus · 4 december 2026

**Voor de visuele beoordeling adviseren we twee kaarten van 512 × 512 over 128 voxels.** De hut liet bij een open luik op 56 van 57 vooraf bepaalde vloerposities directe ochtendzon door. Bij een gesloten luik bleven alle 25.102 gecontroleerde binnenoppervlakken in de directe schaduw. Op Alpine voegde dit profiel bij een bewegende middagzon op ultrawide 0,68 ms GPU-tijd toe aan richtingslicht zonder schaduw. De proef is bereikbaar via `--sun-demo`. Bjorn heeft de technische resultaten en zijn handmatige playtest van de zonlichtproef in checkpoint `87e9c24` geaccepteerd. De latere luikcorrectie voor de bediening staat in `b242bba`. [Technisch ontwerp](../../zonlichtproef.md)

![Hut met bomen en hoog obstakel bij dageraad, middag, avond en middernacht, van linksboven naar rechtsonder](dagcyclus.png)

## Beeldkwaliteit

Voor elk profiel hebben we de kleur en de diepte van hetzelfde Vulkan-beeld opgenomen, met directe zon en schaduw, met alleen directe zon bovenop de ambientterm en met alleen de ambientterm. Een onafhankelijke DDA volgde vanaf zichtbare ontvangers een straal van 704 voxels naar de zon door de **gepubliceerde** LOD-geometrie. De proef samplet elke derde pixel per as, controleert de normaal en vereist minstens acht kleurcodes directe bijdrage in het rode kanaal. Een ontvanger telt als verlicht wanneer minstens de helft van die bijdrage overblijft. Dit is een classificatie van occlusie. Subtiele helderheidsverschillen binnen dezelfde klasse tellen niet mee.

De tabel telt vier verschillende belichte opnamen per scène, om 08.00 uur, kort na zonsopkomst, rond de middag en kort voor zonsondergang. De gesloten en herstelde opname zijn afzonderlijke editcontroles. De **vaste meetafstand** van 230,4 voxels houdt voor elke kaartafstand dezelfde 88.114 ontvangers in de hutscène en 69.019 op Alpine. Daardoor telt ook de verlichting mee die verloren gaat door het begrenzen van de schaduwafstand. Alle referentiestralen voor deze tabel konden worden beoordeeld. Bij de beelden wordt één gepubliceerde selectie vastgehouden voor de cameravergelijking. De timingvlucht streamt tijdens het bewegen. [Kwaliteitsmetingen per beeld](quality.csv)

| Kaarten × resolutie | Afstand in voxels | Fout geclassificeerd hut | Fout geclassificeerd Alpine | D32-atlas | GPU Alpine, bewegende middagzon, 3440 × 1420 |
| --- | ---: | ---: | ---: | ---: | ---: |
| 1 × 512² | 128 | 1.155 | 4.415 | 1 MiB | 1,195 ms |
| 2 × 512² | 128 | 795 | 3.482 | 2 MiB | 1,258 ms |
| 3 × 512² | 128 | 581 | 3.482 | 3 MiB | 1,258 ms |
| 4 × 512² | 128 | 556 | 3.482 | 4 MiB | 1,292 ms |
| 2 × 256² | 128 | 1.232 | 4.891 | 0,5 MiB | 1,245 ms |
| 2 × 1024² | 128 | 477 | 2.748 | 8 MiB | 1,349 ms |
| 2 × 512² | 64 | 1.177 | 30.488 | 2 MiB | 1,010 ms |
| 2 × 512² | 256 | 934 | 2.248 | 2 MiB | 1,686 ms |

De derde cascade hielp vooral dichtbij in de hut. De vierde leverde daar nog 25 correct geclassificeerde ontvangers op. Op Alpine gaven de twee extra binnenkaarten vanaf deze cameraposities dezelfde classificatie. 1024² is een zinvolle kwaliteitsvariant voor smalle schaduwranden en nabije oppervlakken. Op Alpine gaf een afstand van 256 de beste totale dekking. Daarbij steeg het aantal fouten binnen de hut en viel in de gerichte raamproef nog op 30 van de 57 vloerposities zon. Een enkele harde schaduwafstand voor beide scènes heeft dus een meetbare prijs.

### Raam, strijklicht en hemel

De drie beelden hieronder tonen de open ochtendzon, dezelfde vloer na het sluiten van het luik en het interieur bij nacht met een puntlicht en een emissieve voxel. Met twee kaarten van 512² herstelde de edit na het heropenen het oorspronkelijke RGBA-beeld byte voor byte. Om middernacht leverde het wisselen van de zonneschaduw identieke pixels op. De emissieve voxel en de extra puntlichtbijdrage zijn apart gecontroleerd.

![Hetzelfde interieur met open raam, gesloten raam en nachtelijke puntlamp](raam.png)

Binnen 90% van de gekozen 128-voxelafstand telde Alpine 73 lichtlekken en 1.215 onterecht donkere samples op 64.833 gecontroleerde ontvangers. In de hutscène waren dat 260 en 269 op 86.397. Onderstaande uitsplitsing gebruikt overlappende deelverzamelingen. De contact- en afstandscategorieën meten lekkend licht op een verwachte schaduw. De cascadeband en het strijklicht tellen fouten in beide richtingen. De grondwaarheid houdt rekening met de werkelijke gepubliceerde trappen en silhouetten.

| Deelverzameling | Hut, fouten / ontvangers | Alpine, fouten / ontvangers |
| --- | ---: | ---: |
| Caster buiten camerafrustum | 71 / 29.126 | 34 / 15.580 |
| Caster minstens 16 voxels van ontvanger | 168 / 12.607 | 21 / 17.520 |
| Contact binnen 1,5 voxel | 0 / 993 | 17 / 4.607 |
| Strijklicht, normaal · zon < 0,25 | 432 / 39.550 | 400 / 27.227 |
| Overlap tussen binnen- en buitencascade | 7 / 1.098 | 197 / 7.580 |

De atlas bemonstert harde schaduwen. De normale-correctie beperkt zelfschaduw op een vlak, terwijl een dun obstakel of een rand nog verkeerd kan worden bemonsterd. De categorie onterecht donker omvat zowel verkeerde randdekking als mogelijke zelfschaduw. De meting kan die oorzaken niet per pixel onderscheiden. Bij lage zon kunnen hoge obstakels buiten de begrensde casterzone hun schaduw verliezen. Ongepubliceerd terrein heeft hetzelfde effect. De ambientterm houdt het interieur leesbaar en wordt lokaal door AO verzwakt. Hemellicht dat door afzonderlijke ramen indirect een kamer verlicht zou expliciete lichttransportinformatie vragen.

Op Alpine daalde de gemiddelde blauwe framebufferwaarde van 227 naar 42 op 15.034 hemelmonsters. Op 5.316 terreinmonsters verder dan 320 voxels daalde die waarde van 111,55 naar 19,79. Beide beelden gebruiken dezelfde camera, dezelfde geometrie en dezelfde textures. De waarden zijn uitgelezen 8-bit kleurcodes.

![Alpine vanaf dezelfde positie, middag links en middernacht rechts](alpine.png)

## Kosten op de RTX 2070 SUPER

Driver 621.01, Release, textures aan, GPU-frustumculling, incrementele planner met volledige publicatie. Horizontale en verticale LOD-afstanden waren 2.048 en 512 voxels, met een detailvenster van 7³ secties vóór begrenzing aan de wereldrand. Per configuratie is één route in een nieuw proces gemeten. Na opwarming heeft elke fase 128 frames. De vijf fasen zijn stilstand om 08.00 uur, opkomst, middag, ondergang en een snelle vlucht met richtingswissels. Op de vlucht blijft de zon stilstaan. Daarna volgen plaatsen en verwijderen van één voxel en wachten op gepubliceerde geometrie met actuele kaarten. Timing liep zonder validatielaag en zonder AO. De apart gevalideerde beeldproeven en combinatievluchten gebruikten AO. De 44 runs bevatten 28.160 gemeten frames. Kleine verschillen tussen aangrenzende profielen vallen binnen de onzekerheid van één run. [Alle fasen, tellerwaarden en frametijdpercentielen](timing.csv)

**Gemiddelde GPU-frametijd bij veranderende middagzon**, zonder puntlichten, in ms. De referentie gebruikt de bestaande terreinrenderer. De kaarten hebben 512² texels en een buitenstraal van 128 voxels.

| Scène en resolutie | Referentie | Direct | 1 kaart | 2 kaarten | 3 kaarten | 4 kaarten |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| Hut · 1920 × 1080 | 0,136 | 0,149 | 0,194 | 0,197 | 0,203 | 0,206 |
| Hut · 3440 × 1420 | 0,294 | 0,323 | 0,403 | 0,412 | 0,422 | 0,427 |
| Alpine · 1920 × 1080 | 0,260 | 0,275 | 0,740 | 0,834 | 0,826 | 0,834 |
| Alpine · 3440 × 1420 | 0,546 | 0,575 | 1,195 | 1,258 | 1,258 | 1,292 |

Bij stilstand hergebruikte het tweekaartprofiel op beide scènes en resoluties 256 van 256 kaarten. Het deed nul dieptedraws. Op Alpine ultrawide kostte het hele frame dan 0,724 ms GPU, tegenover 0,581 ms voor direct zonlicht. Een zuivere cameradraai hield alle cascades geldig. Bij bewegende middagzon waren alle 256 kaarten toe aan vervanging. Op Alpine kostte de dieptepass dan 0,498 ms GPU, met gemiddeld 356 dieptedraws en 394.900 vertices per frame. Voor de CPU bedroegen selectie en commandoregistratie 0,017 en 0,060 ms. CPU voor voorbereiding, upload en indiening samen bedroeg 0,164 ms. Het grootste vermijdbare werk bij een draaiende zon zit op deze route in de dieptepass.

**Snelle vlucht op 3440 × 1420**, twee kaarten van 512² over 128 voxels, zonder puntlichten. De percentielen meten de werkelijke intervallen tussen rendercallbacks, inclusief presentatie en wachten. GPU en CPU meten afzonderlijke delen van het frame.

| Scène | GPU | CPU | p50 | p95 | p99 | Maximum | Dieptedraws / vertices per frame |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| Hut | 0,421 ms | 0,287 ms | 2,38 ms | 3,30 ms | 3,71 ms | 3,91 ms | 287 / 17.346 |
| Alpine | 1,171 ms | 0,261 ms | 3,00 ms | 4,89 ms | 5,17 ms | 5,39 ms | 282 / 338.485 |

**Combinatie met 32 geselecteerde puntlichten en één bewegende schaduwlamp**, GPU-frametijd tijdens de middagfase. Alle drie profielen gebruiken dezelfde lampen en de bestaande puntlichtatlas van 1,5 MiB.

| Scène en resolutie | Bestaande puntlichten | Met directe zon | Met directe zon en twee cascades |
| --- | ---: | ---: | ---: |
| Hut · 1920 × 1080 | 0,676 ms | 0,686 ms | 0,741 ms |
| Hut · 3440 × 1420 | 1,477 ms | 1,505 ms | 1,582 ms |
| Alpine · 1920 × 1080 | 1,270 ms | 1,281 ms | 1,798 ms |
| Alpine · 3440 × 1420 | 2,696 ms | 2,763 ms | 3,294 ms |

In de laatste combinatie bedroegen zon- en lampdieptetijd 0,498 en 0,067 ms. Er waren 256 zonkaartupdates en 127 puntlichtupdates in 128 frames. Het hoogste frame-interval over de hele matrix was 9,88 ms tijdens de Alpine-combinatievlucht. De eerste vier fasen leverden bij licht- en tijdmutaties nul extra meshjobs, uploads, inhoudsrevisies en bezettingsrevisies op. Elke voxelbewerking in een tweekaartprofiel vernieuwde precies twee kaarten. De gemiddelde ultrawide tijd over plaatsen en verwijderen tot stabiele publicatie met actuele kaarten was zonder puntlichten 20,72 ms in de hut en 25,84 ms op Alpine. Met puntlichten was het 25,25 en 35,17 ms. Geen gemeten cascade overschreed het casterbudget. Het geforceerde overflowgeval zit in de CPU-smoketest.

## Controle van de interactieve B-toets

In de oorspronkelijke demo bediende B één voxel. Buiten veranderden slechts 199 van de 921.600 pixels zichtbaar bij het sluiten. De binnencamera keek naar de lichtvlek op de vloer, met het luik buiten beeld. De interactieve hut heeft nu een bedienbaar leisteenluik van 3 × 3 voxels in een stenen kozijn. Beide camerastandpunten kijken rechtstreeks naar het raam. De titel leest de stand uit de resident geladen voxels, ook na een handmatige bewerking.

De toetsproef startte de echte hutdemo op 1280 × 720 met AO en de puntlamp aan. De klok stond gepauzeerd op 08.00 uur. We stuurden B naar het demovenster, namen hetzelfde beeld open en gesloten op, openden opnieuw en herhaalden dit na V. Bij een verschil van minstens acht kleurcodes in een RGB-kanaal veranderden na de correctie buiten 12.529 pixels en binnen 51.717. Beide heropende beelden waren byte voor byte gelijk aan hun beginbeeld. Een herhaald keydown-event tijdens één druk liet het luik gesloten. De Release-build, de luikregressie en Vulkan-synchronisatievalidatie slaagden. De technische raamproef gebruikt nog de oorspronkelijke opening van één voxel. Alle 26 referentiebeelden en de ontvangertellingen zijn gereproduceerd.

![Interactieve hut met links het open raam en rechts het gesloten luik, boven van buiten en onder van binnen](bedienbaar-luik.png)

## Zelf proberen en reproduceren

~~~powershell
dotnet build -c Release
dotnet run -c Release --no-build -- --sun-demo hut --hour 8 --day-seconds 120 --ao on
~~~

P pauzeert de klok. B sluit of opent het raam recht onder het kruisvizier bij de start. V wisselt tussen de buiten- en binnencamera met zicht op het raam. H schakelt alleen de zonneschaduw om. Met L zie je het oorspronkelijke terreinbeeld. De blokhaken verzetten de klok, Z/X draaien de zon en −/= wijzigen het tempo. Vervang `hut` door `alpine` voor het berglandschap. De lokale schaduwprojectie is getest op gesplitste coördinaten rond ±2²⁵. De kleurpass heeft daar nog de bekende precisiegrens van de absolute float-terreinprojectie. [Volledige bediening](../../../README.md)

~~~powershell
dotnet exec bin/Release/net10.0/Voxelith.dll --sun-smoke
python -B Benchmarks/run_sun_study.py artifacts/benchmarks/sun/timing timing
~~~

Voer de beeld- en cullingcontrole uit in een afzonderlijke shell met een beschikbare Khronos-validatielaag. In de gemeten omgeving staat het manifest onder `obj/vulkan-validation`.

~~~powershell
$env:VK_LAYER_PATH = (Resolve-Path obj/vulkan-validation).Path
$env:VOXELITH_VULKAN_VALIDATION = '1'
$env:VK_LAYER_VALIDATE_SYNC = '1'
$env:VK_LOADER_LAYERS_DISABLE = '~implicit~'
$env:VK_LOADER_DEBUG = 'layer'
python -B Benchmarks/run_sun_study.py artifacts/benchmarks/sun/verify verify
~~~

De builds Release, AoPilot en QualityPilot slaagden met nul waarschuwingen. De achttien CPU-smoketests en de afzonderlijke QualityPilot-volumecontrole slaagden. Bij 42 native Vulkan-tests bevestigde de loader de Khronos-laag op instance en device. Dat waren 18 zonlichtproeven, negen interactieve puntlichtschaduwregressies, zeven oorspronkelijke puntlichtschaduwproeven en acht bestaande Vulkan-tests voor onder andere levensduur, textures, streaming, zichtafstand en lichtselectie. De logs bevatten nul validatiewaarschuwingen, validatiefouten of synchronisatiegevaren. De handmatige acceptatie van checkpoint `98f4549` betreft de puntlichtschaduwen. [Vastgelegde playtest](../2026-12-04-interactieve-puntlichtschaduwen/README.md)

[Meetarchief met afzonderlijke frames, bewerkingen, beeldtellingen en validatiebewijzen](metingen.zip)
