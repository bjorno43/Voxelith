# M3 — brede materialen van voxel tot framebuffer

V3-werelden kunnen brede materialen plaatsen, verwijderen, streamen en opnieuw openen. De sectie, editlog en LOD-stemming gebruiken de 32-bit identiteit van het materiaal in deze sessie. De save bewaart de sleutel. Bij het maken van een quad vertaalt de mesher de identiteit naar het GPU-slot van het bevroren wereldregister. Twee ontbrekende sleutels blijven daardoor apart bewerkbaar en herstelbaar, terwijl één ondoorzichtige magenta tabelrij volstaat voor hun weergave. [Interactieve start en bediening](../../../README.md) · [Saveformaat en conversie](../../saveformaat-v3.md)

## Aggregatie en opslag

Bezetting, ankerraster, de correctie voor reeds bemonsterde edits en het zoeken naar blootgestelde oppervlakken volgen dezelfde regels als M2. Elk van de zes vlakken krijgt zijn eigen winnaar. Bij evenveel stemmen wint de laagste globale rang. De twee stemverzamelingen voor blootstelling en terugval hebben elk 32 inline paren op de workerstack. Alleen extra identiteiten vereisen een spilldictionary. Een mod met duizenden definities vergroot de stemarrays van een cel niet. De historische kolomgeneratoren leveren hun oorspronkelijke bytegegevens. Een sectiegenerator kan rechtstreeks 32-bit materiaalhandles leveren. Beide wereldpaden verwerken brede edits.

De volumetrische grids pakken de zes opeenvolgende vlakidentiteiten per cel in pagina’s van 4.096 waarden. Elke pagina kan homogeen, gepaletteerd of dicht zijn. Zo deelt een lokale groep cellen de opslag, kunnen opeenvolgende pagina’s verschillende paletten hebben en past meer dan 4.096 verschillende vlakmateriaalidentiteiten in één brick. Een uniforme gewone brick heeft nul arraypayload. Aan een begrensde wereldrand worden alleen de benodigde lagen opgebouwd. De CPU-regressie leest 8.205 verschillende brede waarden terug over drie pagina’s, inclusief een gedeeltelijk gevulde laatste pagina. [Grove opslag](../../../World/CoarseFaces.cs) · [Grens- en belastingproef](../../../Tests/WideMaterialSmoke.cs)

De bronsampler gebruikt één byte per historische anchor en vier bytes bij brede brondata of edits. De kolomadapter behoudt zijn twee smalle arrays voor boven- en ondermateriaal wanneer hij grof bemonstert. De zwaarste bemonsteringsproef gebruikt een wereld van vier voxels hoog, acht gelijktijdige jobs en per LOD 6-grensband 1.024 × 1.024 × 4 brede anchors. Samen bereikten de primaire buffers, paginawerkruimte en stemarrays **134.353.088 bytes (128,13 MiB)**. Met één uniform materiaal alloceerde de zwaarste job cumulatief 16.780.384 managed bytes. In een tweede run met 65.536 verschillende materialen per grensband bleef de gelijktijdige primaire werkruimte gelijk. De grootste job alloceerde toen 20.850.688 managed bytes en behield 756.224 bytes gridpayload. Deze twee cijfers hebben verschillende scopes. De eerste telt overlappende logische werkbuffers, de tweede bevat onder andere objectheaders en het opgebouwde resultaat. Procesgeheugen, threadstacks, optionele dictionaries, geretourneerde maskers en vertexarena vallen buiten de eerste teller. Het bestaande maximum van acht volumetrische jobs bleef staan.

## GPU en werkelijk zichtbare materialen

