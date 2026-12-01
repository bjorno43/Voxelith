# Voorstel voor incrementele en asynchrone volumetrische LOD-planning

1 december 2026 · uitgangspunt `4c731eb`

Verplaats eerst de bestaande volledige topologie- en groepsplanner naar één begrensde worker. Maak het installeren van het plan tegelijk begrensd per renderframe. Voeg daarna incrementele 2:1-balancering en hergebruik van buurrelaties toe tegen dezelfde synchrone referentie. Zo kunnen we afzonderlijk meten hoeveel renderpieken verdwijnen door de hoofdthread te ontlasten en hoeveel CPU-werk wegvalt door minder te herberekenen. De publicatiemodi blijven onafhankelijk instelbaar. De enige codewijzigingen bij dit voorstel betreffen meettelemetrie.

## Wat de huidige planner hergebruikt

De kandidaatselectie bepaalt een XYZ-bereik in rootcoördinaten. `VolumeCut` bouwt vervolgens de hiërarchie vanaf alle roots opnieuw zodra een nieuw cameraverzoek wordt ingepland. Balancering herhaalt volledige bladscans tot er geen 2:1-overtredingen meer zijn. Ook als dezelfde bladkeys terugkomen, worden de boomindex en de balans opnieuw berekend. De huidige wereldhoogte zit alleen in het afknippen van het zichtvolume.

`VolumePublication.Plan` vergelijkt de oude en nieuwe bladverzameling, zoekt de betrokken vlakken aan beide zijden op en koppelt de eigenaren via union-find. Het koppelt ook verdwijnende en vervangende voorouders en afstammelingen. Daarna sorteert het de componenten en hun leden. `VolumeLodStreamer.Begin` vraagt voor de doelmeshes opnieuw buurrelaties op, bewaart de indexen per groep, neemt ongewijzigde entries over en maakt de werklijst. Bij volledige publicatie schuift een deel van de buurzoekacties door naar de begrensde meshplanning. [Volumeboom](../World/VolumeBrick.cs) · [Afhankelijkheden](../World/VolumePublication.cs) · [Streamer](../World/VolumeLodStreamer.cs)

Er zijn drie vormen van huidig hergebruik. Bij edits zonder camerawijziging kan dezelfde cut opnieuw dienen. Geldige grids blijven op brickkey in de cache, ook over een deel van de camerabewegingen. Meshes worden hergebruikt wanneer zowel hun eigen gridreferentie als de buurgrids identiek zijn. De lokale actieve tussenpartitie kan opnieuw als bron dienen bij een volgend plan. Een ongewijzigde key toont dus potentiële topologieherbruikbaarheid. De huidige bewegingsplanner bespaart daarmee vooral generatie en meshing. [Streamer](../World/VolumeLodStreamer.cs)

Laat `R` het aantal kandidaat-roots zijn, `H` het aantal bezochte hiërarchische nodes, `Nᵢ` het aantal bladeren in balansronde `i` en `D` de maximale diepte. Kandidaatselectie plus verfijning kost `O(R + H)`. De balansroutine doet een volledige scan per ronde. Het aantal vlakaanvragen schaalt met maximaal `6 × Σ Nᵢ`. Een aanvraag zoekt tot `D` niveaus omhoog en kan bij een fijnere buur de nodes van een hele vlaksubboom bezoeken. Het aantal nominale buren per zijde is na balancering hoogstens vier. Lokaal plannen voegt een lineaire setdiff toe bij gebruikelijke hashkosten, plus het zoeken en koppelen van de afhankelijkheden van gewijzigde en aangrenzende bladeren. De vooroudermatches kosten hoogstens `D` controles per toegevoegde of verwijderde key. Daarna schaalt sortering met maximaal `O(K log K)` voor `K` betrokken bricks. Bij een grote verplaatsing kan `K` in dezelfde orde liggen als de hele partitie.

## Aanvullende metingen

