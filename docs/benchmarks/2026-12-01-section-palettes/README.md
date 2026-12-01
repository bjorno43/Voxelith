# M2 — lokale paletten in de sectiestreamer

De vaste proef met 336 secties reproduceert de eerdere besparing van **76,0%**. De gemengde secties kosten samen 134.948 bytes aan paletten en indices tegenover 561.152 bytes aan M1-voxelarrays. De 1.376.256 voxels zijn gecontroleerd tegen de generator op absolute coördinaten. Alle 120.318 vertices komen inclusief positie, volgorde en materiaal overeen met de onafhankelijke greedy referentie. [Vaste fixtures](fixtures.txt) · [Oorspronkelijke proef](../2026-12-01-material-storage/README.md)

## Opslag en verwerking

De streamer houdt onbekend, bekend leeg, homogeen en gemengd uit elkaar. Leeg en homogeen bewaren alleen een handle in de sectiewaarde. Bij twee tot 2.559 materialen kost een gemengde sectie `4k + 512b` bytes arraypayload voor `k` handles en `b = ceil(log₂ k)`. Bij 2.560 waarden is deze payload gelijk aan 16.384 bytes. Vanaf daar gebruikt de sectie één dichte uint-array. Dit omslagpunt volgt de afgesproken payloadvergelijking. Vlak onder het omslagpunt kan de tweede arrayheader het kleine payloadvoordeel opheffen.

Een wijziging naar een bestaande kleur deelt het palet zolang de oude kleur nog voorkomt. Alleen de gepakte indices worden gekopieerd. Vervanging van de laatste voxel van een kleur door een nieuwe kleur kan juist de indexstroom delen. Een breedteovergang hercodeert één sectie. Het zoeken naar de laatste gebruiker van een index kost in het ongunstigste geval een sectiescan. Er is geen resident histogram nodig. Dezelfde opslag bedient de sectiestreamer, het kolompad en de detailbricks van de volumetrische renderer. Een v3-save bewaart de sparse edits op sleutel zoals in M1.

De mesher leent per taak een buffer voor de centrale 16³ voxels en zes randvlakken. In de opgeloste tokenruimte is nul altijd lucht. Een lokale paletindex nul kan dus gewoon steen voorstellen. Historische handles hebben een directe bytevertaling. Brede handles krijgen een gezamenlijke vertaling voor alle zeven invoeren. Bij het 256e verschillende vaste materiaal promoveert de taak naar ushort. Een bezettingsmasker per rij levert de blootgestelde voxels voor dezelfde greedy rechthoeken. Het volumetrische pad bewaart de uitgiftevolgorde van binnenvlakken en buitenvlakken. De 16-byte vertex en het interactieve bereik 0–8 blijven het contract voor M2.

## Routes op de RTX 2070 SUPER

De meting gebruikt per versie twee afzonderlijke Release-processen per wereld. Seed 1337, 1920 × 1080, GPU-frustumculling, incremental + full, detailvensters 3/3, horizontaal 2.048 en verticaal 512 voxels. De bestaande routes omvatten opbouwen, vier bewerkingen, negen seconden vlucht en herstel bij de startcamera. De zestien volledige samenvattingen bevatten ook geometrie, arena, planner en uploadtijden. [Alle routegegevens](routes.csv) · [Oorspronkelijke JSON per proces](route-summaries.zip)

Beide waarden in een cel volgen de volgorde M1 / M2. De residentietabel toont het gemiddelde van beide runs na volledig herstel op dezelfde camera. De LOD-cache kan afhankelijk van de workerplanning nog extra grids bevatten.

| Wereld | Voxelpayload primaire secties (B) | Besparing | Sectiemetadata incl. LOD-cache (B) | Totale sectieopslag incl. LOD-cache (B) |
|---|---:|---:|---:|---:|
| Flat | 200.704 / 50.764 | 74,7% | 18.916 / 27.196 | 459.236 / 140.120 |
| Hills | 356.352 / 83.644 | 76,5% | 20.920 / 30.844 | 803.256 / 214.256 |
| Alpine | 462.848 / 156.744 | 66,1% | 23.408 / 35.852 | 1.055.600 / 384.112 |
| Vertical | 57.344 / 10.892 | 81,0% | 47.024 / 64.834 | 206.768 / 98.528 |

