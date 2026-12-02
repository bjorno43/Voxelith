# Ondoorzichtige textures en mipmapping

Op de RTX 2070 SUPER kostte de vaste Alpine-scène met textures en 4× anisotropie 0,228 ms GPU-tijd per frame. Het kleurpad uit M3 gebruikte 0,182 ms. De 82.788 vertices en hun inhoud waren identiek. De interactieve demo start met textures en 4× als de kaart dat ondersteunt. De bestaande benchmarks starten met het kleurpad en accepteren een expliciete textuurkeuze. [M3-referentie](../2026-12-01-wide-materials/README.md)

![Alpine met textures, direct uit de Vulkan-swapchain](alpine-on.png)

De boom links toont schors en ondoorzichtige bladeren, de helling rechts de boven- en zijvlakken van gras. Dit beeld en het [kleurbeeld vanuit dezelfde camera](alpine-off.png) komen uit een bevroren uitsnede van Alpine. De rand van de uitsnede is zichtbaar. Beide PNG's bevatten de oorspronkelijke 1920 × 1080 pixels.

## Materiaal en GPU-resources

Een materiaal kan voor oost (+X), west (−X), boven (+Y), onder (−Y), zuid (+Z) en noord (−Z) een asset opgeven. Een lege verwijzing gebruikt de bestaande lineaire vlakleur en landschapstint. Een geladen texture levert de albedo, waarna dezelfde tint en vlakmodulatie worden toegepast. Ontbreekt het materiaal, dan houdt het zijn persistente sleutel en de magenta M3-weergave. Ontbreekt alleen het asset, dan krijgt dat vlak een geel-zwart diagonaal patroon en vermeldt de console de assetsleutel. Catalogi en externe assets worden bij het openen van de wereld gelezen. [Voorbeeldcatalogus](../../../Demo/textured-materials.json)

De renderer verzamelt de verschillende assetsleutels en kent iedere aanwezige afbeelding één laag toe. De opslagrij van een GPU-materiaal bevat zes laagindices van elk vier bytes. De bestaande kleur- en tinttabel blijft 48 bytes per slot. Het 24-bit slot, de 16-byte vertex, de meshbytes en het saveformaat blijven gelijk. Het merendeel van de vlakken deelt assets. Zo delen de onderkant van gras en alle zijden van aarde dezelfde afbeelding.

De oorspronkelijke assets zijn 32 × 32, ondoorzichtig, 24-bit TGA. De build neemt ze op in de assembly. Bij het starten maakt de renderer alle zes mipniveaus t/m 1 × 1. De 2 × 2-boxfilter middelt in lineair licht en schrijft elk niveau als sRGB. Vulkan bemonstert de laag via een `R8G8B8A8_SRGB`-array. De renderer gebruikt een sRGB-swapchain, nearest bij vergroting, lineaire filtering binnen en tussen verkleinde mipniveaus en een repeat-sampler. Anisotropie is instelbaar van 1 tot 16, begrensd door de driver en valt terug naar 1 als het apparaat de feature mist. De GPU ontvangt de hele array bij het initialiseren. Tijdens het vliegen of editen volgt geen textuurupload. [Assetgenerator](../../../Textures/generate.py) · [Upload en limietcontroles](../../../Graphics/VulkanRenderer.Textures.cs)

De UV-periode is één wereldvoxel op elk LOD. Integer brickorigins zijn een geheel aantal perioden zodat de shader de positie lokaal kan projecteren. De geprojecteerde positie loopt door over de hele greedy quad. De shader geeft de bijbehorende onafgebroken schermgradiënten aan `textureGrad` en laat het terugwikkelen aan de sampler over. Een groot LOD-vlak herhaalt dus ook een patroon als de grasrand eenmaal per wereldvoxel. De zes oriëntaties zijn van buitenaf gedefinieerd. Voor de bovenkant wijst de bovenkant van het beeld naar −Z, voor de onderkant naar +Z. Op de vier zijvlakken wijst boven naar +Y. [Fragmentshader](../../../Shaders/terrain.frag.glsl)

