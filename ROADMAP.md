# Voxelith roadmap

Voxelith is een herbruikbare C#-engine voor procedurele en bewerkbare voxelwerelden. De technische demo verkent invoer, lokale voxelbewerking en kilometers zichtafstand op de RTX 2070 SUPER. Het uiteindelijke spel is nog open.

## Startpunt voor de volgende sessie

| Onderdeel | Huidige stand |
| --- | --- |
| Referentieproef | Gekleurde puntlichten in een aparte interactieve hal. Een begrensde lijst en één Vulkan-uniformbuffer laten bronnen bewegen zonder remeshing. [Ontwerp](docs/puntlichten.md) · [GPU-vergelijking en beeldcontroles](docs/benchmarks/2026-12-02-puntlichten/README.md) |
| Textuurreferentie | Ondoorzichtige textures per zijde, wereldvaste herhaling en sRGB-mipmapping op beide renderpaden. [Beelden en benchmark](docs/benchmarks/2026-12-02-textures/README.md) |
| Verificatie | `--incremental-volume-smoke` vergelijkt cuts, bladdelta’s, buren en groepen over 216 snapshots. De 160 gepaarde vergelijkingsruns en de stresstest van 63 seconden behielden de planningstabiliteit uit D1. [Meetmatrix](docs/benchmarks/2026-12-01-incremental-volume-planner/matrix.csv) |
| Alpine-hoogtevlucht | De camera stuurt LOD-verfijning ook boven en onder de wereld. Voxelresidentie eindigt bij de wereldgrens. [Reproductie op `99e2e75`, correctie en GPU-dieptemetingen](docs/benchmarks/2026-12-02-alpine-hoogtevlucht/README.md) |
| Huidige bouw | .NET 10, Silk.NET en Vulkan 1.3. Zonder materiaalcatalogus gebruiken nieuwe ondiepe werelden v1 en standaard kolomstreaming. Vertical start dan met v2 en volumetrische LOD 0–6. V3-kopieën behouden hun schema op beide renderpaden. Volumetrische standaard is `incremental + full` met GPU-frustumculling op ondersteunde hardware. |
| Huidige grenzen | Een verre teleport kan wachten op de eerstvolgende grove dekking. Installatie heeft een doelbudget van 1 ms per renderframe. De benchmarks registreren de daadwerkelijke overschrijdingen. |
| Kwaliteitskeuze | De tweede proef vond bij vergelijkbare driehoeken en bytes vooral winst op Flat. Op Hills, Alpine en Vertical bood de geschatte foutreductie gemiddeld geen voordeel boven celgrootteprioriteit. De interactieve demo behoudt afstandsgestuurde LOD. [Besluit en meetgegevens](docs/benchmarks/2026-12-01-volume-split-gain/README.md) |
| Voxel-AO | De [eerste proef](docs/benchmarks/2026-12-02-voxel-ao/README.md) is de visuele referentie. In 24 streamingruns bleef de p99 tijdens de AO-vlucht 1,95–3,15 ms. De geometriekosten waren het hoogst op Alpine. |
| AO op 2.048 × 512 | Zestien gepaarde runs op 3440 × 1420. Groot Alpine bereikte met AO 51,58 MiB actieve meshpayload in een arena van 128 MiB. In het binnenste van Vertical begrenst het bronbudget een aanvraag van 49 tot 48. [Acceptatie en beperkingen](docs/benchmarks/2026-12-02-ao-acceptatie/README.md) |
| Acceptatie AO | De technische AO-mijlpaal is geaccepteerd in `c21f5ee`. AO blijft opt-in. |
| Wereldverlichting | De gewone volumetrische demo heeft sessiegebonden puntlichten, 32 geselecteerde bronnen als standaard, acht als goedkoop profiel en een limiet van 64. De open-terreinproef vergelijkt lijstwissels en zichtbare bijdragen met alle 128 of 512 lampen. [Uitkomst en meetmatrix](docs/benchmarks/2026-12-02-wereldlichten/README.md) |
| Ruimtelijke lichtselectie | CPU-proef met schermtegels van 16 en 32 pixels afgerond. De globale lijst blijft het interactieve profiel. Met 512 kleine verspreide lampen behield de tegelproef alle gemeten directe bijdrage. De dichte nederzetting vulde op ultrawide elke 32-pixeltegel boven budget 32. De aansluitende clusterproef is hieronder vastgelegd. [Ontwerp](docs/tiled-forward.md) · [Meetmatrix](docs/benchmarks/2026-12-04-tiled-forward/README.md) |
| Clustered forward lighting | Afzonderlijke CPU-proef afgerond met lineaire en logaritmische schijven, lokale prioritering, bitsets en gepakte indices. Het beeld van de dichte nederzetting verbetert bij gelijk budget. De gemeten kosten van lijstbouw en het verlies bij samenvallende bronnen rechtvaardigen behoud van de globale lijst als interactief profiel. Verdere optimalisatie van lichtselectie is geparkeerd. [Kwaliteits- en prestatiemetingen](docs/benchmarks/2026-12-04-clustered-forward/README.md) |
| Puntlichtschaduwen | De volumetrische renderer ondersteunt één aangewezen lamp, standaard zes gecachte D32-vlakken van 256². **H** wisselt in dezelfde scène tussen het schaduwvrije en het beschaduwde beeld. Gepubliceerde delen van een onvolledig lichtvolume blijven occluderen. De bewerkbare kamer, de Alpine- en Vertical-vluchten en de Vulkan-regressies vormen de technische acceptatie. Bjorn heeft de interactieve schaduwen van checkpoint `98f4549` op 4 december 2026 ook handmatig geaccepteerd. GPU-DDA is geparkeerd. [Proef en ontwerp](docs/puntlichtschaduwen.md) · [Integratie en meetresultaten](docs/benchmarks/2026-12-04-interactieve-puntlichtschaduwen/README.md) |
| Wereldtijd, zon en dag-nachtcyclus | Afzonderlijke Vulkan-proef op Alpine en een bewerkbare hut. Twee orthografische kaarten van 512² over 128 voxels zijn het uitgangspunt voor visuele beoordeling. Het aantal kaarten, de resolutie en de afstand zijn afzonderlijk gemeten. Bjorn heeft de zonlichtproef van checkpoint `87e9c24` technisch en handmatig geaccepteerd. [Ontwerp](docs/zonlichtproef.md) · [Meetverslag en bediening](docs/benchmarks/2026-12-04-zonlicht/README.md) |
| Zonlicht in de volumetrische wereld | `--sun` opent nieuwe en bestaande werelden met een sessieklok, daghemel en richtingslicht. Het interactieve profiel gebruikt twee gecachte kaarten van 1024² over 128 voxels en controleert de blokkade van de zonnestraal aan voxelranden. Na Bjorns Alpine-test van `1f43194` meet de regressie ook samenhangende helderheidswisselingen op rots en gras. Bjorn heeft het voxelprofiel van `9a6752e` op Alpine handmatig geaccepteerd. Alleen de buitenrand van de grote bewegende zonneschaduw trilt nog licht. [Vervolgonderzoek en vergelijking](docs/benchmarks/2026-12-04-zonschaduw-voxelranden/README.md) Absolute dagnummers, tijdsgebeurtenissen en lichttransport naar binnenruimten zijn toekomstige uitbreidingen. [Verificatie en meetmatrix](docs/benchmarks/2026-12-04-wereldzon/README.md) |
| Volledige camera-relatieve terreinrendering | Afzonderlijke toekomstige mijlpaal. Breng terreinprojectie, frustumculling, AO en diepteprobes over op één gesplitste cameraoorsprong, met pariteit tussen CPU-culling, GPU-culling en directe draws. Test subvoxelbeweging op beide tekens rond 2²⁰ en 2²⁵, inclusief gemengde LOD-grenzen, textuurcoördinaten en het kruisvizier. De oorspronkelijke float-projectie had bij ±2²⁵ in de hal nul terreindieptemonsters; de camera-relatieve lichtrecords behielden hun fractie. [Precisieproef](docs/benchmarks/2026-12-02-puntlichten/README.md) |

