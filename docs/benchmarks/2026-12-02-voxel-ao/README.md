# Voxel-AO voor de nabijweergave

**Ontwerpvoorstel.** Gebruik vier toegankelijkheidsniveaus per hoekpunt, voeg greedy vlakken samen op materiaal én hun vier geordende AO-waarden, en ontleen de bezetting in het nabije overgangsgebied aan dezelfde bronvoxels aan beide kanten. Houd de straal op één wereldvoxel. Bak de twee AO-bits in de lokale positie. De proef laat vervolgens de sterkte in de fragmentshader afnemen wanneer één contactvoxel op het scherm klein wordt.

Deze combinatie gaf de beste afweging op de testkaart. Bij de boom en trap daalde de p99-helderheidssprong bij een LOD-wissel van 22,21 naar 0,97 procentpunt. Tegenover uitgeschakelde AO kostte ze 90% meer driehoeken, circa 0,003 ms extra GPU-tijd en 2,40 ms extra per vervolgedit. De extra geometrie en workerbelasting verdienen een integratieproef op een echte streamingroute voordat deze variant een interactieve instelling wordt. De code en metingen zijn beschikbaar in de aparte build `AoPilot`. Release gebruikt de bestaande mesher en shaderspecialisaties.

## Hetzelfde beeld met en zonder AO

Beide kolommen tonen de gemengde LOD 0/1-selectie, dezelfde camera, sRGB-textures, mipmaps en 4× anisotropische filtering. Rechts is de sterkte 0,60 met bronbezetting. De vloer-wandaansluitingen in de grot en de randen van de traptreden maken het effect goed zichtbaar. De binnenruimte krijgt dezelfde bestaande vlaktint buiten het lokale contactbereik. Klik een beeld aan voor de 960 × 540 GPU-opname.

| Standpunt | AO uit | AO aan |
| --- | --- | --- |
| Grot | [![Grot zonder AO](off-1.png)](off-1.png) | [![Grot met AO](source-1.png)](source-1.png) |
| Boom, trap en overhang | [![Trap zonder AO](off-2.png)](off-2.png) | [![Trap met AO](source-2.png)](source-2.png) |

## Meshing en overdracht naar de GPU