Onderstaande waarden zijn het gemiddelde van de twee runpercentielen en de doorvoer per route. De editmediaan omvat voor iedere versie alle acht bewerkingen.

| Wereld | Secties/s | Frametime p99 (ms) | Frametime p99,9 (ms) | Edit-to-present mediaan (ms) |
|---|---:|---:|---:|---:|
| Flat | 196,0 / 196,3 | 1,69 / 1,46 | 2,13 / 2,17 | 5,74 / 7,10 |
| Hills | 196,4 / 196,6 | 1,63 / 1,75 | 2,44 / 2,40 | 5,90 / 9,36 |
| Alpine | 260,6 / 260,8 | 1,86 / 1,80 | 2,66 / 2,62 | 7,42 / 8,93 |
| Vertical | 389,0 / 388,8 | 2,25 / 2,11 | 3,55 / 3,52 | 6,88 / 9,35 |

| Wereld | Generatie (µs/sectie) | Inpakken (µs/call) | Uitpakken M2 (µs/mesh) | L0-meshtaak incl. uitpakken (µs) | Procesallocaties (MiB) |
|---|---:|---:|---:|---:|---:|
| Flat | 20,5 / 22,3 | 1,0 / 6,7 | 69,6 | 151,5 / 88,5 | 457,6 / 440,7 |
| Hills | 34,5 / 37,5 | 2,5 / 11,4 | 67,8 | 237,2 / 178,7 | 639,6 / 620,9 |
| Alpine | 151,1 / 162,4 | 3,3 / 13,3 | 63,3 | 315,4 / 306,6 | 876,8 / 856,2 |
| Vertical | 56,4 / 65,0 | 6,2 / 7,0 | 33,3 | 76,0 / 74,3 | 1209,5 / 1174,7 |

De streamer hield de doorvoer op alle vier routes binnen één sectie per seconde van M1. De editmediaan ging op alle vier omhoog, het meest op Hills. Daar steeg de mediaan van 5,90 naar 9,36 ms terwijl de gemiddelde L0-meshtaak korter werd. Het interval eindigt bij de eerste succesvolle Vulkan-presentatieaanroep met de gewijzigde mesh. Het omvat ook wachten op planning, remeshing van buren en upload. Deze meting isoleert de oorzaak van het verschil in editlatency niet.

De bytes voor residentie in rust tellen de sectie- en kolomindex op werkelijke capaciteit, de editdictionaries, de inline sectiewaarde in iedere gecachete LOD-grid en alle unieke detailarrays inclusief paletten, headers en uitlijning. Dit is een telling na herstel, buiten de gemeten frames. De aparte piektellers in de CSV volgen de primaire sectieopslag tijdens het streamen. Afzonderlijke pieken kunnen op verschillende frames vallen. Grove LOD-vlakdata, plannermetadata en GPU-arena hebben hun eigen tellers in de JSON. Het rapport schrijft de sectiebesparing uitsluitend toe aan de gemeten opslag.

De x64-sectiewaarde groeit van 16 naar 24 bytes en een Dictionary-slot van 40 naar 48 bytes. Een arrayheader kost 24 bytes. Historische meshtaken gebruikten in M2 samen maximaal 47.360 bytes herbruikbare managed buffers bij acht gelijktijdige leases. De scratchpool bewaart maximaal twintig buffers. Op de stack gebruikt de nieuwe meshkern 6.928 bytes aan maskers bij byte of 12.560 bytes bij ushort. De M1-interieurmesher gebruikte 24.576 maskerbytes bij een gemengde sectie en alloceerde extra randmaskers. De M2-generatoren voor losse historische secties gebruiken een tijdelijke 4 KiB stackbuffer. Een asynchrone buurtsnapshot omvat zeven sectiewaarden en een vlag, op x64 samen 176 bytes. De backing-arrays blijven gedeeld.

De fasetijden zijn geaccumuleerde wandtijd van de betrokken worker gedeeld door zijn aantal calls. Genereren omvat inpakken. Meshen omvat het uitpakken en de uitvoerarrays van een niet-lege L0-brick. Optellen zou werk dubbel tellen. De M1-packfase classificeerde en behield een bestaande byte-array. M1 had geen aparte uitpakfase. Allocaties per fase en voor het hele proces staan in de CSV. Twee herhalingen geven een vergelijking van deze routes op één machine. Een verschil in een frametijdstaart of vier individuele edits per run is geen algemene snelheidsclaim.