Met de standaardcatalogus zijn er tien lagen inclusief het ontbrekende-assetpatroon. De mipketen gebruikt 5.460 bytes per laag en in totaal 54.600 bytes. Vulkan reserveerde 81.920 bytes voor het image op deze kaart. De extra gezichtstabel heeft 216 bytes inhoud voor negen GPU-slots. De tijdelijke uploadbuffer bevat één kopie van de mipketen. Het kleurpad reserveert nul bytes voor deze array en gezichtstabel. De driver biedt 2.048 lagen voor dit formaat. De engine controleert ook extent, aantal mips, filterbaarheid, descriptors, resourcegrootte, opslagbufferbereik en het beschikbare heapbudget als de extensie aanwezig is. Foute assetafmetingen of een te grote catalogus geven bij het laden een fout. Deze uitvoering ondersteunt één vaste resolutie en één array per wereldregister.

## Vaste geometrie

Release, NVIDIA GeForce RTX 2070 SUPER, driver 621.01 en 1920 × 1080. Seed 1337. De scène bevat 144 bronbricks op LOD 0 en 1, met 1.324.608 bytes vertices na meshing. De checksum over brickorigins, niveaus en alle gepakte vertices is in alle 24 processen `242d22fbcffc5c55`. Iedere run gebruikt 48 opwarmframes gevolgd door dezelfde 360 framegestuurde camerastanden. De vertexarena reserveerde steeds 4 MiB. De tabel toont per configuratie de mediaan van drie runs. GPU is het gemiddelde timestampinterval voor het opgenomen Vulkan-werk. CPU is de gemiddelde commandorecording plus submit. De frametijden zijn intervallen tussen opeenvolgende draws. [Alle runs, inclusief maxima](vaste-scene.csv)

| Culling | Filtering | GPU ms | CPU ms | Frame p50 ms | p95 ms | p99 ms |
| --- | --- | ---: | ---: | ---: | ---: | ---: |
| GPU | Kleur | 0,182 | 0,069 | 1,008 | 1,352 | 1,672 |
| GPU | Textures 1× | 0,223 | 0,065 | 1,049 | 1,405 | 1,677 |
| GPU | Textures 4× | 0,228 | 0,066 | 1,061 | 1,372 | 1,518 |
| GPU | Textures 16× | 0,232 | 0,067 | 1,058 | 1,368 | 1,595 |
| CPU | Kleur | 0,178 | 0,100 | 1,030 | 1,352 | 1,620 |
| CPU | Textures 1× | 0,223 | 0,096 | 1,081 | 1,391 | 1,569 |
| CPU | Textures 4× | 0,228 | 0,097 | 1,092 | 1,473 | 1,677 |
| CPU | Textures 16× | 0,233 | 0,097 | 1,094 | 1,367 | 1,605 |

## Streaming met edits

Zestien runs van de oorspronkelijke negen seconden durende vluchten, inclusief vier edits per run. Seed, camerafunctie, resolutie, GPU-culling, detailvenster 3/3, LOD-afstanden 2.048/512, incrementele planner en volledige publicatie zijn per paar gelijk. Eerst kleur/textures, in de tweede herhaling textures/kleur. Deze routes sturen de camera op tijd. Het precieze publicatieframe en het aantal draws kunnen daardoor verschillen. De vaste scène hierboven is de controle op exact gelijke geometrie en camerastanden.

Elke cel bevat het gemiddelde van twee runs in de volgorde **kleur / textures 4×**. De route-CPU omvat de werkbelasting van de hoofdthread, mesh-upload en recording/submit. De doorvoerkolommen tellen geladen nabije secties, gegenereerde volumegrids en geüploade of gepubliceerde volumemeshes per seconde volgens de bestaande routeteller. [Alle percentielen, hersteltijden, bytes en editlatency per run](wereldroutes.csv)

| Wereld | GPU ms | CPU ms | Frame p99 ms | Secties/s | Grids/s | Meshes/s | Piek actieve meshbytes |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| Flat | 0,063 / 0,099 | 0,067 / 0,065 | 1,571 / 1,574 | 196 / 196 | 379 / 379 | 503 / 503 | 58.560 |
| Hills | 0,128 / 0,170 | 0,070 / 0,068 | 1,654 / 1,693 | 196 / 197 | 379 / 379 | 599 / 599 | 3.652.800 |
| Alpine | 0,213 / 0,250 | 0,085 / 0,074 | 2,792 / 1,879 | 260 / 261 | 454 / 454 | 636 / 636 | 9.003.264 |
| Vertical | 0,250 / 0,287 | 0,095 / 0,098 | 2,160 / 2,191 | 389 / 389 | 1.029 / 1.031 | 764 / 768 | 14.452.992 |

