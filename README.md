# Voxelith

Voxelith is een C#-prototype voor een bewerkbare voxelwereld. Het draait op .NET 10 en gebruikt Silk.NET voor Vulkan 1.3, windowing en invoer. De shaders worden bij het opstarten met shaderc gecompileerd.

De [roadmap](ROADMAP.md) bevat het doel van de proof of concept, de volgende ontwikkelstap en de afspraken om het werk in een nieuwe chat voort te zetten.

De volumetrische renderer ondersteunt optionele voxel ambient occlusion (AO). De afzonderlijke build `AoPilot` bewaart de eerste [kwaliteitsproef](docs/benchmarks/2026-12-02-voxel-ao/README.md).

## Starten

Je hebt de .NET 10 SDK en een Vulkan 1.3-driver met dynamic rendering nodig. De eerste build haalt de vastgepinde NuGet-pakketten op in de lokale map .packages.

~~~powershell
dotnet run
~~~

Start de technische testwereld met een eigen save.

~~~powershell
dotnet run -c Release -- --world saves/alpine.json --generator alpine
~~~

`alpine` heeft bergen, valleien, kliffen met rotsrichels, kruisende grottunnels en voxelbomen. De generator gebruikt 64 voxels hoogte. De referentiewerelden `hills` en `flat` blijven 48 voxels hoog. Beide vormen gebruiken dezelfde opslag, editlogica, mesher en LOD-planner.

### Puntlichten in je eigen wereld

Open de volumetrische wereld met textures en de puntlichtpipeline. Het standaardbudget is 32 lampen per frame. Gebruik `--light-budget 8` voor het goedkopere profiel of kies een waarde van 1 tot en met 64.

~~~powershell
dotnet run -c Release -- --world saves/alpine-lichten.json --generator alpine --volume-lod6 --point-lights
~~~

De wereld begint met één warme lamp vijf voxels voor de startcamera. **L** wisselt tussen de belichte wereld en het oorspronkelijke beeld. Ook zonder de startvlag kun je in een volumetrische wereld met **L** de lichten inschakelen. **T** voegt een lamp toe, **G** verplaatst de laatst geplaatste lamp tot vijf voxels voor je, **R** wisselt haar kleur en **X** verwijdert haar. **F** schakelt een koele cameralamp in of uit. De titel toont hoeveel bronnen binnen het budget zijn geselecteerd. Deze technische lampen horen bij de lopende sessie. Voxelbewerkingen blijven volgens het bestaande saveformaat bewaard.

Omgevingslicht staat in dit profiel op 0,18. Met `--ao on` beïnvloedt AO alleen die component. Een materiaalcatalogus kan optioneel `"emission": [0.8, 0.18, 0.025]` opgeven als lineaire RGB voor de eigen gloed van een oppervlak. Een apart geregistreerd puntlicht kan de omgeving verlichten. In het schaduwvrije profiel reikt de directe bijdrage ook door muren. [Open-terreinproef en kosten op Alpine en Vertical](docs/benchmarks/2026-12-02-wereldlichten/README.md)

De technische proef met ruimtelijke lichtselectie vergelijkt 16- en 32-pixeltegels met de globale lijst op dezelfde vluchten. De benchmark is afzonderlijk startbaar. [Beeldvergelijking, kosten en reproductie](docs/benchmarks/2026-12-04-tiled-forward/README.md)

De vervolgproef met diepteclusters vergelijkt de camerascore met een lokale schatting van de lichtbijdrage. Vier logaritmische schijven behielden met cap 32 op de volledige dichte nederzettingsvlucht 92,3% van het directe licht. De CPU-opbouwkosten bepaalden de keuze voor het bestaande interactieve profiel. [Beelden, kwaliteitsproef en native metingen](docs/benchmarks/2026-12-04-clustered-forward/README.md)

Een afzonderlijke schaduwproef gebruikt zes dieptebeelden per puntlicht. De deurproef vergelijkt het opgenomen Vulkan-beeld met lichtstralen door zowel de oorspronkelijke voxels als het gepubliceerde terrein. [Ontwerp](docs/puntlichtschaduwen.md) · [Beelden, meetmatrix en startcommando](docs/benchmarks/2026-12-04-puntlichtschaduwen/README.md)

### Schaduwen uitproberen in een bewerkbare kamer

~~~powershell
dotnet run -c Release -- --world saves/schaduwbouw.json --generator shadow-room --point-shadows --ao on
~~~

De camera kijkt bij de eerste start naar een rood blok in de scheidingsmuur. Er staat een warme lamp in het vertrek erachter. Klik om de muis te vangen, selecteer het blok met de middelste muisknop en verwijder het met links. Kijk naar de vloer aan je eigen kant. Rechtsklik op een binnenrand van het gat om het blok terug te plaatsen. Je kunt ook zelf muren bouwen. **H** wisselt tussen dezelfde verlichting met en zonder schaduwen. **T** plaatst een lamp vijf voxels voor je, **J** wijst de laatste geplaatste lamp als schaduwwerper aan, **G** verplaatst die lamp en **K** wijst de cameralamp aan. Vlieg met WASD, spatie en linker-Ctrl. Linker-Shift versnelt. **Esc** geeft de muis vrij.

