# Zonlicht in gewone volumetrische werelden · 4 december 2026

De gewone wereldsessie gebruikt met `--sun` dezelfde dagcurve en schaduwprojectie als de technisch en handmatig geaccepteerde proef in `87e9c24`. De standaard is twee D32-kaarten van 512² over 128 voxels. De atlas gebruikt op de RTX 2070 SUPER 2 MiB. Met de afzonderlijke puntlichtschaduw van zes vlakken van 256² komt daar 1,5 MiB bij. De 16-byte terreinvertex, materiaalidentiteiten, streamingbudgetten en saveformaten zijn behouden. [Bediening](../../../README.md) · [Ontwerp, absolute dagnummers en toekomstige tijdsgebeurtenissen](../../zonlichtproef.md)

![Alpine boven en Vertical onder, links om 08.00 uur en rechts om 00.07 uur, met AO en 32 puntlichten](wereldlicht.png)

## Pariteit, bediening en saves

De referentie is opnieuw in Release gebouwd uit de Git-bronnen van `87e9c24`. Om 08.00 uur kwamen **alle 229.959 vergeleken RGB-pixels** van de normale Alpine-sessie met AO exact overeen met de opname van die build. De opname meet 640 × 360 pixels. Rond het kruisvizier van de gewone wereld is een vierkant van 21 × 21 pixels uitgesloten. De 26 beelden van de afzonderlijke hutproef en de 25 Alpine-beelden kwamen ook byte voor byte overeen met die build. In de hut bereikte het directe licht bij het open raam weer 56 van 57 vooraf gekozen ontvangers, bij het gesloten raam nul en na heropenen opnieuw 56. [Geaccepteerde proef en handmatige luiktest](../2026-12-04-zonlicht/README.md)

Op Alpine en Vertical zijn beide cullingpaden vergeleken met zonlicht alleen en met 32 puntlichten erbij. De zeven opnamen per combinatie omvatten dag, nacht, uitgeschakelde zonneschaduw, herstelde geometrie, opnieuw ingeschakelde schaduw en de oorspronkelijke renderer op twee tijdstippen. Alle 28 gepaarde CPU/GPU-beeldvergelijkingen waren bytegelijk. De referentie via **L** kwam overeen met een apart gestarte oorspronkelijke renderer. **Y** veranderde alleen de zichtbaarheid voor het directe zonlicht. Aanvullend is het gewone startcommando in een echt demovenster gestuurd met de toetsen P, Y, H, K en L.

De routes openen een eerder op schijf geschreven wereld. De beeldcontroles laadden bestaande edits uit v1 op Alpine, v2 op Vertical en v3 op beide. De opgeslagen edit bleef na plaatsing en herstel elders in het terrein behouden. Tijdens klok- en lichtmutaties bleef de save bytegelijk en veranderden inhoudsrevisies, bezettingsrevisies, meshtaken en meshuploads niet. De klok begint bij een volgende sessie weer op de ingestelde tijd. Een deterministische tijdstaptest op 30 en 240 updates per seconde bereikte na tien echte seconden dezelfde tijd, inclusief passage van middernacht.

## Kosten met textures en AO

RTX 2070 SUPER, driver 621.01, Release, uncapped Vulkan-presentatie, seed 1337, GPU-frustumculling, incremental + full, horizontaal 2.048 en verticaal 512 voxels, detailradius 3 op beide assen. De benchmark stuurt de gewone `WorldSession`, `TerrainDemo.Update` en `TerrainDemo.Render` aan. De tijdstap en camera zijn reproduceerbaar. De streamingworkers publiceren asynchroon. De vergelijkingen gebruiken dezelfde geometrie wanneer de wereld tot rust is gekomen.

De matrix bevat 26 runs met elk vier fasen van 128 frames, gevolgd door een verre teleport, de terugvlucht per teleport en twee voxelbewerkingen. In totaal zijn 28.316 frames gemeten. In de eerste fase staat alles stil om 08.00 uur. In de tweede fase verstrijken precies 24 werelduren. De derde fase loopt van 10.00 tot 13.00 uur, zodat het dieptewerk bij een voortdurend verlichte scène afzonderlijk zichtbaar is. De vierde fase vliegt met omkeringen bij vaste zon. De aangewezen puntlamp beweegt tijdens de tijdsfasen en verhuist bij de teleport. De 32 lampen liggen rond het doelgebied. Op de vaste camera zijn alle 32 daadwerkelijk geselecteerd.

**Gemiddelde GPU-frametijd bij veranderende middagzon**, in ms. Beide puntlichtkolommen omvatten één bewegende schaduwlamp.