De [C-matrix](benchmarks/2026-12-01-volume-publication/matrix.csv) is de referentie. De aanvullende reeks gebruikt dezelfde Release-routes op de RTX 2070 SUPER bij 1920 × 1080, Immediate en GPU-frustumculling. Voor de hoge wereld en de stressroute zijn beide publicatiemodi drie keer gemeten, met omgekeerde volgorde in ronde twee. Alpine 15 × 15 is in beide modi eenmaal gemeten. Voor beide lokale verticale routes is ook één controle zonder detailtracing gedraaid. Dat zijn zestien nieuwe runs. De ruwe logs en het runoverzicht staan lokaal in `artifacts/benchmarks/plan-analysis-20261201T155053`. Iedere run schrijft zijn `summary.json` en, met `VOXELITH_VOLUME_PLAN_TRACE=1`, `planning.csv`.

| Route en modus | Vlucht-p99,9 (ms) | Max. vluchtframe (ms) | Max. planfase (ms) | Frames >16,67 ms met plan, per run | Herstel (s) |
| --- | ---: | ---: | ---: | ---: | ---: |
| Hoog · full | 5,83–6,15 | 19,38–25,91 | 17,74–24,27 | 1 | 3,97–4,04 |
| Hoog · local | 9,82–10,97 | 59,31–60,36 | 57,40–58,45 | 3–4 | 2,16–2,21 |
| Stress · full | 2,73–4,63 | 20,91–21,64 | 19,15–19,62 | 1 | 1,78–1,91 |
| Stress · local | 9,93–10,87 | 48,50–49,48 | 46,63–47,67 | 4 | 1,08–1,29 |
| Alpine · full | 4,38 | 16,06 | 14,50 | 0 | 0,68 |
| Alpine · local | 6,38 | 18,52 | 16,87 | 2 | 0,35 |

Met detailtracing uit kostten de hoogste lokale planfasen 51,33 ms op de hoge route en 44,04 ms op stress. Beide runs hadden vier frames boven 16,67 ms waarin een planfase viel. Instrumentatie en normale runvariatie kunnen het absolute maximum beïnvloeden. De maxima van C, de herhalingen en de controles ondersteunen dezelfde diagnose. De tabel meldt samenloop met planning. De tijdtoewijzing hieronder toont welk werk binnen die frames zat.

De meetvluchten leveren circa 676–786 FPS op basis van het aantal gepresenteerde vluchtframes per negen seconden. Edit-to-present lag over alle zestien runs op 9,92–25,86 ms. De arena piekte op 64 MiB in de hoge wereld en 32 MiB op stress en Alpine. Alle verticale runs hielden de camera in actieve dekking. De vergelijking geeft een uitgangspunt voor latere wijzigingen. De tijden voor herstel zijn gevoelig voor het exacte frame waarin de wandklokgestuurde route van sectie wisselt.

### Uitsplitsing in de traagste lokale vluchtframes

| Onderdeel | Hoge wereld, ronde 1 (ms) | Stress, ronde 2 (ms) |
| --- | ---: | ---: |
| XYZ-kandidaatbereik bepalen | <0,01 | <0,01 |
| Hiërarchische verfijning en roots bezoeken | 0,20 | 0,16 |
| 2:1-balancering | 2,53 | 2,56 |
| Setdiff oude en nieuwe bladeren | 6,33 | 0,32 |
| Buurrelaties voor afhankelijkheden en staging | 7,11 | 3,35 |
| Grens- en overlapafhankelijkheden koppelen | 16,45 | 13,21 |
| Groepen samenstellen en sorteren | 8,47 | 9,10 |
| Staging voorbereiden, werk ordenen en cache opschonen | 17,31 | 18,96 |
| **Totaal** | **58,41** | **47,67** |

Buurzoekacties zijn uit hun bovenliggende fasen gehaald in deze tabel. De rest bevat ook overhead tussen meetpunten. De overeenkomstige volledige runs besteedden 12,4–16,2 ms op de hoge route en 13,5–14,4 ms op stress aan balancering in hun langzaamste plan. Balans deed daar tot 133.020 vlakaanvragen in vijf rondes bij 4.738 eindbladeren. Verfijning was relatief goedkoop. Bij lokaal plannen deed het langste hoge plan daarnaast 6.898 buurzoekacties voor de graaf en 4.314 voor staging. Het verschil tussen de modi zit vooral in de hoeveelheid werk die synchroon klaar moet zijn vóór streaming verder kan. De lokale publicatiefase buiten de planfase piekte in deze runs bovendien op 9,60 ms.