Deze bediening geldt ook op Alpine en Vertical. `--point-shadows` start met één schaduwlamp, zes vlakken van 256 × 256 en verder het gewone lichtbudget. Met `--shadow-size 128` of `512` kies je de resolutie per vlak. De titel meldt onvolledige schaduwdekking tijdens streaming. [Bouwtest, streaminggrens en kosten](docs/benchmarks/2026-12-04-interactieve-puntlichtschaduwen/README.md)

### Zonlicht in een gewone wereld

~~~powershell
dotnet run -c Release -- --world saves/alpine-zon.json --generator alpine --sun --hour 8 --time-paused --day-seconds 120 --point-shadows --light-budget 32 --textures on --ao on --lod-horizontal 2048 --lod-vertical 512
~~~

De wereld opent om 08.00 uur. Druk **Y** om de zonneschaduw op dezelfde berghelling te vergelijken. Druk **P** om de dag te laten lopen. **Komma / punt** verzetten de klok een uur, **− / =** halveren of verdubbelen de tijdsfactor en **U / I** draaien de zon 15° rond de verticale as. **L** wisselt naar het oorspronkelijke terreinbeeld. **H** bedient de puntlichtschaduw afzonderlijk. Met **K** wijs je de bewegende cameralamp aan. De venstertitel toont tijd, tempo en zonneschaduwprofiel.

Voor een bestaande save gebruik je `--world <bestand> --sun`. Voxelith leest de generator en het saveformaat uit dat bestand. De klok is sessiegebonden. Bij `--sun` is de standaard één dag per 120 echte seconden, met twee gecachte D32-kaarten van 1024² over 128 voxels. De shader controleert bij schaduwranden of de zonnestraal het bemonsterde voxelblok raakt. Het profiel heet `--sun-filter voxel`. Met `--sun-filter pcf2` krijg je het beeld van checkpoint `1f43194`. Ook `nearest` en `pcf3` blijven beschikbaar. [Vergelijkingsvideo, beeldmetingen en GPU-kosten](docs/benchmarks/2026-12-04-zonschaduw-voxelranden/README.md) `--hour` bepaalt de begintijd, `--day-seconds` accepteert 1–86.400 en `--time-rate` 0–64. `--cascades 0` kiest alleen direct zonlicht. Gebruik 1–4 voor schaduwen, `--sun-size 256|512|1024` en `--sun-distance 32..256` voor de kwaliteit. Bij nacht blijven puntlichten en materiaalgloed actief. De globale omgevingscomponent bereikt ook afgesloten kamers. [Meetverslag en beperkingen](docs/benchmarks/2026-12-04-wereldzon/README.md)

### Afzonderlijke zonlichtproef met dag-nachtcyclus

```powershell
dotnet run -c Release -- --sun-demo hut --hour 8 --day-seconds 120 --cascades 2 --sun-size 512 --sun-distance 128 --ao on
```

Je start met het kruisvizier op het open raam in de oostmuur. Druk **B** om het grijze luik van 3 × 3 voxels te sluiten en nogmaals om het te openen. **V** wisselt tussen buiten en binnen met zicht op hetzelfde luik. De venstertitel toont de stand. **P** zet de tijd vast voor een directe vergelijking van de lichtvlek op de vloer. **H** wisselt de zonneschaduw, **L** de oorspronkelijke renderer. **[ / ]** verzetten de klok een uur, **Z / X** draaien de zon en **− / =** wijzigen de snelheid. Vlieg met **WASD**, **E / Q** en **Shift** en kijk met de pijltjes. Met links verwijder je een voxel en met rechts plaats je er een. **F** koppelt de puntlamp aan de camera of laat haar op haar laatste positie staan. **Esc** sluit de proef. Gebruik `alpine` op de plaats van `hut` voor de bergroute. De edits in deze proef gelden voor de lopende sessie. [Ontwerp](docs/zonlichtproef.md) · [Beelden en metingen](docs/benchmarks/2026-12-04-zonlicht/README.md)

### Afzonderlijke puntlichtdemo

De lichtproef opent een stenen hal met een warme fakkel, een emissief blok en overlappende blauwe en groene lichten. De scène gebruikt de volumetrische renderer en draait zonder save.

~~~powershell
dotnet run -c Release -- --point-light-demo
~~~

Vlieg met **WASD**, kijk rond met de **pijltjes** en gebruik **E/Q** voor omhoog en omlaag. **L** wisselt tussen de belichte hal en de oorspronkelijke renderer. **F** schakelt de cameralamp, **T** zet de fakkel vijf voxels voor je en **C** verwijdert de blauwe en groene bron of plaatst ze terug. **[** en **]** veranderen het omgevingslicht. **Esc** sluit de demo. Voeg `--ao on` toe voor contactverduistering en gebruik dan **F8** om die op dezelfde geometrie te vergelijken. Blokken houden puntlicht in deze proef nog niet tegen. [Ontwerp](docs/puntlichten.md) · [GPU-beelden en meetresultaten](docs/benchmarks/2026-12-02-puntlichten/README.md)

### Voxel-AO uitproberen

Start Alpine met contactverduistering onder overhangen, langs traptreden en bij bomen.

~~~powershell
dotnet run -c Release -- --world saves/alpine-ao.json --generator alpine --volume-lod6 --ao on --ao-radius 48 --ao-strength 0.6
~~~

