# Voxel-AO bij 2.048 × 512 voxels LOD-afstand

De gevraagde nabijradius van 48 bleef op Alpine en Vertical actief bij alle tot rust gekomen selecties. De zwaarste route was Alpine met 33 × 33 × 7 detailsecties. AO voegde daar 1,86 MiB actieve meshpayload toe. Het volledige herstel na een teleport duurde met AO 2,64 s, tegenover 2,57 s met AO uit. De bestaande harde limieten van 64 MiB per gepubliceerde selectie, 256 MiB per vertexarena en 4.096 bronsecties zijn gehandhaafd. AO is opt-in. De [integratiereferentie op 256 × 128 voxels](../2026-12-02-ao-integratie/README.md) blijft beschikbaar.

## Meetopstelling

RTX 2070 SUPER, driver 621.01, 3440 × 1420 werkelijk framebufferformaat, GPU-frustumculling, asynchrone incrementele planner, volledige atomaire publicatie, acht volumeworkers, seed 1337, textures met 4× anisotropie. De vijf stops uit de integratieproef gebruiken dezelfde camera’s en bewerkingen met AO aan en uit. De route bevat snelle beweging, omkeren, een teleport en terugkeer. De Vertical-teleport komt uit bij Y=−117. Het detailvenster staat in de tabellen als X × Z × Y. Het gaat om de aangevraagde secties. Op Alpine begrenst de wereld van 64 voxels de daadwerkelijke verticale residentie tot vier sectielagen.

De matrix omvat zestien afzonderlijke processen. Elk van de vier wereld- en venstercombinaties draaide tweemaal met AO uit en tweemaal met AO aan op sterkte 0,60. In de tweede herhaling was de volgorde omgekeerd. De twee extra runs met radius 49 toetsen het bronbudget. Iedere run wacht bij elk meetpunt op publicatie en lege uploadwachtrijen en controleert de naden, het kruisvizier en de framebuffer. Een GPU-teruglezing na de vier edits controleert dat de verwijdering of plaatsing zichtbaar werd en dat undo het eerste beeld herstelde.

## Frametijden

De percentielen zijn de mediaan van de twee **runpercentielen**, in milliseconden. Het maximum is het slechtste gemeten vluchtframe van beide runs. De vluchtmeting begint na het eerste standpunt met de edits en bevat de teleports. Diagnostische beeldteruglezingen vallen buiten de frametimes. De GPU-kolom bevat de mediane gemiddelde GPU-frametijd per run.

| Venster | AO | p50 | p95 | p99 | p99,9 | Max | GPU |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: |
| Alpine 7 × 7 × 7 | uit | 2,11 | 2,36 | 2,70 | 3,65 | 3,67 | 0,249 |
| Alpine 7 × 7 × 7 | aan | 2,14 | 2,36 | 2,65 | 6,11 | 6,18 | 0,283 |
| Alpine 33 × 33 × 7 | uit | 2,27 | 2,77 | 3,26 | 6,21 | 19,47 | 0,294 |
| Alpine 33 × 33 × 7 | aan | 2,33 | 2,82 | 3,42 | 5,87 | 21,02 | 0,338 |
| Vertical 7 × 7 × 7 | uit | 2,25 | 2,55 | 3,20 | 5,71 | 6,27 | 0,328 |
| Vertical 7 × 7 × 7 | aan | 2,31 | 2,64 | 3,22 | 5,07 | 6,13 | 0,386 |
| Vertical 15 × 15 × 11 | uit | 2,29 | 2,75 | 3,30 | 6,15 | 7,69 | 0,394 |
| Vertical 15 × 15 × 11 | aan | 2,33 | 2,76 | 3,15 | 5,45 | 7,11 | 0,445 |

Op Alpine 33 × 33 × 7 was in elke modus één vluchtframe langer dan 16,67 ms over de twee herhalingen. De overige zes combinaties hadden er nul. Inclusief de koude start liep het maximum in de matrix op tot 326,37 ms. De vluchtresultaten en koude start zijn afzonderlijk opgenomen in de [metingen per proces](matrix.csv). De twee herhalingen lenen zich voor het vaststellen van budgetruimte en het opsporen van grote regressies. Kleine verschillen tussen de p99-waarden en de precieze oorzaak van een incidenteel lang frame zijn met deze proef onzeker.

## GPU-meshgeheugen

