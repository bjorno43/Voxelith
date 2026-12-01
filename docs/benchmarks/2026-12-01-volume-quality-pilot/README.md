# Eerste proef met foutgestuurde volumetrische LOD

## Opzet

Flat, Hills, Alpine en Vertical gebruiken hun oorspronkelijke generator op volledige resolutie als referentie. De proef vergelijkt drie selecties. `distance` is de gewone D2-afstandscut. `error` voegt splits toe op basis van gemeten vormafwijking. `step-control` gebruikt de nominale celzijde als score voor dezelfde extra splits. Drempel, projectie, kandidaten, sortering en budget zijn voor beide uitbreidingen gelijk. De controle maakt zichtbaar hoeveel winst al volgt uit extra geometrie. [Technisch ontwerp](../../error-based-lod.md)

De vormmeting gebruikt de bestaande tegel `(-1, 0)`, seed 1337. Op 4.096 posities met lokale offsets `8 + 16n` vergelijken we echte en grove kolommen. De score gebruikt een apart vast patroon van 36 lijnen per brick. Op LOD 6 valt één van die lijnen samen met het evaluatieraster. De 4.096 posities worden dus niet gebruikt om de score te optimaliseren. De scoretabel omvat ook de aangrenzende tegel `(-1, -1)`. Dat geeft de planner kandidaten in de vliegrichting van de bestaande routes.

## Dekking, hoogte en materiaal

De onderstaande selectie hoort bij de zuidelijke camera. Gemiddelde, p95 en maximum zijn absolute hoogtefouten in voxels. De noemer voor hoogte en materiaal is het aantal stralen waarop zowel bron als selectie een bovenvlak raken. Alle vier de brontegels hebben 4.096 treffers. Het aantal extra neerwaartse treffers is daardoor voor alle selecties nul. De schuine aanzichten hieronder bevatten ook originele luchtpixels en kunnen beide typen dekkingsfout aantonen.

| Wereld | Selectie | Dubbele treffers | Gemist | Gemiddeld | p95 | Max | Verkeerd bovenmateriaal |
|---|---|---:|---:|---:|---:|---:|---:|
| Flat | afstand → fout | 4.096 → 4.096 | 0 → 0 | 12,00 → 8,00 | 12 → 12 | 12 → 12 | 0 → 0 |
| Hills | afstand → fout | 4.096 → 4.096 | 0 → 0 | 7,09 → 4,13 | 15 → 10 | 20 → 14 | 199 → 829 |
| Alpine | afstand → fout | 3.280 → 4.096 | 816 → 0 | 38,45 → 5,47 | 57 → 15 | 61 → 40 | 1.565 → 1.231 |
| Vertical | afstand → fout | 4.096 → 4.096 | 0 → 0 | 30,31 → 26,33 | 98 → 90 | 322 → 322 | 3.317 → 3.201 |

Op Alpine heeft de celgroottecontrole bij dezelfde 32 aangevraagde splitkeys nul missers, een gemiddelde van 5,42 en p95 van 14 voxels. Na 2:1-balancering bevat de totale cut 169 bladeren voor de controle en 172 voor de foutmaat. De zuidelijke Vertical-hoogteprofielen van beide methoden zijn identiek. Hills laat zien dat een betere vorm met de bestaande aggregatie méér verkeerde oppervlaktematerialen kan opleveren. De historische Alpine-vergelijking met 224 treffers op het kolompad blijft terug te vinden bij [mijlpaal C](../2026-12-01-volume-publication/README.md).

## Silhouetten en dunne geometrie

Drie perspectiefcamera's kijken vanuit het zuiden, het oosten en het noordwesten naar de begrensde tegel. Per camera doorloopt een DDA-rastertest de volle-resolutievoxels en de geselecteerde kubussen langs dezelfde 192 × 108 richtingen. De camera's delen de verticale FOV van 1,05 rad en de 16:9-verhouding van de Vulkan-route. De meting omvat het silhouet en zichtbare gaten van de tegel. Omringend terrein is weggeknipt. Deze masks zijn een geometrische steekproef. De p95 van de bovencontour is op 1080p uitgedrukt met een meetstap van tien pixels. Alleen schermkolommen met een treffer in beide masks tellen voor die afstand.