| Scène en resolutie | Oorspronkelijk | Directe zon | Zon met schaduw | Alleen 32 puntlichten | Zon met schaduw + 32 puntlichten |
| --- | ---: | ---: | ---: | ---: | ---: |
| Alpine · 1920 × 1080 | 0,314 | 0,322 | 1,219 | 1,108 | 1,991 |
| Alpine · 3440 × 1420 | 0,496 | 0,557 | 1,465 | 2,271 | 3,190 |
| Vertical · 1920 × 1080 | 0,363 | 0,398 | 0,539 | 1,459 | 1,601 |
| Vertical · 3440 × 1420 | 0,727 | 0,765 | 0,892 | 3,320 | 3,431 |

**Alle lichtcomponenten samen op 3440 × 1420.** CPU is de tijd voor bediening van de route, update en renderwerk, na aftrek van fence-, acquire- en presentatiewachten. GPU komt uit timestamps rond het commandobufferwerk. De percentielen meten de werkelijke intervallen tussen framebegins.

| Wereld en fase | CPU ms | GPU ms | p50 ms | p95 ms | p99 ms | Max ms |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| Alpine stil | 0,134 | 2,359 | 4,13 | 4,80 | 5,00 | 5,01 |
| Alpine dag-nacht | 0,170 | 2,717 | 4,51 | 5,46 | 5,77 | 5,91 |
| Alpine snelle vlucht | 0,424 | 3,111 | 5,26 | 6,02 | 7,08 | 7,32 |
| Vertical stil | 0,112 | 3,358 | 5,25 | 5,73 | 5,93 | 6,03 |
| Vertical dag-nacht | 0,227 | 3,383 | 5,30 | 5,94 | 6,12 | 6,14 |
| Vertical snelle vlucht | 0,275 | 3,065 | 5,00 | 5,82 | 6,41 | 6,75 |

Bij stilstand kwamen in elke beschaduwde run 256 van 256 zonkaarten uit de cache. De volledige cyclus had 64 nachtframes met nul zonkaartupdates en nul zondieptedraws. In de andere 64 frames werden beide kaarten vernieuwd. De bewegende puntlamp bleef ook in de nacht haar eigen kaart bijwerken. Tijdens de middagfase vernieuwden beide cascades elk frame. In de gecombineerde ultrawide-run kostten de dieptepasses voor zon en puntlamp op Alpine gemiddeld 0,799 en 0,065 ms GPU per frame. Op Vertical was dat 0,103 en 0,013 ms.

### Vergelijking met checkpoint 87e9c24

Zes aanvullende Alpine-runs in de matrix gebruikten dezelfde instellingen als de gepubliceerde proef zonder AO. Bij de bewegende middagzon op 3440 × 1420 kostten oorspronkelijk terrein, directe zon en twee cascades in het eerdere verslag 0,546 / 0,575 / 1,258 ms GPU. De huidige sessie mat 0,433 / 0,481 / 1,003 ms. Ook het oorspronkelijke pad werd sneller gemeten. Om de invloed van verschillende meetmomenten kleiner te maken, hebben we de twee executables opnieuw direct na elkaar gestart. Op ultrawide is de uitvoervolgorde omgedraaid. De actieve meshpayload was in alle vier gepaarde runs exact 6.749.088 bytes.

| Alpine, twee cascades, AO uit | Stil, proef / wereld | Middag, proef / wereld | Vlucht, proef / wereld |
| --- | ---: | ---: | ---: |
| 1920 × 1080 | 0,321 / 0,320 ms | 0,756 / 0,750 ms | 0,718 / 0,739 ms |
| 3440 × 1420 | 0,599 / 0,593 ms | 1,008 / 1,014 ms | 0,956 / 0,956 ms |

De grootste absolute afwijking van deze GPU-gemiddelden was 0,021 ms. De runs gebruiken dezelfde camera, zon, geometrie en kaartparameters. De wereldroute doorloopt ook de gewone sessie-update en tekent het kruisvizier. Het aantal herhalingen is geschikt voor het opsporen van een duidelijke integratieregressie. Het is te klein om een structurele snelheidswinst uit af te leiden.

## Teleports, edits en geheugen

De teleport verplaatste de camera 4.608 voxels op X en −4.096 op Z. Herstel is gemeten tot de gewenste selectie en uploads voltooid waren en er een frame met actuele, herbruikbare kaarten was. Alle acties zijn ook op het oorspronkelijke renderpad gemeten. Bij edits telt de route het hele interval tot bevestiging van herstel. De eerste edit omvat de eerste uitvoering van het editpad in het proces.