Checkpoint `180192b` houdt het native venster tijdens het opruimen van invoer en Vulkan-resources in leven. De exacte oorzaak van de oorspronkelijke incidentele `0xC0000374` blijft onbewezen. [Diagnoseverslag](docs/vulkan-shutdown-diagnostics.md)

Starten en de smoketest uitvoeren staat in de [README](README.md). Zie voor het huidige terrein, de meshing en de renderer respectievelijk [Terrain.cs](World/Terrain.cs), [Mesher.cs](World/Mesher.cs) en [Graphics](Graphics/).

## Architectuurkeuzes

- **C# voor de engine, shaders voor GPU-werk.** We beginnen met compacte aaneengesloten buffers en meten allocaties op de hete paden. Voor een eventueel C++-experiment kiezen we één gemeten CPU-bottleneck en vergelijken we dezelfde input, inclusief interopkosten.
- **De werelddata bepaalt wat er staat.** Meshes en LOD zijn afgeleide data. Een edit verandert eerst de voxeldata. Alleen jobs met de actuele revisie mogen hun resultaat publiceren. Vulkan-resources blijven leven zolang ingediend GPU-werk ze kan gebruiken.
- **Variatie loopt via interne contracten.** De oude generatoren leveren deterministische kolommen via een adapter. Sectiegeneratoren kunnen absolute coördinaten binnen eigen verticale grenzen bemonsteren. Materiaalrang volgt de negen historische identiteiten en daarna ordinale sleutelsortering. Het register en v3 verwerken brede handles. Een nieuwe wereld met een expliciete materiaalcatalogus gebruikt v3. De oude schema’s accepteren uitsluitend representeerbare edits.
- **Sparse opslag per sectie.** Onbekend, bekend leeg, homogeen gevuld en gemengd zijn afzonderlijke toestanden. Gemengde secties gebruiken 1–12 bits per voxel en een lokaal palet, of een dichte uint-array vanaf 2.560 waarden. Lege en homogene secties gebruiken uitsluitend inline opslag.