| Alpine | Ontbrekende maskpixels afstand → fout | Extra maskpixels afstand → fout | Bovencontour p95 afstand → fout |
|---|---:|---:|---:|
| Zuid | 87 → 20 | 325 → 48 | 60 → 10 px |
| Oost | 8 → 13 | 171 → 60 | 20 → 10 px |
| Noordwest | 24 → 4 | 128 → 17 | 20 → 10 px |

De som van ontbrekende en extra pixels daalt in elk Alpine-aanzicht. In het oosten neemt de ontbrekende dekking op zichzelf iets toe. Op Vertical heeft de foutmaat vanuit het oosten 649 afwijkende maskpixels en de celgroottecontrole 472. Vanuit het noordwesten zijn het er 278 en 228. Alle afzonderlijke maskscores, de aantallen bladeren en de onafhankelijke contourstatistieken staan in de [kwaliteitsmetingen](quality.json).

Voor structuren vergelijken we op de oorspronkelijke lijnen een vaste of lege reeks met de twee aangrenzende reeksen. Hun drie middelpunten moeten dezelfde bezetting en scheiding houden. Dit meet herkenbare lokale doorsneden. Eén object kan meerdere lijnen doorsnijden. De rotsricheltest selecteert verhoogde steenlagen in het bekende hoogtebereik van de generator. De platformtest gebruikt geïsoleerde vaste reeksen vanaf Y=313 op Vertical.

| Doorsneden of bovenmateriaal | Oorspronkelijk | Herkend op afstand | Herkend met foutmaat |
|---|---:|---:|---:|
| Alpine omsloten luchtspleet | 936 | 0 | 21 |
| Alpine verhoogde dunne laag, maximaal 8 voxels | 621 | 0 | 24 |
| Alpine rotsrichel | 212 | 0 | 23 |
| Alpine boom als bovenmateriaal | 207 | 0 | 8 |
| Vertical rotsrichel | 442 | 21 | 29 |
| Vertical ondergrondse holte | 1.342 | 0 | 0 |
| Vertical zwevend platform | 128 | 0 | 0 |

Bij 48 px vraagt de foutmaat voor de zuidelijke Alpine-camera 27 splitkeys aan, tegenover 32 bij 12 px. De gemiddelde hoogtefout stijgt van 5,47 naar 12,05 voxels en de p95 van de bovencontour van 10 naar 20 schermpixels. De volledige drempelproef staat eveneens in de JSON.

## Kosten op de Vulkan-routes

Eén gematcht paar per wereld, afzonderlijke processen, RTX 2070 SUPER, driver 621.01, 1920 × 1080, Immediate, GPU-frustumculling, seed 1337, detailradius 3 op XZ en Y, afstanden 2.048 en 512, acht jobs, `incremental + full`. Elk paar gebruikt hetzelfde tijdpad met terugkeer, vier afwisselende edits en dezelfde blikrichting per fase. De vlucht duurt negen seconden. Werkelijke frames en aantallen voltooide asynchrone plannen kunnen per run verschillen. De kwaliteitscamera's hierboven geven drie aanvullende herhaalbare aanzichten. De hoogte- en silhouetmetingen zijn geen screenshots uit de getimede routes.

Beide timed runs beginnen ná identieke opwarming met de generator en gridopbouw. De afstandsplanner ontvangt vervolgens geen fouttabel. Het eenmalig opbouwen van 42 scores kostte in de foutgestuurde processen 248 ms (Flat), 372 ms (Hills) en 460 ms (Alpine). De 148 scores voor Vertical kostten 601 ms. Dit alloceerde respectievelijk 8,59, 8,59, 7,15 en 40,65 MiB op de opbouwthread, inclusief tijdelijke grids. Een interactieve implementatie zou deze kosten verspreid moeten kunnen betalen.