### Allocaties, GC en hergebruik

Het hoge lokale piekplan alloceerde **15,16 MiB** op de hoofdthread. Buurzoekacties waren goed voor **11,09 MiB**, grensafhankelijkheden exclusief die zoekacties voor 0,68 MiB, groepsvorming voor 0,96 MiB en staging exclusief buurzoekacties voor 1,55 MiB. Op stress was dit 8,81 MiB totaal, waarvan 5,57 MiB voor buurzoekacties, 0,68 MiB voor de overige afhankelijkheden, 0,64 MiB voor groepering en 1,25 MiB voor de overige staging. Verfijning kostte op beide momenten circa 0,48 MiB. Het volledige plan op de hoge route alloceerde circa 0,73 MiB. Balancering gebruikte daarin slechts circa 2,6 KiB en was vooral CPU-werk.

GC-pauze viel in de getoonde pieken samen met 2,54 ms op de hoge route en 1,07 ms op stress, binnen de buurfasen. Over de drie hoge lokale pieken was dit 0,64–3,69 ms. De volledige verticale piekplannen hadden geen gemeten GC-pauze. De teller meet procesbrede GC-pauzetijd. Dit wijst aan wanneer een fase stilstond en kan geen allocerende thread of oorzaak identificeren. De allocatiecijfers meten volume per plan, met een afzonderlijk toekomstig budget voor werkelijk residente metadata.

Op de hoge route bleef **86%** van de bladkeys gelijk over de lokaal herbouwde vluchtselecties. Op stress was dat **65%**. Desondanks zijn de boom, balans en aangevraagde buurrelaties opnieuw berekend. Van de ingeroosterde bricks in de lokale vluchtplannen waren de geldige grids voor respectievelijk **38% en 22%** al beschikbaar. In volledige modus waren die getallen **63% en 45%**, met als noemer een grotere werklijst. Tijdens de complete verticale runs bouwde de huidige synchrone planner 10–20 plannen per run en annuleerde hij geen staging. De lokale Alpine-run annuleerde één van 36 stages. Een staging-annulering vindt hier plaats nadat het plan al is berekend.

De Release-build, `--publication-smoke` en `--volume-smoke` slaagden. De C-Vulkan-resultaten blijven de referentie voor de ongewijzigde renderer.

~~~powershell
$env:VOXELITH_VOLUME_PLAN_TRACE = '1'
dotnet exec bin/Release/net10.0/Voxelith.dll --volume-benchmark tall --volume-lod6 --detail-radius 7 --vertical-radius 5 --lod-horizontal 2048 --lod-vertical 1024 --volume-publication local
~~~

## Voorgestelde architectuur

### 1. De huidige solver op één worker

Maak topologieplanning een functie van wereldgrenzen, instellingen, sectievenster, focus en een onveranderlijke basispartitie. Geef de worker een referentie naar de al voltooide topologie en een klein, onveranderlijk overzicht van gewijzigde keys of een journalpositie. Een snapshot mag dus geen volledige kopie van `active`, `grids` of de tekenlijst per aanvraag vereisen. De worker behandelt alleen brickkeys, face-adjacentie en componentbeschrijvingen. Voxelgeneratie, uploadstatus en resident beheer blijven bij de bestaande eigenaren. Het workerresultaat bevat de nieuwe index, een delta en de werkvolgorde. Mutable `Stage`-entries, counters en GPU-handles blijven hoofdthreaddata.

Label een aanvraag met een aanvraag-ID, instellingsepoch, editrevisie en ID van de daadwerkelijk gepubliceerde topologie. Controleer die identiteit vóór installatie en opnieuw vóór het atomair zichtbaar maken van een groep. Een nieuwere edit mag geometrie of afhankelijkheden nooit oud laten publiceren. Een gewenste cut kan bij een edit wel als topologie herbruikbaar blijven zolang de selectie-invoer gelijk is. Bouw in dat geval een nieuw edit- en buurdeel tegen actuele revisies. Bij gedeeltelijk gepubliceerde groepen is de hybride actieve partitie de enige geldige basis voor volgende transacties.