## Brede handles en hoge diversiteit

De synthetische wereld heeft 64 aangrenzende secties, een negatieve oorsprong en tien verschillende materiaaldiversiteiten tot 4.096 per sectie. De 57 gemengde secties kosten samen 503.312 bytes tegenover 933.888 bytes voor dichte uint-opslag, een besparing van 46,1%. De primaire sectieopslag inclusief metadata kost 510.712 bytes. Bij 2.559 en 2.560 waarden zijn de payloads 16.380 en 16.384 bytes. Bij 4.096 waarden behoudt de sectie die laatste omvang. [Layouts, fasetijden en allocaties](diversity.json)

De zes buurvlakken tellen mee voor de tokenbreedte. Daardoor vroegen 63 van 64 taken ushort. Elke passage leverde 32.201 quads en dezelfde materiaalchecksum op. Eén opgewarmde worker hield 157.080 managed bytes vast, inclusief de omgekeerde vertaling, dictionary en beide tokenbuffers. Alle vijf warme passages gebruikten nul nieuwe managed bytes voor de meshtaken met een tellende CPU-uitvoer. De eerste opbouw van de brede wereld alloceerde circa 5,53 MB op de generatieworker, grotendeels voor tijdelijke paletdictionaries en de definitieve arrays. Dit is een aandachtspunt voor toekomstige generatoren met brede materialen.

In de copy-on-write-proef bleven 129 versies van één sectie tegelijkertijd leesbaar. De 128 wijzigingen alloceerden 68.608 bytes, precies 536 per wijziging voor een nieuwe 512-byte indexstroom en arrayheader. De array van versiewaarden had daarnaast 3.096 bytes payload. Oude en nieuwe versies bleven hetzelfde tweekleurenpalet delen.

## Verificatie en reproductie

`--section-palette-smoke` controleert iedere kardinaliteit 1–4.096 op elke voxelpositie, alle breedteovergangen, dichte opslag, undo, één oude workersnapshot tijdens edit en eviction, en een v3-schijfroundtrip met negatieve coördinaten en hoge handles. Een onafhankelijke rastertest vergelijkt de uitgestuurde quads met blootgestelde eenheidsvlakken, materiaal en winding op alle zes zijden. Ook uitsluitend een nieuwe handle in één buurvlak kan de promotie naar ushort afdwingen.

De sectie-, verticale, Alpine-, volume-, planner-, publicatie-, async-, incrementele en beide savesmoketests zijn geslaagd. De Release- en QualityPilot-builds gaven nul fouten en waarschuwingen. Met Khronos-validatie 1.4.369 en synchronisatievalidatie bevestigde de loader de laag voor instance en device bij `--smoke`, `--stream-smoke` en de volumetrische zichtproef. Er verschenen nul validatiefouten, waarschuwingen of VUID's. GPU-diepte bevestigde 58 axiale en 178 diagonale LOD 6-pixels op 2.056–2.096 voxels. [Verificatie-uitvoer](verification.txt) · [Validatie-instellingen](../../vulkan-shutdown-diagnostics.md)

~~~powershell
dotnet build -c Release
dotnet exec bin/Release/net10.0/Voxelith.dll --section-palette-smoke
dotnet exec bin/Release/net10.0/Voxelith.dll --section-palette-study
./Benchmarks/Run-SectionPaletteRoutes.ps1 -OutputDirectory artifacts/benchmarks/m2-repeat
~~~

Voor de M1-vergelijking is een aparte kopie van `869c396` gebouwd met uitsluitend de [gecomprimeerde meetpatch](m1-counters.patch.gz). Pak die uit en pas hem met `git apply` toe in een losse M1-checkout. Geef de gebouwde DLL aan hetzelfde routescript via `-Binary`. De routeprocessen gebruiken normale tiered compilation. De afzonderlijke CPU-fixtures draaiden met `DOTNET_TieredCompilation=0`. Brede handles zijn tot aan CPU-quaduitgifte en saveherstel geverifieerd. De grove materiaalstemming en brede GPU-materiaaltabel horen bij M3.