De vertex houdt 12 bytes positie en één `R32Uint`. De richting gebruikt bits 0–2, het slot 3–26, de log₂ van de werkelijke kubuszijde 27–30 en het kruisvizier bit 31. De CPU vergelijkt identiteiten voor greedy samenvoeging. De shader leest de gedeelde `std430`-tabel met drie `vec4`-waarden per rij voor bovenkant, zijkanten, onderkant en landschaptint. Het register, de descriptor en de buffer leven gedurende de renderersessie. De arena kan onafhankelijk groeien. Vóór upload controleert de renderer het aantal slots, de opslagbufferrange en het geschikte heapformaat. Bij beschikbaarheid gebruikt hij ook het vrije driverbudget uit `VK_EXT_memory_budget`. Een gewijzigde catalogus wordt bij opnieuw openen ingelezen.

Seed-onafhankelijke kleurproef op een RTX 2070 SUPER, 1.024² pixels, 4.096 zichtbare quads, 393.216 vertexbytes, 48 opwarmframes en 240 meetframes per proces. Dezelfde camera en geometrie gelden voor alle gevallen. Buiten het timingvenster controleert de proef het sRGB-resultaat in het midden van alle 4.096 cellen. Er zijn zes richtingen, drie kleurgroepen en materialen met en zonder landschaptint. De tabel bevat ook de negen historische slots. De waarden hieronder zijn medianen van drie procesgemiddelden of drie proces-p95’s. CPU meet command recording en submit. [Alle achttien hardwaremetingen](gpu.csv)

| Zichtbare materialen | Tabel (B) | GPU-tijd met CPU-culling, gemiddeld / p95 (ms) | GPU-tijd met GPU-culling, gemiddeld / p95 (ms) | CPU bij GPU-culling, gemiddeld / p95 (ms) |
|---:|---:|---:|---:|---:|
| 8 | 816 | 0,0603 / 0,0627 | 0,0607 / 0,0645 | 0,0538 / 0,0621 |
| 256 | 12.720 | 0,0621 / 0,0628 | 0,0651 / 0,0659 | 0,0545 / 0,0652 |
| 4.096 | 197.040 | 0,0711 / 0,0720 | 0,0758 / 0,0768 | 0,0566 / 0,0648 |

Het fragmentprogramma bleef **8.668 bytes SPIR-V**. De extra proef gebruikt slots 9 en 65.545, die uitsluitend in bit 16 verschillen, en twee afzonderlijke ontbrekende sleutels met hetzelfde slot. CPU-culling, GPU-verificatie en de directe Vulkan-draw van de referentierenderer leverden elk de verwachte framebuffer. De verificatiemodus vergeleek ook de bytes van een levende arenakopie. Kleur alleen kan de twee magenta identiteiten niet onderscheiden. De CPU- en v3-tests controleren daarom beide sleutels bij edit, unload/reload, afwezige mod en herinstallatie.

## Identieke LOD-fixtures

Per wereld gebruikt de proef twaalf vaste bricks, twee per niveau 1–6, met negatieve coördinaten en de werkelijke grenzen van de generator. De volledige reeks draait eenmaal warm en vervolgens driemaal met tiering uit. De tijd en managed allocaties omvatten uitsluitend de gridgeneratie. Daarna verifieert de proef alle zes materialen per cel en de vertices van de gegenereerde mesh met aparte checksums voor inhoud en geometrie. Positie, richting, materiaal en werkelijke celgrootte tellen mee. Beide checksums kwamen op alle vier werelden overeen tussen M2 en M3. [Waarden en hashes per herhaling](generation.csv)

| Wereld | Generatie 12 bricks, mediaan ms M2 / M3 | Managed allocatie B M2 / M3 | Gridpayload B M2 / M3 | Gelijke vertices |
|---|---:|---:|---:|---:|
| Flat | 37,95 / 42,65 | 4.011.376 / 3.832.208 | 73.728 / 8.888 | 864 |
| Hills | 62,15 / 77,77 | 4.011.376 / 3.880.736 | 167.424 / 55.432 | 12.690 |
| Alpine | 95,54 / 108,45 | 2.222.144 / 2.147.752 | 142.848 / 66.264 | 24.948 |
| Vertical | 54,49 / 56,40 | 2.986.400 / 2.721.560 | 221.184 / 27.736 | 14.910 |