Met **F8** wissel je op dezelfde geometrie tussen de ingestelde sterkte en nul. Start met `--ao off` of laat de AO-opties weg om ook de bronmaskers en extra meshbouw uit te schakelen. AO staat standaard uit. De radius is 16–96 wereldvoxels. Het bronbudget en het detailvenster begrenzen de bruikbare radius. In het binnenste van Vertical past bij het standaardbudget maximaal 48 voxels. Een grotere aanvraag houdt daar AO op radius 48. Bij de wereldgrens kan meer passen. De buitenste 16 voxels vormen de overgangszone. Binnenkomende geometrie krijgt voorrang wanneer de bronmaskers of de extra vertices het budget overschrijden. [GPU-vergelijking en beeldvoorbeelden](docs/benchmarks/2026-12-02-ao-integratie/README.md) · [Acceptatiebenchmark op 2.048 × 512 en bronbudget](docs/benchmarks/2026-12-02-ao-acceptatie/README.md)

### Textuurdemo

Start Alpine met gras, aarde, steen, leisteen, sneeuw, boomschors en ondoorzichtige bladeren. De meegeleverde catalogus voegt plaatsbaar koper en een oriëntatieblok met een pijl en vier gekleurde hoeken toe. De rechtermuisknop plaatst koper. Met `[` en `]` wissel je van materiaal.

~~~powershell
dotnet run -c Release -- --world saves/textuurdemo.json --generator alpine --volume-lod6 --materials Demo/textured-materials.json --place-material demo:koper
~~~

De interactieve renderer gebruikt standaard textures en vraagt 4× anisotropische filtering aan. Gebruik `--anisotropy 1` voor trilineaire verkleining zonder anisotropie, of `--textures off` voor de kleuren uit M3. Beide keuzes werken op dezelfde save. [GPU-beeld van Alpine en de gepaarde vergelijking](docs/benchmarks/2026-12-02-textures/README.md)

Een catalogus kan onder `textures` per zijde een assetsleutel opgeven met `east`, `west`, `top`, `bottom`, `south` en `north`. Weggelaten zijden gebruiken de materiaalkleur en eventuele landschapstint. Verschillende zijden en materialen kunnen dezelfde sleutel gebruiken. Met `--texture-dir assets` verwijst bijvoorbeeld `demo:block/koper` naar `assets/demo/block/koper.tga`. Lever een ondoorzichtige 32 × 32-TGA in sRGB met 24 bits per pixel en zonder compressie. De renderer genereert de mips bij het laden. Externe bestanden hebben voorrang op ingebouwde assets met dezelfde sleutel. [Volledig voorbeeld](Demo/textured-materials.json)

Voor een eigen materiaal kun je bijvoorbeeld `materialen.json` aanmaken met deze inhoud. De drie kleurgroepen gebruiken lineaire RGB-waarden van 0 tot 1.

```json
[{"key":"demo:koper","name":"Koper","top":[0.85,0.44,0.18],"side":[0.62,0.28,0.10],"bottom":[0.38,0.15,0.06]}]
```

Open een nieuwe v3-wereld met de catalogus en koper geselecteerd.

```powershell
dotnet run -c Release -- --world saves/materialendemo.json --generator alpine --volume-lod6 --materials materialen.json --place-material demo:koper
```

Een bestaande v1/v2-wereld houdt haar schema. Maak voor brede edits eerst een aparte kopie met `--convert-save <bron> <nieuw-bestand>` en open die kopie. De v3-save bewaart de sleutels. Bij het heropenen met dezelfde catalogus komen de bijbehorende kleuren terug. [Opslagcontract](docs/saveformaat-v3.md) · [M3-metingen](docs/benchmarks/2026-12-01-wide-materials/README.md)

| Bediening | Actie |
| --- | --- |
| Klik in het venster | Muis vastleggen |
| WASD en muis | Vliegen en rondkijken |
| Spatie en linker Ctrl | Omhoog en omlaag |
| Linker Shift | Sneller vliegen |
| Linkermuisknop | Voxel weghalen |
| Rechtermuisknop | Geselecteerd materiaal tegen het geraakte vlak plaatsen |
| Middelste muisknop | Materiaal van de geraakte voxel kiezen |
| `[` en `]` | Vorig en volgend materiaal kiezen |
| Esc | Muis vrijgeven |
| F2 | Instellingen openen of sluiten |
| F3 | Engine Profiler openen of sluiten |
| F4 | Profileropname van 15 seconden starten of eerder stoppen |
| F5 | Nu opslaan of een mislukte save opnieuw proberen |
| F6 / F7 | Radius van volledig geladen chunks verkleinen / vergroten |
| F8 | Visuele AO wisselen wanneer de wereld met `--ao on` is geopend |

## Huidige wereld

De interactieve demo genereert terrein uit de wereldseed terwijl je vliegt. De detailradius telt XZ-kolommen vanaf de huidige camerachunk. De standaardradius van 3 geeft een venster van 7 × 7 kolommen, met het volledige verticale bereik van de gekozen wereld. Voxeldata wordt intern opgeslagen en gemesht in secties van 16 × 16 × 16. F6 en F7 wijzigen de radius voor de huidige sessie. De maximale radius is 127 chunks, zodat de eerste LOD-ring nog binnen de zichtafstand valt. De titelbalk toont de gekozen venstergrootte en de render-FPS. Start bijvoorbeeld met `dotnet run -c Release -- --detail-radius 18` voor 37 × 37 kolommen. Deze optie werkt ook samen met `--world`.

Open **Instellingen** met F2 om VSync te wisselen. Klik op de VSync-regel of druk op Enter. Sluit het menu met Esc of F2. De wijziging gaat direct in en wordt in `settings.json` in de werkmap bewaard, voor alle werelden.