De tabel geeft pieken in MiB. Actief telt vertices van de gepubliceerde selectie. Gestaged is het verschil tussen de op dat frame geüploade meshbytes en de actieve bytes, inclusief te ruimen meshes. Resident is de hoogste gezamenlijke waarde op één frame. De pieken van afzonderlijke kolommen kunnen op verschillende frames vallen. Arena is de capaciteit van de huidige vertexbuffer. Bij verhuizing kan de vorige buffer tijdelijk daarnaast bestaan tot de GPU-kopie klaar is. De kolom bronsecties telt de piek van de AO-cache, inclusief bekende lucht.

| Venster | AO | Actief | Gestaged | Resident | Arena | Bronsecties |
| --- | --- | ---: | ---: | ---: | ---: | ---: |
| Alpine 7 × 7 × 7 | uit | 8,59 | 8,33 | 14,25 | 16 | 0 |
| Alpine 7 × 7 × 7 | aan | 10,68 | 10,42 | 18,41 | 32 | 642 |
| Alpine 33 × 33 × 7 | uit | 49,72 | 48,95 | 98,39 | 128 | 0 |
| Alpine 33 × 33 × 7 | aan | 51,58 | 50,44 | 101,79 | 128 | 593 |
| Vertical 7 × 7 × 7 | uit | 9,43 | 9,07 | 17,22 | 32 | 0 |
| Vertical 7 × 7 × 7 | aan | 9,58 | 9,22 | 18,24 | 32 | 1728 |
| Vertical 15 × 15 × 11 | uit | 13,30 | 12,87 | 24,69 | 32 | 0 |
| Vertical 15 × 15 × 11 | aan | 14,05 | 13,39 | 25,59 | 32 | 1331 |

Op standaard-Alpine bracht de extra geometrie de arena naar de volgende groeistap van 16 naar 32 MiB. Op groot Alpine was de grootste gelijktijdige meshpayload 101,79 MiB in een arena van 128 MiB. De harde 64 MiB geldt voor één selectie. Tijdelijke gelijktijdige residentie is nodig om de oude dekking te tonen tot alle vervangende meshes klaar zijn.

## Streaming en edits

Doorvoer telt nieuw afgehandelde niet-lege meshes per seconde in de gemeten routeframes. Herstel loopt vanaf aankomst op de bestemmingspositie tot de secties, LOD-selectie en uploads klaar zijn. De edittimer stopt bij de eerste ingediende presentatie met de vervangende eigenaarsmesh. De GPU-teruglezing volgt daarna. Eerste edit en de mediaan van de drie vervolgedits zijn apart gemeten. Alle tijdkolommen zijn milliseconden.

| Venster | AO | Meshes/s | Koude start | Teleport | Terugkeer | Eerste edit | Vervolgedit |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: |
| Alpine 7 × 7 × 7 | uit | 481 | 1497 | 269 | 376 | 28,11 | 10,32 |
| Alpine 7 × 7 × 7 | aan | 472 | 1566 | 271 | 379 | 28,55 | 11,76 |
| Alpine 33 × 33 × 7 | uit | 1079 | 2955 | 2565 | 2337 | 31,98 | 13,74 |
| Alpine 33 × 33 × 7 | aan | 1075 | 3037 | 2637 | 2358 | 31,09 | 14,42 |
| Vertical 7 × 7 × 7 | uit | 399 | 1921 | 791 | 728 | 27,20 | 10,95 |
| Vertical 7 × 7 × 7 | aan | 379 | 2099 | 825 | 759 | 26,80 | 11,21 |
| Vertical 15 × 15 × 11 | uit | 370 | 2104 | 2336 | 1850 | 30,56 | 14,54 |
| Vertical 15 × 15 × 11 | aan | 364 | 2228 | 2355 | 1892 | 29,87 | 14,65 |

Bij alle acht AO-runs met de standaardradius 48 bleven zowel de teller voor radiusbegrenzing als die voor volledige AO-terugval op nul. Ook de geometrieplanner had in alle zestien runs nul budgetterugvallen.

## Bronbudget en radius 49

De voorcontrole reserveert voor een radius *r* een doos met halve breedte *ceil(r/16) + 4* secties. De marge bevat hysterese, de omvang van de grove brick en de halo. Alleen de verticale doorsnede met de oorspronkelijke wereld telt. In het binnenste van Vertical groeit de reservering bij de stap van 48 naar 49 voxels van 15³ = 3.375 naar 17³ = 4.913 secties. Op het oorspronkelijke checkpoint `100bc3f` bevestigde de 2-km-vlucht bij radius 49 de consequentie. Elf detailplannen vielen terug naar AO uit, er draaiden nul AO-meshjobs en de zichtbare radius was nul bij alle vijf stops. De vier bemonsterde kleur- en dieptebeelden kwamen byte voor byte overeen met AO uit.