Voor elk zichtbaar eenheidsvlak liggen de twee zijmonsters en het hoekmonster in de buitenste voxellaag bij het betreffende hoekpunt. Twee bezette zijden geven niveau 0. In de overige gevallen is het niveau 3 min het aantal bezette monsters. Niveaus 0…3 betekenen helemaal afgeschermd tot vrij toegankelijk. De shader interpoleert toegankelijkheid perspectiefcorrect en vermenigvuldigt lineaire albedo met `mix(1, toegankelijkheid, sterkte)` vóór de bestaande richtingsfactor en atmosferische menging. De sterkte staat los van het materiaal. [Klassieke AO-regel en triangulatie, Mikola Lysenko](https://0fps.net/2013/07/03/ambient-occlusion-for-minecraft-like-worlds/)

De veilige samenvoegregel vergelijkt de vier hoekwaarden in vaste winding, plus alle gebruikelijke vlakgegevens. Op coplanaire buurcellen met een gedeeld hoekveld garandeert een identiek viertal langs de groeirichting gelijke waarden aan beide uiteinden van die richting. Zo kan een uniform vlak of een dwarsverloop lang blijven. Op een viervlak ABCD gebruikt de proef BD als `A+C > B+D`, anders AC. Beide gevallen behouden de winding. De bronvariant wisselde de diagonaal op 149 quads. Het materiaal, de werkelijke celgrootte en de wereldvaste textuurherhaling komen van het oorspronkelijke geometrische vlak. [Mesher](../../../Benchmarks/AoPilot/AoMesher.cs) · [Onafhankelijke controle op winding, vlakdekking en interpolatie](../../../Benchmarks/AoPilot/AoAudit.cs)

| Vertexoptie | Bytes per vertex | Gevolg voor Voxelith |
| --- | ---: | --- |
| Twee lage bits van de lokale integer-X, getest | 16 | Locatie 0 wordt `R32G32B32_SINT`. De shader gebruikt rekenkundig `x >> 2` en `x & 3`. Y en Z blijven signed 32-bit. Het terrein heeft gehele lokale hoekpunten. Het afzonderlijke brickorigin draagt de grote wereldcoördinaten. |
| Expliciet AO-attribuut achter de huidige vertex | 20 bij 4-byte alignment | Eenvoudige scheiding en behoud van fractionele terreinposities. Bij hetzelfde aantal vertices groeit de vertexpayload en de benodigde arenaruimte met 25%. |
| Afzonderlijke AO-buffer | 16 plus AO-stroom | Vier vertices per byte is de theoretische datakost bij shader-unpacking. Vergt gekoppelde bereikallocatie, uploads, verhuizingen en indexering voor directe en indirecte draws. |

Het bestaande surfacewoord is volledig bezet met richting (3 bits), materiaalslot (24), werkelijke celgrootte-exponent (4) en het kruisvizierbit (1). In de proef blijft het originele woord byte voor byte behouden. Een CPU-roundtrip controleert slot `0xffffff`, richting 5, exponent 15 en negatieve X. Het kruisvizier gebruikt zijn bestaande floatbits, inclusief fractionele diepte. Vulling en contour zijn op de GPU teruggelezen. Voor productie hoort deze codering in een expliciet uploadtype op de grens van mesher en arena. De huidige proef gebruikt een bitcast naar de bestaande 16-byte vertex voor transport. CPU-code die posities als floats wil uitlezen moet vóór het coderen draaien. [Vertexformaat](../../../World/Mesher.cs) · [Vulkan-attributen](../../../Graphics/VulkanRenderer.Pipeline.cs)

## Sectieranden, gemengde LOD en publicatie

- **Detailsecties.** De bestaande worker heeft al een 18³-buffer. Een volledige bezettingsrand rond 16³ bestaat uit zes vlakken van 256, twaalf randen van 16 en acht hoeken. De laatste 200 posities ontbreken in de huidige snapshot. Hun bezetting vraagt 25 bytes als bitset, of 200 bytes in een bytebuffer, exclusief revisies en verwijzingen. Er zijn geen extra materiaalhandles nodig voor deze monsters. Hergebruik het begrensde workerpool en vul de AO-signatuur tijdens het bouwen van de blootgestelde vlakmaskers. De proef doet hiervoor nog een tweede passage over de geproduceerde quads. [Detailworker](../../../World/SectionMeshWork.cs) · [Bestaande snapshot](../../../World/TerrainSection.cs)
- **Twee bezettingsbronnen getest.** De eerste variant leest uit de geselecteerde LOD-grids met één gemeenschappelijke stap in wereldruimte. Dat sluit de naad binnen één selectie, maar bij een andere selectie verandert soms het bezettingsveld. De tweede leest een onveranderlijk detailmasker op dezelfde wereldcoördinaten bij beide selecties. Waar een grof vlak door een bronvoxel snijdt kan ook de voxel direct buiten het eigen vlak bezet zijn. Tel daar alle vier cellen in het buitenvlak rond de hoek symmetrisch. Een tegenoverliggend bezet paar geeft niveau 0. Anders geldt 3 min het aantal bezette cellen. Op een echt blootgesteld detailvlak volgt hieruit precies de klassieke regel. De volledig fijne GPU-beelden waren in beide varianten identiek. [Bronmaskers en copy-on-write na een edit](../../../Benchmarks/AoPilot/AoSourceMasks.cs)
- **Revisies en edits.** Breid de meshafhankelijkheden uit tot de bezetting van de halo, met een afzonderlijke geometrie-/materiaalrevisie voor het eigen vlak. Een bezettingswijziging binnen, op een vlak, op een rand of in een hoek raakt op detailniveau respectievelijk 1, 2, 4 of 8 meshes. Een materiaalwissel tussen twee ondoorzichtige vaste voxels behoudt de bezetting. Afhankelijkheden voor laden en verdwijnen kunnen in alle 26 richtingen liggen. In de proef houdt een vertraagde worker zijn oude gegevens, verandert de body-diagonale mesh uitsluitend door AO en herstelt undo het oorspronkelijke GPU-beeld. [Bestaande editlogica](../../../World/Terrain.cs) · [Proef en publicatiecontrole](../../../Benchmarks/AoPilot/AoStudy.cs)
- **Streaming en gemengde grenzen.** Laat in een volgende integratie het buitenvolume van elke mesh de werkelijke overlappende bronnen opzoeken. Bij 2:1 kunnen meerdere bricks in één richting liggen. Gebruik de aanwezige bandindeling voor niet-uitgelijnde wereldgrenzen. Leg sectie- of bronmaskerrevisies, topologie-epoch en de gebruikte AO-regel vast met de job. Behandel een ontbrekende binnenwereldsnapshot als onbekend en de ruimte buiten de wereld als bekende lucht. Houd de oude volledige dekking zichtbaar totdat de benodigde halo bekend is en de actuele vervanging gereed en geüpload is. Bij lokale publicatie verbinden gedeelde veranderde rand- en hoekdata de transitief afhankelijke groepen. Een geldige lege mesh blijft meetellen. De bestaande zes vlakburen blijven eigenaar van de geometrische naad en de planner bewaakt 2:1. De proef test één vaste grens loodrecht op X en een atomaire hoekedit. De bestaande zeszijdige geometrische regressies draaien afzonderlijk. [Grensmeshing](../../../World/VolumeSeams.cs) · [Publicatiegroepen](../../../World/VolumePublication.cs)
- **Bereik en budget.** Bouw bronmaskers alleen uit al beschikbare detaildata binnen een begrensde nabijzone inclusief gedeelde rand. Deel ze per inhoudsrevisie met workers. Houd bekende lege en volle maskers inline. De proef bouwt ter vergelijking 32 expliciete maskers van 512 bytes, samen 16 KiB plus arraymetadata. Opbouw inclusief het genereren van de 32 bronsecties kostte mediaan 18,19 ms. Eén edit kopieert één masker en de 32 verwijzingen. De proef werkt tot LOD 1 met een herbruikbare halo van maximaal 34³ bytes. Een dergelijke wereldeenheidsbuffer rond een hele LOD 6-brick zou de schaalbaarheid tenietdoen. Kies het bereik voor contact-AO in een volgende proef met een overlap- en hysteresezone, en bouw hoogstens de benodigde randen op. Houd de limieten van 64 MiB selectiemeshes en 256 MiB arena aan. Bij onvoldoende AO-budget moet de groep een overeengekomen lichtere AO-variant kunnen publiceren terwijl de bestaande geometrische dekking geldig blijft. Die budgetkeuze is nog niet op streamingroutes getest.

## Meetopzet en kosten

De kaart beslaat 64 × 32 × 64 wereldvoxels met negatieve X/Z, acht secties rond de edit en een vaste grens op X=0. De fijne selectie telt 32 LOD 0-bricks, de gemengde 16 LOD 0- en twee LOD 1-bricks. De kaart bevat een binnenhoek, trap, overhang, grot, ondoorzichtige boomkruin en een bewerkbaar plateau. De reguliere volumemesher levert bezetting, vlakmateriaal en grensgeometrie. [Fixture](../../../Benchmarks/AoPilot/AoScene.cs)

RTX 2070 SUPER, driver 621.01, 960 × 540. Drie processen per hoofdvariant, afwisselende volgorde, 48 opwarmframes en 240 getimede frames over vier vaste camera's. De vijfde camera registreert de edit. De tabellen geven de mediaan van drie procesresultaten. De GPU-kolommen zijn Vulkan-timestamps over alle tekencommando's, respectievelijk het gemiddelde en de p95 binnen elk proces. De CPU-kolom betreft opname en submit. Beeld- en diepteteruglezing voor kwaliteitsmetingen gebeurde afzonderlijk. Er waren 23 meetprocessen inclusief de controles met fijnere geometrie, andere sterkte en uitgeschakelde afstandsverzwakking.

| Gemengde selectie | Driehoeken | Vertexbytes | Meshbouw hele selectie (ms) | GPU gem./p95 (ms) | CPU opname + submit (ms) |
| --- | ---: | ---: | ---: | ---: | ---: |
| AO uit | 876 | 42.048 | 2,32 | 0,03694 / 0,05517 | 0,05686 |
| Alleen vier buitenhoeken, LOD-bezetting | 876 | 42.048 | 17,22 | 0,03747 / 0,05616 | 0,05602 |
| Gelijke hoekwaarden, LOD-bezetting | 1.696 | 81.408 | 17,70 | 0,04012 / 0,05930 | 0,05583 |
| **Gelijke hoekwaarden, bronbezetting** | **1.662** | **79.776** | **8,15** | **0,03992 / 0,05933** | **0,05651** |
| Losse eenheidsvlakken, LOD-bezetting | 25.628 | 1.230.144 | 20,18 | 0,11042 / 0,13085 | 0,05629 |

| Gemengde selectie | Gealloceerd per meshbouw (B) | Tijdelijk¹ (B) | Eerste gemeten edit (ms) | Volgende edits, mediaan (ms) |
| --- | ---: | ---: | ---: | ---: |
| AO uit | 177.048 | 135.000 | 13,02 | 2,20 |
| Alleen buitenhoeken | 262.024 | 219.976 | 18,25 | 7,29 |
| Gelijke hoekwaarden, LOD-bezetting | 422.776 | 341.368 | 17,39 | 6,65 |
| **Gelijke hoekwaarden, bronbezetting** | **421.144** | **341.368** | **16,36** | **4,60** |
| Losse eenheidsvlakken | 4.918.408 | 3.688.264 | 18,36 | 7,40 |

¹ Zeven seriële meshbouwpasses na drie opwarmpasses. Tijdelijk is de allocatiedelta op die thread min de geretourneerde vertexpayload, inclusief tussenlijsten en arrayheaders. De blijvend hergebruikte halo (39.304 bytes per actieve AO-worker), het 2.048-byte stapelmasker en de vooraf gebouwde bronmaskers vallen daarbuiten. De bronvariant profiteert ook van directe bitsettoegang tegenover het bevragen van grove materiaalgrids. De meting is geen isolatie van de kosten van één bitbewerking.

De edittimer loopt vanaf de voxelmutatie tot de ingediende presentatie met de nieuwe meshgroep. Elke run meet vier plaatsingen en vier keer ongedaan maken van dezelfde voxel op (−16,16,0). Eén worker bouwt de vier of acht betrokken meshes, upload en groepswissel lopen via opeenvolgende renderframes. Na de presentatie bewijst kleurteruglezing dat plaatsing zichtbaar was en elke undo exact het oorspronkelijke beeld terugbracht. De eerste gemeten edit volgt op een correctheidscontrole. Dit meet de complete keten op een vaste selectie met één worker. Interactieve wachtrijdruk, scan-out en een grote bewegende partitie vallen buiten deze meting.

## Interpolatie en helderheid bij een LOD-wissel

De audit controleert 12.814 eenheidsvlakken op materiaal, winding, ontbrekende en dubbele dekking, plus 64.070 monsters op hoekpunten en diagonalemiddelpunten. Alleen de buitenhoeken nemen gaf op 26.821 monsters een fout, gemiddeld 0,394 van drie niveaus, maximaal drie. De belichting wordt dan over lange lege stukken van één quad uitgesmeerd. Op de 346 gemengde grensmonsters liep het verschil op tot 1,67 niveau. Met de samenvoegregel op vier waarden was de interpolatiefout nul op alle monsters voor elk van beide bezettingsbronnen. Het ontwikkelpad kan begintesten met deze regel zonder een complexere vlakfit toe te voegen.

De beelden op de GPU zijn een aparte controle. Bij de grot verschilden 433.100 van 496.244 terreinpixels meer dan twee sRGB-codewaarden van losse eenheidsvlakken bij het meten van uitsluitend buitenhoeken. Voor de exacte samenvoegregel op hetzelfde LOD-veld waren dat 653 pixels, met p99 nul en maximum 25. Exacte geometrische AO-interpolatie betekent dus ook op dit apparaat geen garantie op bit-identieke eindpixels bij een andere triangulatie.

Voor de LOD-wissel vergelijken we dezelfde camera op de volledig fijne en de gemengde selectie. Per selectie delen we de lineaire Rec.709-luminantie mét AO door die van haar eigen AO-uit-beeld. We tellen de absolute verschillen op terreinpixels waarvan de D32-diepte maximaal 0,0000005 verschilt. Hemel en kruisvizier vallen buiten deze vergelijking. Een gewijzigde geometrische oppervlakte kan ook een andere normale of positie hebben. De dieptetest benadert overeenkomende oppervlakken. Daarom staan de aantallen erbij. De onderstaande sterkte is 0,60 met afstandsverzwakking.

| Standpunt | Pixels met gelijke diepte | LOD-bezetting p99 (procentpunt) | Bronbezetting p99 (procentpunt) | Pixels met >10 procentpunt verschil, LOD → bron |
| --- | ---: | ---: | ---: | ---: |
| Overzicht | 266.150 | 0,22 | 0,00 | 1.025 → 12 |
| Grot | 462.624 | 1,70 | 1,54 | 1.317 → 134 |
| Boom en trap | 317.145 | 22,21 | 0,97 | 10.880 → 26 |
| Veraf | 14.345 | 0,00 | 0,00 | 2 → 2 |
| Plateau | 250.101 | 0,00 | 0,00 | 1 → 0 |

De fade gebruikt de bestaande schermderivaten van de lokale terreinpositie. Tussen 0,15 en 0,65 wereldvoxel per pixel loopt de invloed geleidelijk naar nul. Veraf daalde het aantal uitschieters boven tien procentpunt bij bronbezetting van negen naar twee. Dichtbij helpt een gemeenschappelijk bezettingsveld veel meer. Er blijven bij de boom 26 uitschieters met een maximum van 63,28 procentpunt. Daar veranderden ook 4.930 silhouetpixels. Die silhouetpixels tellen afzonderlijk en verklaren niet op zichzelf de uitschieters op overeenkomende diepte. Bij sterkte 0 waren alle vijf kleuren- en dieptebeelden byte-identiek aan AO uit. Op het boomstandpunt was de gemiddelde verduistering bij LOD-bezetting 3,69% bij sterkte 0,35 en 6,33% bij 0,60. [Per camera alle gemiddelden, percentielen, maxima en aantallen](pixels.json)

## Reproduceren en regressies

~~~powershell
dotnet build -c AoPilot
dotnet exec bin/AoPilot/net10.0/Voxelith.dll --ao-study exact 0.6 mixed artifacts/benchmarks/ao-demo --source-ao
python Benchmarks/run_ao_study.py artifacts/benchmarks/ao-pilot
python Benchmarks/compare_ao_images.py artifacts/benchmarks/ao-pilot artifacts/benchmarks/ao-pilot/pixels.json
~~~

De vier basisstanden zijn `off`, `corners`, `exact` en `unit`. De sterkte loopt van 0 tot 1. `--source-ao` kiest de oorspronkelijke bezetting, `fine` een geheel fijn rooster en `--unfaded` de onverzwakte referentie. `--direct` gebruikt directe draw calls en `--textures off` het kleurpad. Het script schrijft de volledige metingen, kleurbeelden en dieptebuffers per proces. De compacte bijlage bevat de 23 meetresultaten en regressielogs. [Meetbestanden](metingen.zip) · [Meetreeks](../../../Benchmarks/run_ao_study.py) · [Vergelijker](../../../Benchmarks/compare_ao_images.py)

Release, QualityPilot en AoPilot bouwden zonder waarschuwingen. Volume-, publicatie-, async-, incrementele, sectie-, palet-, breedmateriaal-, Alpine-, planner- en Vertical-regressies slaagden, evenals de volumetest van QualityPilot. De textuurregressie controleerde 201.348 pixels en een arenaverhuizing. De 2-km-zichtproef gaf opnieuw 58 axiale en 178 diagonale dieptetreffers. Alle 25 Alpine-hoogtestops hadden met textures aan en uit dezelfde gepubliceerde LOD's, meshbytes en dieptechecksums. Bij expliciete diepteteruglezing bewaart de renderer nu de depth attachment tot de kopie. Gewone frames houden de bestaande store-operatie. De AO-proef met textures, zonder textures en met directe draws draaide met Khronos-synchronisatievalidatie. Alle vijf kleur- en dieptebeelden van het directe en GPU-gestuurde AO-pad kwamen byte voor byte overeen. De zeven Vulkan-logs bevestigen de laag op instance en device en bevatten nul validatiefouten, validatiewaarschuwingen of synchronisatiemeldingen. [Verticale LOD-regressie](../2026-12-02-alpine-hoogtevlucht/README.md) · [Textuurreferentie](../2026-12-02-textures/README.md)

**Eerstvolgende beslissing.** Neem de gedeelde bronbezetting en de 16-byte vertex mee naar een begrensde integratieproef. Toets daarachter één nabijzone op Alpine en Vertical met gemengde grenzen in alle richtingen, grote coördinaten, ontbrekende halo's, gelijktijdige edits en omkerende camerabeweging. Meet hoeveel meshes de AO-signatuur werkelijk splitst, hoeveel brondata al resident is en hoeveel tijd integratie in het bestaande vlakmasker terugwint. De productiestandaard kan pas worden beoordeeld met editlatency, werkgeheugen en helderheidsuitschieters tijdens echte streaming.