VSync staat standaard uit. Met VSync aan gebruikt Vulkan `FIFO`. Met VSync uit gebruikt Vulkan `Immediate`, of `Mailbox` als `Immediate` ontbreekt. Als het beeldscherm alleen gesynchroniseerde presentatie ondersteunt, blijft `FIFO` actief en meldt het menu dat. De console toont de actieve presentatiemodus. De benchmarks blijven zonder VSync draaien.

De profiler ververst ongeveer vier keer per seconde. De frametijd meet het interval tussen rendercallbacks. `Main thread CPU` omvat streaming, mesh-uploads en Vulkan-opname en -submit. Fence-, acquire- en presentwachttijd vallen buiten die waarde. `GPU frame` komt uit Vulkan-timestamps en bevat ook het tekenen van de overlay.

`Selected` telt chunks en tegels uit de LOD-selectie. `Drawn` en `Terrain triangles` tellen de terreinmeshes die de frustumculling doorlaten, inclusief de laatst voltooide GPU-framegegevens in GPU-modus. `Terrain draw calls` telt Vulkan-aanroepen, waarbij één indirecte aanroep meerdere terreinmeshes kan tekenen. De RAM-waarde meet het werkgeheugen van het proces. `Vulkan device local` telt eigen Vulkan-allocaties in device-local geheugen. Allocaties van de driver en swapchain vallen daarbuiten. De GC-regel toont het allocatietempo en het aantal Gen0-collecties per sample-interval.

Met F4 kan de profiler tijdens het vliegen meten, ook als de F3-overlay verborgen is. Na afloop staat de CSV onder `artifacts/profiler/` en verschijnt het volledige pad in de console. Elke rij bevat het frame-interval, de camerapositie, streamingcijfers, CPU-tijd, de beschikbare GPU-tijd van het vorige frame, geheugen en wijzigingen in GC-tellers. De opname registreert ook de actieve presentatiemodus.

De F4-CSV splitst de hoofdthread op in detailvensterbeheer, planning van detail- en LOD-jobs, verwerking van hun resultaten, LOD-planning en zichtselectie, mesh-uploads, bufferbeheer, Vulkan command recording en submit. Elke fase heeft kolommen voor wandtijd en bytes gealloceerd door de hoofdthread. Bufferbeheer zit in de upload- of recordingtijd. Bij groei van de vertexarena toont de CSV apart de allocatie, vrijgave, transfergrootte en het opnemen van de GPU-kopie. Op de volgende rij staan de GPU-tijd van de transfer en de wachttijd op de fence van de volledige framesubmit. Swapchainherbouw heeft een eigen kolom.

De CSV meet ook het uitlezen van GPU-gegevens, het verzamelen van tellers, het opbouwen en tekenen van de overlay en het toevoegen van een captureframe. `main_thread_alloc_bytes` meet de hoofdthread tot en met het verzamelen van de tellers en de eventuele overlay-update. `capture_sample_alloc_bytes` meet het opslaan van het huidige sample apart. `allocated_bytes` blijft de benaderde allocatie van het hele proces sinds het vorige sample. `frame_ms` kijkt terug naar het vorige renderinterval. Vergelijk een uitschieter daarom ook met de fasetimings van de voorgaande rij.

Vergelijk de profiler-overhead met `dotnet run -c Release -- --profiler-benchmark off`. Herhaal met `overlay`, `capture` en `both`. Elke stand vraagt een venster van 3440 × 1440 aan en draait standaard dezelfde route van 1.500 frames met een softwarecap van 100 FPS. Voeg `capped` of `uncapped` toe om twee seconden stilstand en zes seconden snelle vlucht af te spelen met of zonder softwarecap. Beide standen gebruiken VSync uit. De werkelijke framebufferafmetingen staan in de samenvatting onder `artifacts/benchmarks/`. `capture` en `both` leveren daarnaast de gedetailleerde CSV.

De interactieve demo reserveert bij het opstarten plek voor 65.536 profilerframes en bouwt de overlaypipeline voor het eerste gebruik op. F4 stopt na 15 seconden of zodra de opslag vol is. Een worker schrijft daarna de CSV. Zolang die export loopt, blijft de gereserveerde opslag bij die opname.

Herhaal de profilerroute voor 103 × 103 detailchunks met `dotnet run -c Release -- --profiler-benchmark both uncapped --detail-radius 51`. De meting begint zodra het hele detailvenster en de benodigde LOD-tegels klaar zijn. Voeg na `capped` of `uncapped` `gpu` toe voor een reguliere meting met GPU-frustumculling en indirecte draws. Met `verify` worden de GPU-commando's en bytes van gemigreerde meshes gecontroleerd. De controles tellen mee in de frametijd van de verificatierun.

Met `--streaming-study` meet dezelfde route ook de initiële vulling en het herstel na de vlucht. Het herstel begint op de eindpositie van de route en eindigt als detail en LOD klaar zijn. De samenvatting onderscheidt residentie van afgeronde meshing en bevat worker- en wachttijden per taaksoort. Die tijden kunnen overlappen met elkaar en met het renderen. De CSV splitst het opbouwen, opruimen en sorteren van de detail- en LOD-planning verder uit.