| Gecombineerde run | Heen / terug tot herstel | Plaatsen / herstellen tot stabiel | Piek actieve meshpayload | Piek vertexarena |
| --- | ---: | ---: | ---: | ---: |
| Alpine · 1920 × 1080 | 382 / 240 ms | 39 / 13 ms | 8,7 MiB | 32 MiB |
| Alpine · 3440 × 1420 | 438 / 319 ms | 53 / 24 ms | 9,2 MiB | 32 MiB |
| Vertical · 1920 × 1080 | 483 / 635 ms | 41 / 15 ms | 9,6 MiB | 16 MiB |
| Vertical · 3440 × 1420 | 769 / 1.205 ms | 55 / 30 ms | 9,6 MiB | 16 MiB |

Beide edits vernieuwden elk twee zonkaarten en één puntlichtkaart in de gecombineerde runs. De hoogste frametijd in de hele matrix was **26,33 ms** bij de eerste edit op Vertical ultrawide. De overeenkomstige piek met alleen puntlichten was 24,25 ms en met de oorspronkelijke renderer 21,85 ms. De korte editfasen bestaan uit ongeveer vijf tot acht frames, waardoor p99 daar meestal dezelfde waarde heeft als het maximum. Per configuratie is één volledige route gemeten. De uitsplitsing rechtvaardigt geen afzonderlijke optimalisatieronde. [Volledige timingmatrix met dieptedraws, vertices, geheugen en percentielen](timing.csv)

De zonreserve is nul met het oorspronkelijke profiel of met `--sun --cascades 0`. Bij een gestart schaduwprofiel houdt **Y** de gereserveerde atlas beschikbaar. Op ultrawide bedroeg de door de renderer geregistreerde device-local allocatie 20,23 MiB voor het oorspronkelijke pad en 23,73 MiB voor het gecombineerde pad. De vertexarena is op deze machine host-visible en wordt afzonderlijk gerapporteerd. De CSV onderscheidt de door de renderer bijgehouden Vulkan-allocaties van de actieve meshpayload en arenareservering.

Alle gemeten routes hadden nul casteroverflows. De bestaande synthetische overschrijding van 2.048 casters maakt een cascade ongeldig tot een complete selectie beschikbaar is. De shader kiest dan de volgende geldige kaart of volledig direct zonlicht. Een ontoereikend GPU-budget voor de zonatlas laat de wereld met directe zon doorgaan. Een hardwareallocatiefout is tijdens de matrix niet opgetreden. Casters buiten het camerafrustum doen mee voor zover hun **gepubliceerde** geometrie het lichtprisma raakt. Ontbrekende geometrie kan bij streaming of achter de begrensde casterzone tijdelijk licht doorlaten. De globale ambientterm bereikt ook afgesloten ruimten. De fysieke afstandsgrenzen en bestaande precisiebeperking van de terreinprojectie gelden voor beide renderpaden.

## Reproductie

~~~powershell
dotnet build -c Release
dotnet exec bin/Release/net10.0/Voxelith.dll --sun-smoke
python -B Benchmarks/run_world_sun.py artifacts/benchmarks/world-sun/timing timing
~~~

De beeld- en cullingproeven gebruiken een afzonderlijke shell met geladen Khronos-validatie en synchronisatievalidatie. Onderstaand voorbeeld gebruikt de laag uit de referentieomgeving.

~~~powershell
$env:VK_LAYER_PATH = (Resolve-Path obj/vulkan-validation).Path
$env:VOXELITH_VULKAN_VALIDATION = '1'
$env:VK_LAYER_VALIDATE_SYNC = '1'
$env:VK_LOADER_LAYERS_DISABLE = '~implicit~'
$env:VK_LOADER_DEBUG = 'layer'
python -B Benchmarks/run_world_sun.py artifacts/benchmarks/world-sun/verify verify
python -B Benchmarks/run_sun_study.py artifacts/benchmarks/world-sun/pilot verify
python -B Benchmarks/run_world_sun.py artifacts/benchmarks/world-sun checkpoint --pilot-dll obj/sun-reference-87e9c24/bin/Release/net10.0/Voxelith.dll
~~~

De laatste opdracht verwacht een afzonderlijke Release-build van `87e9c24` op het opgegeven pad. De modus `paired` herhaalt de twee overeenkomstige Alpine-routes met die build en de nieuwe build buiten validatie. De builds Release, AoPilot en QualityPilot slaagden zonder waarschuwingen. De achttien CPU-smoketests en de afzonderlijke QualityPilot-volumecontrole slaagden. Bij 52 native verificaties van de actuele engine was de Khronos-laag op instance en device geladen. Ze omvatten tien sessieroutes, achttien oorspronkelijke zonneproeven, zestien puntlichtschaduwproeven en acht bestaande Vulkan-regressies. Ook de twee verificaties met de gearchiveerde build en het echte bedieningsvenster zijn gecontroleerd. De logs bevatten nul validatiewaarschuwingen, validatiefouten of synchronisatiegevaren. [Ruwe frames, beeldcontrole en validatiebewijzen](metingen.zip)