## Mijlpalen

### 1. Nulmeting op het bestaande prototype

**Afgerond op 29 november 2026.** De [uncapped nulmeting](docs/benchmarks/2026-11-29-uncapped-v2/README.md) is de referentie voor streaming. Daar staan de tien runs, GC-registratie en editkosten per aantal betrokken chunks. Herhaal de reeks met `./Benchmarks/Run-BenchmarkSuite.ps1`. De eerdere [FIFO-nulmeting](docs/benchmarks/2026-11-29-terrain-baseline-v1/README.md) blijft beschikbaar als historische vergelijking.

- Maak één vaste camera- en editroute rond seed 1337 die zonder handmatige invoer kan worden herhaald. Laat de route stilstaan, vliegen en zowel binnen een chunk als op een grens editen.
- Schrijf per run de buildidentificatie, seed, resolutie, GPU en driver, presentatiemodus, routeversie, opwarmtijd en meetduur weg. Leg de ruwe frametijden en de samenvatting vast. Meet p50, p95 en p99, aantal frames boven 50 ms, allocaties en beschikbare tijdmetingen voor generatie, meshing, upload en rendering. Maak bij GPU-metingen duidelijk welke tijd een GPU-timestamp meet en welke tijd aan de CPU-kant zit.
- **Klaar wanneer** twee runs van dezelfde commandoregel dezelfde route en edits afspelen, resultaatbestanden opleveren en een Release-nulmeting op de RTX 2070 Super is vastgelegd. De bestaande smoketest blijft apart beschikbaar.

### 2. Chunkstreaming en begrensde verwerking