De voorcontrole kiest nu één keer per doelpartitie de grootste passende nabijradius. Een passende aangevraagde radius, ook 47 of 49, blijft exact behouden. Bij overschrijding probeert de streamer achtereenvolgens de lagere sectiedrempels tot en met 16. In de volle wereld zijn de grenzen voor radius 48, 32 en 16 respectievelijk 3.375, 2.197 en 1.331 bronsecties. Bij budget nul of onvoldoende ruimte voor radius 16 kan de selectie nog steeds volledig zonder AO publiceren. Een ontbrekende bronhalo, te veel vertices voor één AO-brick of een te grote meshselectie behoudt de bestaande terugval voor geometrische dekking.

De toegelaten radius bepaalt de brickselectie, het snoeien van de broncache en de visuele radius van de **gepubliceerde** selectie. Het detailvenster kan de visuele radius verder begrenzen. De aangevraagde optie blijft beschikbaar wanneer een volgende focus meer ruimte biedt. De teller `AoRadiusClamps` telt doelplannen met een verkleinde bronradius, inclusief herplanning na een edit. `AoFallbacks` telt volledige AO-terugval.

| Wereld, standaardvenster | Gevraagd | Gepubliceerd op vijf stops | Begrensde plannen | Volledige AO-terugvallen | AO-jobs | Piek bronitems |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| Vertical, oorspronkelijk checkpoint | 49 | 0 | – | 11 | 0 | 0 |
| Vertical, gecorrigeerd | 49 | 48 | 11 | 0 | 675 | 1.728 |
| Alpine, gecorrigeerd | 49 | 49 | 0 | 0 | 911 | 972 |

Op Vertical kwamen de vier bemonsterde kleur- en dieptebeelden en de vijf gepubliceerde vertexpayloads voor de begrensde radius 49 exact overeen met expliciete radius 48. Op Alpine past bij radius 49 hooguit 17 × 17 × 4 = 1.156 secties binnen de wereldgrenzen. Op het grote Alpine-venster gaf een aparte herhaling op het oorspronkelijke checkpoint bij radius 48 dezelfde vier beeldmonsters en dezelfde vijf vertexpayloads als de gecorrigeerde versie.

De reservering blijft conservatief. Ze telt mogelijke bronsecties voordat hun inhoud bekend is. Daardoor kan in de volle verticale wereld een gevraagd bereik van 96 op 48 uitkomen, ook als het landschap feitelijk met minder maskers zou kunnen worden gemesht. Bij nadering van een verticale wereldgrens kan de passende radius stapsgewijs groeien. De bestaande ruimtelijke fade en atomaire wisseling blijven van kracht. De geautomatiseerde acceptatie meet twee werelden en één GPU. De visuele beoordeling van zo’n wissel tijdens vrij vliegen staat open.

## Verificatie en reproductie

Release bouwde zonder fouten of waarschuwingen. De voxel-AO-, volume-, publicatie- en incrementele-plannerregressies slaagden. Nieuwe controles testen beide grenzen van een negatieve wereld, volledige en afgeknotte reserveringen, de exacte budgetdrempels, het minimale bereik en een nog leesbare workersnapshot tijdens het verkleinen van de cache. De extra Vulkan-runs gebruikten Khronos-synchronisatievalidatie voor Alpine 33 × 33 × 7 en de begrensde verticale route. De loader bevestigde de laag op instance en device. Er waren geen validatiefouten, validatiewaarschuwingen of synchronisatiegevaren. De Vertical-verificatie controleerde drie arenakopieën.

~~~powershell
dotnet build -c Release
dotnet exec bin/Release/net10.0/Voxelith.dll --voxel-ao-smoke
python Benchmarks/run_ao_integration.py artifacts/benchmarks/ao-acceptance/current --acceptance --repeats 2
~~~

De runner schrijft de afzonderlijke resultaatbestanden en `acceptance.csv`. [Ruwe resultaten, beeldchecksums en validatielogs](metingen.zip) · [Meetdefinities en voorgaande integratieproef](../2026-12-02-ao-integratie/README.md)