De nieuwe representatie kost in deze vaste generatieproef 3,5–25,1% meer tijd en gebruikt op alle vier werelden minder arraypayload en minder cumulatieve managed allocatie. De graadmeter voor zichtbare geometrie is de vaste vergelijking. De maximale driehoekentelling tijdens een vlucht hangt mede af van het frame waarin een asynchrone partitie publiceert.

## Streaming op de vier referentieroutes

Per versie draaiden twee afzonderlijke processen per wereld op seed 1337, 1.920 × 1.080, detailvensters 3/3, GPU-frustumculling, incremental + full en LOD-afstanden 2.048/512. De negen seconden vlucht volgen op opbouw en vier edits. Alle versies gebruiken voor deze vergelijking de sessieregistercontroles, dezelfde camera en dezelfde meetpunten. M1 en M2 komen uit afzonderlijke checkouts. De oorspronkelijke M2-metingen blijven beschikbaar. [24 routes met CPU, GPU, residentie, meshbytes en frametijden](routes.csv) · [M2-checkpointmeting](../2026-12-01-section-palettes/README.md)

| Wereld | Detailsecties/s M2 / M3 | LOD-grids/s M2 / M3 | Piek gridpayload MiB M2 / M3 | Hoofdthread ms M2 / M3 | GPU ms M2 / M3 | Frame p99 ms M2 / M3 |
|---|---:|---:|---:|---:|---:|---:|
| Flat | 196,4 / 196,3 | 379,2 / 379,2 | 1,67 / 0,24 | 0,077 / 0,073 | 0,065 / 0,064 | 2,20 / 2,00 |
| Hills | 196,4 / 196,8 | 379,2 / 379,2 | 3,21 / 1,07 | 0,087 / 0,077 | 0,119 / 0,131 | 2,30 / 2,09 |
| Alpine | 260,6 / 260,6 | 453,9 / 453,9 | 3,89 / 1,68 | 0,095 / 0,088 | 0,208 / 0,212 | 2,69 / 2,25 |
| Vertical | 388,4 / 388,8 | 999,9 / 1.023,3 | 19,21 / 2,93 | 0,124 / 0,106 | 0,242 / 0,253 | 3,50 / 2,40 |

De tabel geeft het gemiddelde van beide runwaarden. Asynchrone oplevering en timingvariatie beïnvloeden de pieken en staarten. Twee runs op één kaart volstaan om de route en budgetten te vergelijken. Voor een algemene uitspraak over FPS of p99 zijn herhalingen op meer systemen nodig.

## Van edit tot presentatie

De meetklok begint bij de route-edit. Alleen bij de eerste edit controleert de benchmark vooraf een raycast. Daarna meet de trace de mutatie in het editlog, de wijziging van de onveranderlijke sectie, de planner, workerqueue, eigen en naburige meshes, upload naar de renderbuffer en de atomaire publicatie. Het eindpunt is het eerste succesvol voor presentatie aangeboden frame waarvoor de benchmark het gewijzigde vlak bevestigt. Dit meet de engine tot Vulkan-presentatie. Schermscanout valt buiten deze meting. [Alle 96 edits](edits.csv) · [Berekening uit worker- en framemarkeringen](../../../Benchmarks/summarize_material_edits.py)

| Wereld | Eerste edit ms, M1 / M2 / M3 | Volgende drie ms, M1 / M2 / M3 |
|---|---:|---:|
| Flat | 22,22 / 20,06 / 23,60 | 8,29 / 5,83 / 6,51 |
| Hills | 21,09 / 30,84 / 26,19 | 7,39 / 9,98 / 9,43 |
| Alpine | 23,96 / 25,71 / 26,20 | 6,67 / 8,78 / 8,45 |
| Vertical | 24,57 / 32,48 / 30,67 | 7,04 / 7,95 / 9,23 |