**Afgerond op 29 november 2026.** De eerste streaming-implementatie gebruikt revisies om verouderde workerresultaten te verwerpen en een sparse wijzigingskaart om sessie-edits bij herladen toe te passen. De [streamingvlucht](docs/benchmarks/2026-11-29-streaming-v1/README.md) geeft de meettraces en limieten. Gebruik `--stream-smoke` voor snelle cameraverplaatsingen en overlappende grensbewerkingen.

- Ontkoppel wereldcoördinaten van de huidige vaste array. Test mapping met negatieve coördinaten en op sectiegrenzen. Houd actieve secties rond de camera bij en geef verder werk lagere prioriteit. Stel limieten in voor in-flight jobs, uploads per frame en resident geheugen.
- Breng remeshing naar workers met consistente voxeldata en een revisie per job. Prioriteer de eigen chunk en directe buren na een edit. Verwerk uitstroom en snelle cameraverplaatsing zonder oude resultaten terug te zetten of buffers vrij te geven die de GPU nog gebruikt.
- **Klaar wanneer** de camera meerdere keren buiten het oorspronkelijke terrein en terug kan vliegen, actieve buffers en wachtrijen hun ingestelde limieten respecteren en snelle edits op een laadgrens de juiste buurmeshes opleveren. Gebruik een uitgebreide benchmarkroute en bewaar de oude route voor vergelijkingen.

### 3. Persistente edits en generatorcontract