Houd één plan in uitvoering, één samengevoegde nieuwste aanvraag en hoogstens één voltooid resultaat dat wordt geïnstalleerd. Normale beweging mag een nog bruikbaar lopend plan afmaken. Accepteer het alleen als het plan de veiligheidsmarge rond de actuele camera binnen de bruikbare dekking houdt en de huidige prioriteiten nog voldoende dient. Een relevant deel van het detailvenster moet nog overlappen. Start na stilstand altijd het exacte eindverzoek. Een teleport buiten de dekking, incompatibele instellingen of een ongeldige basispartitie geeft voorrang aan een grove preview. Laat het bestaande beeld staan tot de vervanging geüpload is. Coöperatieve annulering controleert op vaste batchgrenzen. Na meerdere onbruikbare uitkomsten krijgt een grove aanvraag voorrang totdat dekking aan de bestemming beschikbaar is.

De eerste versie plant een lokale delta vanaf een stabiele actieve topologie. Als we later al tijdens een lokale wissel vooruitplannen, kan elke groepspublicatie de basis invalidëren. Meet hoeveel werk daardoor verloren gaat voordat we dat toestaan. De worker kan renderwacht verminderen terwijl totale CPU-tijd of hersteltijd door concurrentie stijgt. Daarom vergelijken we eerst dezelfde solver met dezelfde instellingen in beide transportmodi.

### 2. Begrensd installeren en publiceren

Beperk installatie, revisievalidatie en het opbouwen van de volgende tekenlijst samen voorlopig tot **1 ms per renderframe**. Die tijd geldt over alle streamingupdates binnen dat frame. Bewaar voortgang tussen frames met cursors en geef nabije groepen voorrang. Maak een voltooide databeschrijving zichtbaar met een referentiewissel. Bouw een grote lijst in stappen op voordat die wissel plaatsvindt. Dit geldt ook voor de huidige `RefreshDrawList`, hybride `VolumeCut`-reconstructie en `Prune`. Anders schuift de piek van planning naar acceptatie of publicatie. Vlak voor de wissel volgt een laatste goedkope epoch- en readinesscheck. Bij een wijziging vervalt de voorbereide transactie. Oude GPU-meshes gaan via dezelfde fence-gebonden opruimroute weg.

Gebruik de bestaande limieten van 32.768 bricks, 64 MiB mesh per selectie en 256 MiB voor de arena. Reken planningmetadata apart af. Een compacte buurindex kan maximaal 24 verwijzingen per gebalanceerde brick opslaan. Alleen die indices kosten op de hardste grens circa 3 MiB bij 32-bit indices. Reserveer voorlopig maximaal 16 MiB per plan voor gemeten topologie, indexen, delta en groepsdata samen. Val bij overflow terug op een veilige grove aanvraag en registreer de reden. Verifieer die voorlopige grens eerst met piekresidentie en gelijktijdige snapshots. Reken de planner in de bestaande workerbegroting mee zolang hij draait. Meet met één vrijgemaakte streamingslot hoeveel concurrentie met generatie en meshing ontstaat.

### 3. Verminder de hoeveelheid werk

Gebruik het verschil tussen vorige en huidige rootbox en tussen de per niveau verschoven verfijningsvensters. Bouw veranderde subbomen opnieuw en deel de onveranderde delen. De kolomplanner en sectiestreamer hebben al vensterdelta's voor het bepalen van toegevoegde en verdwenen grenzen. Pas dat principe in XYZ toe met de bestaande volumetrische semantiek. [Kolomplanner](../World/LodStreamer.cs) · [Sectiestreamer](../World/SectionStreamer.cs)

Vervang herhaalde volledige balansscans door een werkfront van gewijzigde bladeren, hun grensburen en buren van nieuwe splits. Zoek voor een overtreding naar een blad dat minimaal twee niveaus grover is. Op een dyadisch raster kan zo'n blad een heel kleiner vlak bedekken. De voorouderzoekactie vanaf één aangrenzende sectie volstaat dan. Een wandeling door een fijnere vlaksubboom blijft nodig voor de daadwerkelijke meshingrelatie. Toets dit apart op grenzen en negatieve coördinaten. Bewaar de camera-gestuurde selectie los van splits die uitsluitend voor balans bestaan. Bij coarsening moeten overbodige oude balanssplits ook kunnen verdwijnen. Laat een te groot of onduidelijk werkfront terugvallen op de volledige solver op de worker.