Medianen per wereld over twee eerste en zes volgende edits. Onderstaande fasemedianen combineren alle vier werelden, acht eerste en 24 volgende edits per versie. Solvertijd valt binnen de planning tot enqueue. Wachttijd en looptijd van individuele meshes overlappen. Het uploadvenster loopt van de eerste uploadstart tot de laatste uploadretour. Optellen van fasemedianen reconstrueert geen individueel frame.

| Fase, milliseconden | Eerste edit M1 / M2 / M3 | Volgende edits M1 / M2 / M3 |
|---|---:|---:|
| Start tot mutatie, incl. eerste raycast | 2,401 / 2,197 / 2,139 | 0,010 / 0,009 / 0,009 |
| Editlog en revisie | 1,541 / 1,631 / 1,633 | 0,020 / 0,016 / 0,015 |
| Sectie schrijven, incl. eventuele palethercodering | 0,142 / 2,261 / 2,079 | **0,007 / 1,603 / 1,431** |
| Na mutatie tot eerste mesh-enqueue | 10,103 / 9,997 / 10,320 | 2,417 / 2,068 / 2,204 |
| Daarvan solve op worker | 4,154 / 4,146 / 4,061 | 0,060 / 0,063 / 0,066 |
| Meshjob wachten op worker, mediaan per edit | 0,045 / 0,045 / 0,053 | 0,030 / 0,032 / 0,033 |
| Eigen remesh | 0,717 / 0,742 / 0,692 | 0,147 / 0,127 / 0,124 |
| Langste naburige remesh | 1,030 / 0,844 / 1,383 | 0,236 / 0,160 / 0,159 |
| Laatste mesh gereed tot eerste upload | 1,499 / 1,999 / 0,839 | 1,058 / 0,956 / 1,018 |
| Uploadvenster | 0,105 / 0,098 / 1,064 | 0,014 / 0,013 / 0,015 |
| Laatste upload tot atomaire publicatie | 1,949 / 4,057 / 3,168 | 1,344 / 1,198 / 1,211 |
| Publicatie tot aangeboden frame | 1,628 / 1,396 / 1,717 | 1,190 / 1,078 / 1,061 |

De overgang naar de onveranderlijke paletsectie voegde meetbare tijd toe vóór de workerqueue. Voor volgende edits kostte de sectiemutatie bij M2 circa 1,60 ms, terwijl de eigen en naburige meshes juist eerder klaar waren dan bij M1. De eerste edits besteden ook meerdere milliseconden aan de eerste raycast, het editlog en de solver. De koude intervallen kunnen opstart- en JIT-kosten bevatten. De trace schrijft dat effect niet aan één afzonderlijke runtimefunctie toe. De uiteindelijke stijging varieert per wereld. Zo kwam de hogere M2-editmediaan uit de oorspronkelijke Flat-reeks in deze herhaling niet terug.

Een aanvullende run per versie en wereld onderscheidt paletdoorzoeking, volledige decode en opnieuw inpakken. Op Hills en Vertical doorliepen alle vier de edits de volledige hercodering. Flat en Alpine hadden die alleen nodig bij het terugzetten van de oorspronkelijke voxel. De derde Hills-edit in M3 besteedde 3,43 ms aan uitpakken en 3,55 ms aan encoderen en installeren. De vierde besteedde juist circa 5 ms vóór de decode. De aan- of afwezigheid van één extra materiaal verklaart dus welke code loopt. De algoritmische kosten alleen verklaren de gemeten milliseconden onvoldoende. [Extra tracering per bewerking](repack.csv)

In twee aanvullende Hills-processen per versie met `DOTNET_TieredCompilation=0` bleef het werk identiek. In M3 kostte de sectiemutatie van de eerste edit 6,10 en 6,19 ms. De zes volgende edits kostten 0,066–0,073 ms. In de normaal gecompileerde aanvullende M3-run waren de volgende drie 0,41, 7,00 en 5,06 ms. M2 vertoonde hetzelfde patroon. Dit maakt het compilatiegedrag bij de eerste aanroepen een aantoonbare factor op deze route. De controle identificeert geen afzonderlijk JIT-event en voorspelt geen langdurige gameplaylatency. De productiebouw behoudt zijn runtime-instellingen. Er is geen planner-, upload- of paletoptimalisatie op deze korte reeks gebaseerd.