Met `--streaming-stage` kun je de vier uitvoeringen op dezelfde route meten. `reference` gebruikt de volledige plannen, `detail` voegt het incrementele detailvenster toe, `lod` voegt de incrementele quadtree toe en `batched` verplaatst streaming naar het updatepad. De profilerbenchmark gebruikt standaard `reference`, de interactieve demo `batched`. Voor een vergelijking op 30, 60 of 100 FPS geef je die waarde op in plaats van `uncapped`; VSync blijft uit. Bijvoorbeeld `dotnet run -c Release -- --profiler-benchmark both 30 gpu --detail-radius 51 --streaming-study --streaming-stage batched`.

In `batched` wordt streaming door maximaal 240 vensterupdates per seconde aangestuurd. Er staan maximaal 12 detailjobs en 8 LOD-jobs tegelijk uit. Resultaten komen gedoseerd in de rendererwachtrij, met maximaal 64 wachtende mesh-updates met vertexdata. Verwijderingen worden apart als lege updates doorgegeven. De vensterupdates en Vulkan-rendering blijven op dezelfde thread en wachten niet op onvoltooide jobs. Met `--planner-smoke` vergelijk je de incrementele planners met de volledige planners, inclusief revisies, de zichtbare selectie en vertexdata na een grensbewerking.

Het venster beweegt ook over negatieve wereldcoördinaten. Generatie en meshing van de detailchunks draaien op workers. Bij een edit krijgen de eigen chunk en relevante buurmeshes voorrang.

Buiten het bewerkbare venster begint direct LOD 1 met voxels van 2 × 2 × 2. Verderop verdubbelt elk niveau de zijde in alle drie de assen, tot 64 × 64 × 64 op LOD 6. De grove meshes reiken tot 2.048 voxel-eenheden rond de camera. Tijdens het laden kan de planner een grovere tegel blijven tonen tot de fijnere meshes klaar zijn. De mesher voegt coplanaire buitenvlakken samen. Verfijning en terugschakelen hebben verschillende drempels.

De bezetting van een grove voxel wordt bepaald over een 3D-volume. LOD 1 en 2 tellen alle onderliggende kolommen. Grovere niveaus nemen vaste steekproeven van de generator en verwerken de opgeslagen edits. Een holte of overhang blijft zichtbaar als het verschil groot genoeg is voor het gekozen raster. De onderste kubus op LOD 6 loopt van Y = −32 tot Y = 32, zodat de grove representatie van een wereld met 48 voxels hoogte een volledige kubus houdt.

Elk zichtbaar vlak krijgt een eigen materiaal. De LOD-berekening laat het blootgestelde bronoppervlak in dezelfde richting stemmen. Als er voor een grof vlak geen blootgesteld bronoppervlak in het zoekgebied zit, gebruikt het de dichtstbijzijnde vaste voxels op de bemonsterde lijnen. Een materiaal wint op aantal stemmen. Bij gelijke stand beslist het materiaal-ID. Vlakken met hetzelfde materiaal kunnen nog samen één greedy quad vormen. Bewerkte gebieden en bronvlakken aan een bewerkte buurgrens worden preciezer bemonsterd. Zie de [materiaalvergelijking](docs/benchmarks/2026-11-29-surface-materials/README.md) voor de gemeten kosten.

Gras en aarde krijgen kleurvariatie over meerdere chunks vanuit dezelfde wereldcoördinaten. Fijne voxeltinten vervagen op grote pixelafdrukken. Lichte afstandsnevel brengt het verre terrein geleidelijk dichter bij de kleur van de lucht.

`World/` bevat de generieke opslag, planning, meshing en LOD. Generatoren leveren via `ITerrainGenerator` een kolom op absolute wereldcoördinaten. Zulke kolommen kunnen gaten, plafonds en meerdere materialen bevatten. `Demo/` registreert de generatoren en materiaaldefinities en beheert de interactieve invoer en camera. Het register gebruikt blijvende namespaced sleutels en 32-bit sessiehandles. Beide renderpaden tonen brede materialen en gebruiken één magenta weergave voor ontbrekende definities. [Register en savecontract](docs/saveformaat-v3.md)

De detailopslag gebruikt per 16³-sectie een lokaal palet met 32-bit handles. De regressietest `--section-palette-smoke` controleert alle 4.096 kardinaliteiten, bewerkingen en sectiegrenzen. Met `--section-palette-study` meet je hoge materiaaldiversiteit op de CPU. [M2 en de vergelijking met M1](docs/benchmarks/2026-12-01-section-palettes/README.md)

Meet de afzonderlijke Alpine-route met `dotnet run -c Release -- --alpine-benchmark` en herhaal met `--detail-radius 8` voor 17 × 17 chunks. De samenvatting bevat geometrie, gealloceerde mesh- en arenabytes, CPU- en GPU-tijd, frametijden en streamingcijfers. Vier edits meten de tijd vanaf `Edit` tot de eerste succesvol gepresenteerde frameaanroep met de gecontroleerde gewijzigde mesh. De meting eindigt bij de Vulkan-aanroep en omvat de fysieke schermpresentatie niet. `--alpine-smoke` controleert determinisme, meshdekking en savegegevens.

`--section-smoke` controleert getekende sectiegrenzen, negatieve coördinaten, opslagtoestanden, de dichte voxelreferentie en het verwerpen van achterhaalde workerresultaten. De profilerbenchmark rapporteert bij het begin en einde de residente sectietoestanden, voxelpayload en de payload van de residente sleutels en waarden. Dictionary-overhead, arrayheaders en tijdelijke workersnapshots vallen buiten deze cijfers. Meshpayload wordt apart gerapporteerd.