De GPU-meerkosten lagen op deze routes tussen 0,036 en 0,042 ms per frame. De piek in actieve meshbytes was voor beide instellingen per wereld exact gelijk. De langste Alpine-kleurframe duurde 33,06 ms, tegenover maximaal 6,15 ms in de twee Alpine-textuurruns. Twee herhalingen geven te weinig informatie om die uitschieter toe te schrijven of een verbetering van de staartframerate te claimen. De resultaten gelden voor deze kaart, resolutie en assetset.

## Correctheid en reproductie

Elke textuurproef vergelijkt 201.348 GPU-pixels verdeeld over dertig beelden met de verwachte sRGB-kleur. Alle zes zijden hebben een vaste oriëntatie. De diagnostische tegel bevat een pijl en vier herkenbare hoeken. De proef bestrijkt een echte greedy grens tussen LOD 0 en 1, negatieve perioden, brickorigins rond −1.048.576 en +1.048.576, zes verschillende vlakkeuzes, een ontbrekend asset en een vlak met uitsluitend kleur. Ze bemonstert mip 0, mip 1 en de 1 × 1-mip van een LOD 6-vlak vanaf twee verschillende camera-offsets. Dit toetst de textuurfase over grote afstanden. De wereldtransformatie van de renderer gebruikt nog 32-bit floats. [GPU-proef en onafhankelijke beeldverwachting](../../../Tests/TextureSmoke.cs)

De CPU-proeven verifiëren ook externe TGA-oriëntatie en kleurkanalen, een gedeeld extern asset, de laaglimiet, een foutieve resolutie, lineaire mipmiddeling en de v3-schijfroundtrip van geplaatst koper na verwijderen en terugzetten van de catalogus. Release en QualityPilot bouwden zonder waarschuwingen. De bestaande save-, palet-, breedmateriaal-, sectie-, Alpine-, Vertical-, planner-, volume- en publicatieregressies slaagden, inclusief de 216 incrementele snapshots en de zes geometrische LOD-grenzen.

Khronos-validatie 1.4.369 met synchronisatiecontrole draaide afzonderlijk van de tijdmetingen. De GPU-pixelproef draaide met directe draws, CPU-culling, GPU-culling en Verify. Verify bevestigde een levende arenakopie met behoud van het beeld. De vier wereldroutes in Verify, de 4.096-materialenproef, streaming, afsluiten en swapchainherbouw slaagden. De zichtproef vond opnieuw 58 axiale en 178 diagonale LOD 6-pixels op 2.056–2.096 voxels. De loader bevestigde 16 instance- en 16 device-activaties in veertien processen. De logs bevatten geen validatiefouten, validatiewaarschuwingen of VUID's. [Onderliggende meet-JSON, framegegevens en proceslogs](measurements.zip)

Vanuit de projectmap:

~~~powershell
dotnet build -c Release
dotnet exec bin/Release/net10.0/Voxelith.dll --texture-smoke verify --anisotropy 1
dotnet exec bin/Release/net10.0/Voxelith.dll --texture-benchmark gpu --textures off
dotnet exec bin/Release/net10.0/Voxelith.dll --texture-benchmark gpu --textures on --anisotropy 4
dotnet exec bin/Release/net10.0/Voxelith.dll --texture-preview alpine.ppm --textures on
./Benchmarks/Run-SectionPaletteRoutes.ps1 -OutputDirectory artifacts/benchmarks/repeat-color -RendererOptions @('--textures','off')
./Benchmarks/Run-SectionPaletteRoutes.ps1 -OutputDirectory artifacts/benchmarks/repeat-textures -RendererOptions @('--textures','on','--anisotropy','4')
python Benchmarks/run_texture_validation.py obj/vulkan-validation artifacts/benchmarks/repeat-validation
~~~

De validatieopdracht verwacht in het eerste pad de map met het geïnstalleerde laagmanifest en de bibliotheek. Wissel voor de vaste vergelijking ook de cullingmodus naar `cpu` en de anisotropie naar 1 of 16. De screenshots en de technische proeven zijn geautomatiseerd. Een handmatige beoordeling tijdens vrij vliegen staat open.