## Regressies en grenzen

Release en QualityPilot bouwden zonder fouten of waarschuwingen. De sectie-, palet-, brede materiaal-, save-, Alpine-, Vertical-, planner-, volume-, publicatie-, async- en incrementele tests slaagden. Dat omvat 216 topologiesnapshots, driehoekdekking op zes zijden, negatieve coördinaten, stale jobs, herinstallatie, twee afzonderlijke ontbrekende sleutels in dezelfde mesh en een echte afgebroken saveconversie. De oorspronkelijke Alpine-fixture gaf opnieuw 224/3.280 treffers voor de twee grove representaties en 816 gemiste grondwaarheidstralen voor volumetrische LOD.

Elf Vulkan-processen draaiden met Khronos-validatie 1.4.369 en synchronisatievalidatie. De loader bevestigde 13 instance- en 13 device-activaties. Geen validatiefouten, waarschuwingen of VUID’s. De vier wereldroutes in Verify vergeleken de GPU-cullinguitvoer met de CPU-referentie. De zichtproef vond opnieuw 58 axiale en 178 diagonale LOD 6-pixels op 2.056–2.096 voxels. De overige gevallen controleerden directe draws, CPU- en GPU-culling, framebufferkleuren, swapchainherbouw en levensduur bij afsluiten. De bestaande limieten van 32.768 bricks, 64 MiB selectiemeshes en 256 MiB vertexarena zijn behouden. [Procesuitvoer, loaderlogs en oorspronkelijke JSON](measurements.zip)

De metingen gelden voor de geteste RTX 2070 SUPER. De hardwareproef rendert ondoorzichtige vlakken met de huidige kleur- en tintdefinities. Textures, transparante tekenvolgorde en belichting vragen eigen fixtures en meetbudgetten.

## Herhalen

~~~powershell
dotnet build -c Release
dotnet exec bin/Release/net10.0/Voxelith.dll --wide-material-smoke
dotnet exec bin/Release/net10.0/Voxelith.dll --material-save-smoke
dotnet exec bin/Release/net10.0/Voxelith.dll --material-gpu-study 4096 verify high
./Benchmarks/Run-MaterialGpu.ps1 -OutputDirectory artifacts/benchmarks/repeat-gpu
./Benchmarks/Run-SectionPaletteRoutes.ps1 -OutputDirectory artifacts/benchmarks/repeat-routes
python Benchmarks/summarize_material_edits.py artifacts/benchmarks/repeat-routes artifacts/benchmarks/repeat-edits.csv
$env:DOTNET_TieredCompilation = '0'
dotnet exec bin/Release/net10.0/Voxelith.dll --lod-material-study
Remove-Item Env:DOTNET_TieredCompilation
~~~

Voor de M1-vergelijking gebruik je een aparte checkout van `869c396` met eerst de [M1-tellers uit M2](../2026-12-01-section-palettes/m1-counters.patch.gz) en daarna de [edittrace](m1-trace.patch.gz). Gebruik voor `fe3f50a` de [M2-trace en identieke generatieproef](m2-trace.patch.gz). De aanvullende [M2-meetpatch voor hercoderen](m2-repack.patch.gz) komt boven op die trace. Pak de patches uit met gzip en pas ze toe met `git apply`. Geef de gebouwde DLL aan het routescript via `-Binary`. De extra Hills-controle gebruikt dezelfde opties, seed en edits met tiering uit. De bron van de M3-proeven staat bij de [kleurproef](../../../Benchmarks/MaterialGpuStudy.cs) en de [vaste LOD-fixtures](../../../Benchmarks/LodMaterialStudy.cs).