Bereken een getoucheerde buurrelatie één keer per topologieversie en gebruik die zowel voor afhankelijkheden als voor meshstaging. Deel ongewijzigde face-indexen. De cache bevat keys of compacte indices en houdt geen verouderde voxelgrids of meshes vast. Bouw componenten alleen vanaf de gewijzigde rand plus de transitieve sluiting van overlap en gedeelde grensmeshes. Een aansluiting mag pas buiten die sluiting vallen als de oude en nieuwe face-relatie en relevante gridrevisie gelijk zijn. Grote verbonden componenten blijven atomair.

## Acceptatie en regressies

Voer eerst dezelfde solver synchroon en op de worker uit op identieke snapshots. Vergelijk exact de bladkeys, de zes buursets en de transactionele componenten. Controleer vervolgens de incrementele kandidaat en balans tegen dezelfde volledige solver, inclusief terugschakelen en gecumuleerde delta's. Bewaar fixtures voor vier grensburen tegen één grover vlak, gemengde lagen aan wereldgrenzen, negatieve Y, lege resultaten en edits aan beide kanten van een gedeeld grensvlak.

Stuur in runtime-tests doelbewust vertraagde en verouderde workerresultaten naar de installatiestap. Varieer de volgorde van uploads, cameraomkeringen en teleports terwijl een groep gereed is. Controleer in elk gepresenteerd frame overlap, gaten in gedeelde dekking, effectieve 2:1, actuele buurmeshes en fence-gebonden levensduur. Toets ook liveness. Een stilstaande camera moet uiteindelijk de exacte doelcut bereiken en de wachtrij moet op lange snelle routes begrensd blijven. Herhaal de Vulkan-verificatie, de zichttest en de publicatiesmoke voor alle planner- en publicatiecombinaties die we willen vrijgeven.

## Voorgestelde benchmarkmatrix

Behoud de zestien C-configuraties als historisch ijkpunt. Draai per kandidaat vijf herhalingen per configuratie van dezelfde acht routes met beide publicatiemodi. Begin met de hoge verticale route, de stressroute en Alpine 15 × 15. Toets achtereenvolgens synchroon, dezelfde volledige solver asynchroon, en asynchroon met incrementele deltas. Wissel de volgorde tussen gepaarde runs. Gebruik per proces dezelfde Release-build, seed, resolutie, culling, present mode, zichtvensters, camera's en edits. Draai naast de oorspronkelijke route een proef van minstens 60 seconden met herhaalde omkeringen om zeldzame uitschieters te meten. Houd de diepste debug- en validatiemeting apart van de prestatieruns. [C-matrix](benchmarks/2026-12-01-volume-publication/README.md)

Rapporteer FPS, p50, p95, p99, p99,9 en maximum per run en ook de spreiding tussen runs. Meet het aantal frames boven 16,67 ms met afzonderlijke tijden voor planning, installatie, publicatie en wachten op GPU of presentatie. Registreer aanvraag-tot-plan, plan-tot-installatie en aanvraag-tot-dekking apart. Splits verworpen workerplannen, geannuleerde staging en hergebruikte topologieën. Voeg volledig herstel, edit-to-present, upload-to-present en grids en uploads per seconde toe. Registreer managed allocaties, GC-pauzes, topologie- en snapshotresidentie, actieve en gestagede payload, arena en piekqueue. Vergelijk zowel absolute waarden als gepaarde verschillen.

De voorlopige acceptatiegrens is geen plan-gerelateerde frames boven 16,67 ms op de drie zwaarste routes in vijf herhalingen, met een installatiebudget van 1 ms en behoud van dekking. Gebruik voor streamingdoorvoer, herstel en edit-to-present voorlopig een marge van 10% op de mediaan van gepaarde runs tegenover C. Herzie die marge wanneer de nieuwe metingen de natuurlijke variatie kwantificeren. De allocator, bezettingsaggregatie, materiaalrepresentatie en belichting vallen buiten deze wijziging.