### Onafhankelijke verticale streaming

Start `vertical` bij een zwevend platform op Y = 320. De testwereld loopt van Y = −1024 tot 3072 (exclusief) en bevat bergtoppen boven Y = 220, overhangen, diepe grotten en zwevende platforms.

~~~powershell
dotnet run -c Release -- --world saves/vertical.json --generator vertical --detail-radius 3 --vertical-radius 3
~~~

Het standaardvenster is 7 × 7 × 7 secties. Gebruik F6/F7 voor XZ (radius 0–16) en F9/F10 voor Y (radius 1–8). Bij Hills, Flat en Alpine activeert `--vertical-radius` de sectiemodus optioneel. Zonder die vlag gebruiken zij het kolomvenster met quadtree-LOD.

De wereld `vertical` gebruikt volumetrische LOD rond het detailvenster. De nieuwe selectie wisselt als geheel nadat de meshes en lege resultaten klaar zijn. Het zichtbereik is lokaal begrensd. Na een verre teleport kan de bestemming nog onbedekt zijn totdat de eerste grove selectie klaar is. Raycasts voor edits blijven beperkt tot bekende detaildata. [Volumetrische LOD en naden](docs/volumetric-lod.md)

`vertical` start met volumetrische LOD 0–6. Gebruik `--volume-lod6` om dit pad te kiezen voor Hills, Flat en Alpine, of om bij alle vier de werelden de afstanden en planner in te stellen. `--lod-horizontal` en `--lod-vertical` verwachten afstanden in voxels. De standaardwaarden zijn 2.048 horizontaal en 512 boven en onder de camera. `--volume-jobs` stelt het aantal volumewerkjobs tussen 1 en 8 in. Je kunt dezelfde v1-save openen met beide renderpaden. Gebruik `--volume-lod3` om de oorspronkelijke korte Vertical-selectie interactief te vergelijken.

~~~powershell
dotnet run -c Release -- --world saves/vertical.json --generator vertical --volume-lod6 --lod-horizontal 2048 --lod-vertical 512
dotnet run -c Release -- --world saves/alpine.json --generator alpine --volume-lod6
dotnet run -c Release -- --volume-sight --volume-lod6
~~~

Voor Hills, Flat en Alpine blijft kolomstreaming met quadtree-LOD de standaard. Alleen `--vertical-radius` activeert de sectieweergave uit fase 3. Voor de vergelijking tussen beide LOD-paden is er de [compatibiliteitsbenchmark](docs/benchmarks/2026-11-30-legacy-volume/README.md).

Met `--volume-lod6 --volume-publication local` kunnen onafhankelijke meshgroepen afzonderlijk publiceren. `--volume-publication full` selecteert de volledige partitiewisseling en is de standaard. Gebruik `--publication-smoke` voor de regressietest met opzettelijk vertraagde uploads. [Publicatiebenchmark](docs/benchmarks/2026-12-01-volume-publication/README.md)

Volumetrische LOD 0–6 gebruikt standaard `incremental + full`. `--volume-planner sync` kiest de synchrone afstandssolver, `async` de volledige workerplanner, en `topology` en `frontier` de tussenstappen van D2. Zonder AO zijn beide publicatiemodi beschikbaar. Met AO worden topologiewissels volledig atomair gepubliceerd zodat ook hoekafhankelijkheden bij elkaar blijven. Gebruik `--incremental-volume-smoke` voor pariteit over opeenvolgende selecties en `--async-volume-smoke` voor revisies en publicatie tijdens beweging. [D2-metingen](docs/benchmarks/2026-12-01-incremental-volume-planner/README.md)

De gearchiveerde foutgestuurde proef draait via `dotnet run -c QualityPilot -- --volume-quality-study alpine quality`. Kies `flat`, `hills`, `alpine` of `vertical`. Gebruik `distance` en `error` in plaats van `quality` voor de gepaarde Vulkan-routes. Een laatste getal stelt de foutdrempel in schermpixels in. [Technisch ontwerp](docs/error-based-lod.md) · [Meetresultaten](docs/benchmarks/2026-12-01-volume-quality-pilot/README.md)

Gebruik `--volume-gain-study alpine` voor de offline vergelijking van één of twee splits bij gemeten meshkosten. Dezelfde vier wereldnamen zijn beschikbaar. De twee nieuwe seeds bevestigden vooral op Flat een voordeel van vooruitkijken naar de kleinkinderen. Afstand blijft de kwaliteitskeuze voor de demo. [Tweede kwaliteitsproef](docs/benchmarks/2026-12-01-volume-split-gain/README.md)

Met `--material-storage-study` meet je offline de opslag en meshtijd van lokale sectiepaletten op alle vier werelden. De proef controleert ook brede materiaalhandles, save-identiteit, materiaalstemming en shaderpacking. [Materiaalontwerp](docs/materiaalregister-en-opslag.md) · [Metingen en testcondities](docs/benchmarks/2026-12-01-material-storage/README.md)

## Werelden opslaan

`dotnet run` opent `saves/world.json` vanuit de projectmap. Een nieuwe wereld gebruikt seed 1337 en generator `hills`. Voxelith slaat wijzigingen automatisch op als er iets veranderd is, met ongeveer één seconde tussen schrijfpogingen. F5 start een schrijfpoging en normaal afsluiten wacht op de laatste wijzigingen. Tijdens een schrijffout toont de titelbalk een melding en geeft de console de foutdetails.