**Afgerond op 29 november 2026.** Saveformaat v1 bevat alleen de werelddefinitie en sparse wijzigingen per chunk. De writer schrijft tijdelijk naast het doelbestand, flusht de inhoud en vervangt dan de vorige save. De twee ingebouwde generatoren `hills` en `flat` gebruiken hetzelfde laadpad. `--save-smoke` test plaatsing en verwijdering rond een chunkgrens, twee schrijfsessies voor één save, ongeldige metadata en een processtop tussen flush en vervangen. Fysieke stroomuitval is niet getest. Zie [start- en save-instructies](README.md#werelden-opslaan).

- Sla wereldseed, generator-ID en generatorversie op naast gewijzigde voxels per sectie. Leg ook het verwijderen van gegenereerde voxels vast. Genereer ongewijzigd terrein opnieuw en pas de opgeslagen wijzigingen toe voordat een mesh wordt gepubliceerd.
- Maak opslaan bestand tegen een onderbroken schrijfactie. Behoud bij stroomuitval of een schrijfexception de laatst succesvol opgeslagen versie en maak falen zichtbaar. Test een tweede ingebouwde generator via hetzelfde contract.
- **Klaar wanneer** plaatsen en weghalen over een sectiegrens een unload, reload en herstart overleven, een mislukte schrijfactie de vorige geldige save intact laat en beide generatoren via hetzelfde wereldpad draaien.

### 4. Hiërarchische LOD en kilometers zichtafstand

**Afgerond op 29 november 2026.** De interactieve demo combineert detailchunks en hoogtetegels uit een quadtree. De [LOD-meting](docs/benchmarks/2026-11-29-lod-v1/README.md) bevat twee vluchttraces en de controle op meer dan 2 km zichtafstand. De savesmoketest controleert dat opgeslagen oppervlakte-edits ook na een herstart aan grove tegels worden doorgegeven.

De definitieve richting voor dit prototype is kubische voxel-LOD. De zijde verdubbelt per niveau op X, Y en Z. Grove voxels worden afgeleid uit bezetting per volume en gebruiken dezelfde greedy mesher als het detailterrein. Hysterese houdt een actieve splitsing langer vast wanneer de camera rond een LOD-drempel beweegt. De historische LOD- en cullingmetingen gebruikten een hoogteveld. Nieuwe resultaten registreren `LodRepresentation = cubic-voxels`.

De [materiaalvergelijking](docs/benchmarks/2026-11-29-surface-materials/README.md) vergelijkt volumemateriaal met oppervlaktebewuste materiaalkeuze per zijde. Vlakken krijgen hun materiaal uit blootgestelde bronvoxels. De renderer gebruikt inmiddels een intern register met byte-ID's en kleuren per vlak.

- Start met volle resolutie dichtbij en één grover LOD-niveau op afstand. Voeg daarna alleen niveaus toe die het zichtbereik vergroten binnen het gemeten geheugen- en framebudget. Kies de overgangsafstand en de geometrie op niveaugrenzen aan de hand van een vaste testroute.
- Werk grovere meshes bij wanneer een edit hun brondata verandert. Controleer de overgangen bij steile hellingen, snelle beweging en terugvliegen naar een eerder bewerkte plek. Leg afzonderlijk vast vanaf welke afstand en met welke resolutie terrein zichtbaar is.
- **Klaar wanneer** de vliegroute 2 km terrein op afstand laat zien, een zichtbare terreinaanpassing over een LOD-overgang behouden blijft en terugvliegen de correcte voxels in volle resolutie toont. Meet daarbij frametijden en geheugengebruik.

### 5. GPU-driven rendering

**Afgerond op 29 november 2026.** De [cullingvergelijking](docs/benchmarks/2026-11-29-gpu-culling/README.md) meet directe draws zonder culling, CPU-frustumculling en Vulkan compute met multi-draw indirect op dezelfde gedeelde vertexopslag. GPU-culling verlaagt de CPU-tijd voor terreincommando's. CPU-culling blijft de standaard op basis van p99 op deze route.

- Meet CPU-frustumculling en draw submission op dezelfde LOD-route. Vergelijk die referentie met compute-gebaseerde frustumculling en indirecte draws bij identieke instellingen en vergelijkbare zichtbare geometrie.
- Controleer het featurepad bij opstarten, valideer buffersynchronisatie en vergelijk zichtbaarheid aan de randen van het beeld. Overweeg occlusion culling als overdraw of het aantal ingediende draws daarna aantoonbaar een probleem blijft.
- **Klaar wanneer** het indirecte pad hetzelfde terrein zichtbaar houdt en er een vergelijking is van CPU-tijd, GPU-tijd en p99-frametijd. Die meting bepaalt welk pad de standaard wordt.

### 6. Generieke engine en technische demonstratie

| Onderdeel | Verantwoordelijkheid |
| --- | --- |
| `World/` | Voxelopslag en edits, streaming, revisies, quadtree, greedy meshing, LOD-aggregatie, registers en het opslagformaat. |
| `Graphics/` en `Shaders/` | Vulkan-buffers, CPU- en GPU-culling, tekenen, geometrie- en frametijdmetingen. De renderer krijgt de wereldhoogte en het kleurenpalet aan de grens van de applicatie. |
| `Demo/` | Camera, invoer, instellingen, plaats- en verwijderbediening, samenstelling van materialen en generatoren. Bergen, grotten, bomen en biomen horen bij de generator. |
| `Benchmarks/` | Vaste camera- en editroutes, metingen en verificatie. De bestaande routes houden `hills`; `--alpine-benchmark` gebruikt de afzonderlijke Alpine-route. |
| `Tests/` | Fixtures voor detail- en LOD-geometrie, plannervergelijking, determinisme, streaming en saves. |
| `Program.cs` | Koppelt de demo, commandoregel, renderer en benchmarks aan elkaar. |

Speelkeuzes volgen pas wanneer er een spelconcept is. Verdere optimalisatie van volumetrische generatie en LOD volgt uit metingen van de complexe route. De interne registers geven een uitbreidingspunt voor nieuwe werelden en materialen.

De eerste Alpine-vluchten op de RTX 2070 SUPER haalden bij 7 × 7, 17 × 17 en 37 × 37 detailchunks respectievelijk ongeveer 2,6, 2,8 en 4,8 ms p99. De hoogste gemeten meshpayload was circa 98,5 MiB bij 37 × 37. Gebruik dezelfde route en instellingen voor volgende vergelijkingen. De oudere `hills`-resultaten blijven een aparte referentie met hun eigen route.

### 7. Driedimensionale detailsecties en verticale streaming

1. **Detailopslag.** Adresseer 16³-secties in X, Y en Z en bouw greedy meshes met zes buurvlakken. Publiceer de sectiemeshes voorlopig gezamenlijk per XZ-kolom en verwerp verouderde resultaten na edits en buurwijzigingen.
2. **Compatibiliteit.** Vergelijk Hills, Flat en Alpine met de dichte referentie op voxelniveau en zichtbare vlakdekking. V1-offsets vertalen verliesloos naar sectieadressen. Zie de [sectiemeting](docs/benchmarks/2026-11-30-vertical-sections/README.md) voor de vergelijking op de bestaande routes.
3. **Verticale streaming. Afgerond.** De sectiestreamer gebruikt verticale hysteresis, begrensde worker- en publicatiebudgetten en afzonderlijke registratie voor data en meshes. Queries en meshing behandelen onbekende secties expliciet. De deterministische wereld `vertical` gebruikt v2. [Savecontract en benchmark](docs/vertical-streaming.md)
4. **Volumetrische LOD. Afgerond.** De XZ-quadtree combineert met onafhankelijke verticale bricks. Een atomair gepubliceerde volumeselectie houdt oude dekking zichtbaar totdat de vervangende cut klaar is. Greedy meshing gebruikt één eigenaar per blootgesteld grensvlak op alle zes zijden. [Ontwerpbeslissingen en metingen](docs/volumetric-lod.md)

Error-based LOD is geparkeerd na twee kwaliteitsproeven. Afstand bepaalt de interactieve selectie. De materiaalproef heeft opslag, meshing, stemkosten en shaderomvang gekwantificeerd. Bij integratie volgen routevergelijkingen voor streaming, edit-to-present en GPU-tijd. [Ontwerp en acceptatievolgorde](docs/materiaalregister-en-opslag.md)

## Voorgestelde prestatiedoelen

Eerste meetdoel voor de volledige proof of concept is 1920 × 1080 op de RTX 2070 Super, met 2 km horizontale zichtafstand op grovere LOD-niveaus. Gebruik een vaste route met snelle vlucht en edits. Meet native resolutie en vermijd een frameratecap bij de meting, of leg de presentatiemodus en de cap vast als die de uitvoering begrenzen.

| Metriek na opwarmen | Voorlopig doel |
| --- | --- |
| Mediaan frametijd | ≤ 16,7 ms |
| p99-frametijd | ≤ 25 ms |
| Frames boven 50 ms | 0 tijdens de vaste vlieg- en editroute |
| Geheugen en wachtrijen | Blijven binnen ingestelde limieten bij een langere heen-en-terugvlucht |

Dit zijn startwaarden voor de discussie na de eerste nulmeting. Leg een wijziging van het doel vast met de reden, gebruikte route en bepalende meting. Eerste open keuzes zijn sectiehoogte, geheugengrenzen, LOD-methode en het saveformaat. Ze worden concreet in de mijlpaal waarin we ze kunnen testen.

## Doorwerken in een nieuwe chat

1. Open de README en dit startpunt. Bekijk `git status --short` en recente commits om te bepalen welke wijzigingen al in de code staan.
2. Pak de eerstvolgende taak uit het startpunt. Controleer de betrokken code en draai de relevante test of benchmark om de actuele stand te bevestigen.
3. Werk na een mijlpaal de stand en de eerstvolgende taak bovenaan bij. Zet een belangrijke ontwerpwijziging onder Architectuurkeuzes met de reden of de meting waarop die rust. Noteer bij testresultaten of ze uit een geautomatiseerde test of een handmatige playtest komen.
4. Bewaar afgeronde mijlpalen als Git-checkpoints. Voeg bij een meetmijlpaal de gebruikte opdracht en de vindplaats van het resultaat toe. Zo kunnen we bij een regressie terug naar een bekende codeversie en dezelfde route opnieuw draaien.