Alle getallenparen in de tabel staan in de volgorde afstand → fout. Driehoeken zijn de hoogste door de renderer gemeten vluchtwaarde. Meshbytes zijn de piek van de actieve selectie. De workertijd is de mediaan per voltooide solveraanroep. Edit-to-present is de mediaan van vier daadwerkelijk gepresenteerde wijzigingen.

| Wereld | Driehoeken | Actieve mesh MiB | Worker ms | Uploads/s | Frame p99 ms | Frame max ms | Edit-to-present ms |
|---|---:|---:|---:|---:|---:|---:|---:|
| Flat | 434 → 500 | 0,06 → 0,07 | 0,239 → 0,339 | 503 → 518 | 2,07 → 2,07 | 2,79 → 4,24 | 6,39 → 7,15 |
| Hills | 27.688 → 33.238 | 3,48 → 4,55 | 0,243 → 0,313 | 599 → 604 | 2,14 → 2,12 | 4,91 → 2,98 | 8,30 → 7,03 |
| Alpine | 68.782 → 79.376 | 8,59 → 10,59 | 0,315 → 0,397 | 636 → 650 | 2,45 → 2,39 | 3,90 → 3,72 | 8,15 → 8,72 |
| Vertical | 89.714 → 95.868 | 13,78 → 14,28 | 1,046 → 1,103 | 759 → 755 | 2,45 → 2,56 | 6,64 → 6,37 | 7,00 → 7,63 |

Geen run gebruikte de budgetfallback. De arena piekte in beide modi op 4, 8, 16 en 32 MiB voor respectievelijk Flat, Hills, Alpine en Vertical. Er is één getimed paar per wereld. Kleine timingverschillen zijn hiermee onvoldoende vastgesteld voor een prestatieclaim. Het [routeoverzicht](routes.csv) bevat ook p50, p95 en p99,9, workerallocaties, gecombineerde geschatte planningmetadata, voxel- en gridpayload, gestagede meshbytes, CPU- en GPU-tijd, herstel, griddoorvoer en de vier afzonderlijke editmetingen. De kolom `run` verwijst naar de lokale map met frames en plantrace onder `artifacts/benchmarks`.

## Verificatie en reproductie

Release bouwde met nul waarschuwingen. Volume-, incrementele, asynchrone, publicatie- en savesmoketests slaagden. De volumetest omvat de geometrische regressies op zes grensvlakken, projectieschaal, hysteresis, deterministische budgetkeuze en intrekking van een tabel na een echte edit. Een aparte Alpine-errorroute, de GPU-verificatie op Alpine en de axiale/diagonale diepteproef draaiden met `VK_LAYER_KHRONOS_validation` actief en zonder validatiewaarschuwingen of -fouten. GPU-verificatie vergeleek 2.060.737 kandidaten en twee arenakopieën. De diepteproef vond 58 axiale en 178 diagonale LOD 6-pixels op 2.056–2.096 horizontale voxels.

~~~powershell
dotnet build -c QualityPilot
$binary = 'bin/QualityPilot/net10.0/Voxelith.dll'
foreach ($worldId in 'flat','hills','alpine','vertical') {
    dotnet exec $binary --volume-quality-study $worldId quality
    dotnet exec $binary --volume-quality-study $worldId distance
    dotnet exec $binary --volume-quality-study $worldId error
}
dotnet exec $binary --volume-quality-study alpine quality 48
dotnet exec $binary --volume-smoke
~~~

De expliciete CPU-cullingreferentie draaide eveneens op de RTX 2070 SUPER (2.460 frames in `--lod-benchmark cpu`). De automatische hardwarefallback is op deze kaart niet aangesproken.

Lokale verfijning verbetert de wereldvorm binnen de onderzochte budgetten. Welke split per extra driehoek de meeste vormfout wegneemt, vraagt nog een proef met vergelijkbare geometriekosten en zeldzame vormen. Afstand blijft de kwaliteitskeuze in de interactieve renderer.