Kies voor een tweede wereld een apart bestand. Voor een nieuw bestand kun je ook generator `flat` kiezen.

~~~powershell
dotnet run -- --world saves/flat.json --generator flat
dotnet run -- --world saves/flat.json
~~~

Het versiegebonden JSON-bestand bevat de seed, generator-ID en -versie, afmetingen en alleen gewijzigde voxels. Een verwijderde voxel staat als lucht in de wijzigingen. Laden past die wijzigingen toe voordat de eerste mesh wordt gebouwd. Er kan één schrijfsessie per save openstaan. Nieuwe werelden gebruiken v1 voor Hills, Flat en Alpine en v2 voor Vertical. Een geopende v3-kopie schrijft ook bij autosave v3. [Savecontract v1 en v2](docs/vertical-streaming.md#savecontract)

Converteer expliciet naar een nieuw bestand met `dotnet run -c Release -- --convert-save saves/wereld.json saves/wereld-v3.json`. De converter verifieert de inhoud vóór publicatie en houdt de bron intact. Een onbekend legacy-ID vraagt een expliciete materiaalmap. Test het register en de schijfroundtrips met `--material-save-smoke`. [Conversie, ontbrekende mods en grenzen](docs/saveformaat-v3.md)

## Smoke test

~~~powershell
dotnet run -c Release -- --smoke
~~~

De test gebruikt een verborgen venster en een echte Vulkan-swapchain. Hij controleert of greedy meshing alle zichtbare vlakken behoudt bij een vlakke plaat, gemengde materialen en chunkgrenzen. De test presenteert terreinframes, verwijdert een voxel op een chunkhoek en wijzigt de venstergrootte. Met de Khronos-validation layer geïnstalleerd kun je hem ook met Vulkan-validatie draaien.

~~~powershell
$env:VOXELITH_VULKAN_VALIDATION = '1'
try {
    dotnet run -c Release -- --smoke
} finally {
    Remove-Item Env:VOXELITH_VULKAN_VALIDATION
}
~~~

De Vulkan-levensduurtest maakt in één proces drie keer een venster, inputcontext en renderer aan. Hij controleert de afsluitvolgorde na resizes, VSync-wissels en arenakopieën, met detail- en LOD-jobs die bij het sluiten nog uitstaan.

~~~powershell
dotnet run -c Release -- --vulkan-lifetime-smoke
~~~

De bevestigde GLFW-afsluitfout is verholpen door het venster in leven te houden totdat invoer en Vulkan-resources zijn opgeruimd. De precieze oorzaak van de oorspronkelijke incidentele Windows-exitcode `0xC0000374` blijft open. Het diagnoseverslag bevat de testresultaten en instellingen voor geïsoleerde Vulkan-validatie. [Vulkan-afsluitdiagnostiek](docs/vulkan-shutdown-diagnostics.md)

De streamingsmoketest controleert negatieve chunkgrenzen, een edit terwijl een oudere mesh in behandeling is, het lossen van chunks en het herstellen van edits bij terugkeer.

~~~powershell
dotnet run -c Release -- --stream-smoke
~~~

De savesmoketest gebruikt afzonderlijke processen en tijdelijke bestanden onder `obj/`. Hij controleert autosave, beide generatoren, edits aan weerszijden van een chunkgrens en het behoud van de vorige save bij een schrijffout en een abrupt afgebroken schrijfproces.

~~~powershell
dotnet run -c Release -- --save-smoke
~~~

`--vertical-smoke` controleert determinisme, snelle XYZ-bewegingen, hysteresis, verticale grensedits, workerrevisies, unload/reload en v2-saveherstel. De benchmark draait een vaste route met vier gemeten edits en een horizontale, verticale en diagonale vlucht.

~~~powershell
dotnet run -c Release -- --vertical-smoke
dotnet run -c Release -- --vertical-benchmark
dotnet run -c Release -- --vertical-benchmark tall
~~~

[Technische details en metingen](docs/vertical-streaming.md)

~~~powershell
dotnet run -c Release -- --volume-smoke
dotnet run -c Release -- --volume-benchmark
dotnet run -c Release -- --volume-benchmark tall
dotnet run -c Release -- --volume-benchmark stress
~~~

## Benchmark

Start tien identieke Release-runs met PowerShell 7.

~~~powershell
./Benchmarks/Run-BenchmarkSuite.ps1
~~~

Voor één run kun je hetzelfde benchmarkpad rechtstreeks starten.

~~~powershell
dotnet run -c Release -- --benchmark
~~~

Deze benchmark draait het oorspronkelijke vaste terrein van 96 × 48 × 96 voxels, met seed 1337 in een verborgen Vulkan-venster op 1920 × 1080. Na één opwarmronde volgen acht gemeten rondes van 480 frames. In elke ronde staat de camera stil, vliegt hij rond het terrein en voert de route zes edits uit. Die verwijderen en herstellen een voxel binnen een chunk, op een rand en op een hoek. Elke herplaatsing herstelt het oorspronkelijke materiaal.

De benchmark schakelt VSync en de render- en updatecaps van de app uit. De swapchain vereist `VK_PRESENT_MODE_IMMEDIATE_KHR`. Als de surface die modus niet aanbiedt, stopt de benchmark met een foutmelding. Draai de reeks met Vulkan-validatie uit. De meting gebruikt nog het prototype met één ingediend frame tegelijk en meet geen fysieke schermpresentatie of inputvertraging. [Vulkan-presentatiemodi](https://docs.vulkan.org/refpages/latest/refpages/source/VkPresentModeKHR.html)

Elke run schrijft `frames.csv` en `summary.json` naar een eigen map onder `artifacts/benchmarks/`. De reeks schrijft ook `suite-summary.json` met percentielen per run en over alle frames, plus `gc-frames.csv` met de frames waarin de GC-tellers veranderden.

| Metriek | Meetgrens |
| --- | --- |
| `frame_ms` | Wandtijd van renderstart tot renderstart, inclusief wachttijd en werk tussen frames |
| `cpu_work_ms` | Wandtijd van CPU-werk vóór de renderer, uploads en Vulkan record/submit |
| `cpu_sync_calls_ms` | Wandtijd in de aanroepen voor de vorige fence, image acquire en present |
| `gpu_commands_ms` | GPU-timestamps rond de framecommando's, inclusief beeldtransities |
| `edit_cpu_ms` | Som van voxelmutatie, remeshing en CPU-upload op een editframe |
| `gc_gen0`, `gc_gen1`, `gc_gen2`, `gc_pause_ms` | Verschil in de procestellers tussen twee renderstarts. De generatietellers kunnen overlappen. |

CPU-werktijd is gemeten wandtijd in die scopes. GPU- en CPU-werk kunnen overlappen. GC-tellers koppelen activiteit aan een frame-interval en geven geen precieze pausestart of bewijs voor de oorzaak van een piek. p99,9 gebruikt de nearest-rank-methode. Bij minder dan duizend samples valt deze waarde samen met het maximum. Gebruik de gepoolde cijfers voor een fijnere vergelijking van de frametijdstaart. [GC.CollectionCount](https://learn.microsoft.com/dotnet/api/system.gc.collectioncount) · [GC.GetTotalPauseDuration](https://learn.microsoft.com/dotnet/api/system.gc.gettotalpauseduration)

De tien referentieruns staan bij de [uncapped nulmeting](docs/benchmarks/2026-11-29-uncapped-v2/README.md). De twee eerdere runs staan bij de [FIFO-nulmeting](docs/benchmarks/2026-11-29-terrain-baseline-v1/README.md).

### Streamingbenchmark

~~~powershell
dotnet run -c Release -- --stream-benchmark
~~~

Deze tweede route vliegt uit het oorspronkelijke terrein naar negatieve en positieve X-coördinaten en terug. Onderweg verwijdert hij een voxel aan de rand van het laadvenster, lost de chunk, verifieert de wijziging na herladen en zet de voxel terug. Elke run registreert 2.640 frames in `artifacts/benchmarks/streaming-*/`. De CSV bevat frametijd, GPU-tijd, CPU-tijd voor het laadvenster en uploads, actieve chunks, uitstaande jobs en uploadaantallen. Gemeten meshgeheugen is de omvang van de Vulkan-allocaties voor resident chunkmeshes aan het einde van een renderframe.

De eerste twee metingen staan bij de [streamingvlucht](docs/benchmarks/2026-11-29-streaming-v1/README.md). De [meshingvergelijking](docs/benchmarks/2026-11-29-greedy-meshing/README.md) bevat dezelfde route vóór en na de shaderwijziging en greedy meshing.

### LOD-benchmark

~~~powershell
dotnet run -c Release -- --lod-benchmark
~~~

Deze route schakelt de terrein-LOD van de interactieve demo in. Hij verwijdert een voxel, vliegt naar twee posities op afstand en controleert dat de grove mesh de opgeslagen editdata gebruikt. Terug bij de edit verifieert de route de oorspronkelijke voxelresolutie. Ook dekking op 2.048 voxel-eenheden, gemengde LOD-randen en de gezamenlijke uploadlimiet worden gecontroleerd. De resultaten komen onder `artifacts/benchmarks/lod-*/`. De [oorspronkelijke LOD-meting](docs/benchmarks/2026-11-29-lod-v1/README.md) gebruikte een hoogteveld.

De interactieve volumetrische renderer kiest GPU-frustumculling op ondersteunde hardware. Bij ontbrekende Vulkan-features of compute-queue gebruikt hij CPU-culling. Met `VOXELITH_TERRAIN_RENDERER=cpu` kies je die referentie expliciet. Het kolompad start met CPU-culling. Beide renderpaden gebruiken gedeelde vertexopslag. Voor het GPU-pad vult een Vulkan-computepass de buffer met indirecte draw-commando's. [Cullingvergelijking](docs/benchmarks/2026-11-29-gpu-culling/README.md)

~~~powershell
dotnet run -c Release -- --lod-benchmark unculled
dotnet run -c Release -- --lod-benchmark cpu
dotnet run -c Release -- --lod-benchmark gpu
dotnet run -c Release -- --lod-benchmark verify
~~~

`verify` vergelijkt de GPU-commando's na de framefence met de CPU-referentie. Gebruik de modi `cpu` en `gpu` voor de prestatievergelijking.

Om zelf te vliegen met het GPU-pad zet je de rendererkeuze voor die start.

~~~powershell
$env:VOXELITH_TERRAIN_RENDERER = 'gpu'
try {
    dotnet run -c Release
} finally {
    Remove-Item Env:VOXELITH_TERRAIN_RENDERER
}
~~~

Het interactieve GPU-pad valt terug op CPU-culling als het Vulkan-apparaat de vereiste graphics/compute-queue of indirecte draw-features mist.
