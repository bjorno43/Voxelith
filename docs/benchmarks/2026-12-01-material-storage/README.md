# Materiaalopslag op vier generatoren

De proef vergeleek de huidige byteopslag met 32-bit materiaalhandles in een lokaal palet. Over 336 secties van 16³ daalde de arraypayload van **561.152 naar 134.948 bytes (76,0%)**. De mesher produceerde voor alle secties samen dezelfde 120.318 vertices, inclusief volgorde, positie, richting en materiaal. Het lezen van de bitstroom bij iedere buurvraag kostte merkbaar meer CPU-tijd. Eenmalig uitpakken per meshtaak won het grootste deel van dat verschil terug. [Ontwerp en migratievoorstel](../../materiaalregister-en-opslag.md)

## Voxelopslag en geometrie

Elke wereld gebruikt seed 1337 en de cartesische combinatie van sectie-X −9, −1, 0, 6 en sectie-Z −5, −1, 0, 4. De drie ondiepe werelden gebruiken alle geldige sectiehoogten. Vertical gebruikt sectie-Y −20, −14, −7, −1, 0, 5, 9, 15, 19, 20, 22. Dit bemonstert onder meer grotten, bergwand, platform en bovenlucht. De cijfers gelden voor deze vaste locaties. Elke voxel is vergeleken met de gegenereerde `SectionData`. De normale greedy mesher controleerde volledige vertexarrays tegen de huidige sectiereferentie met bekende lucht op alle zes buitenvlakken.

| Wereld | Leeg / uniform / gemengd | Huidige payload B | Palet + indices B | Besparing | Vertices |
|---|---:|---:|---:|---:|---:|
| Flat | 16 / 16 / 16 | 65.536 | 16.576 | 74,7% | 1.536 |
| Hills | 10 / 13 / 25 | 102.400 | 25.456 | 75,1% | 20.328 |
| Alpine | 17 / 0 / 47 | 192.512 | 61.244 | 68,2% | 60.786 |
| Vertical | 65 / 62 / 49 | 200.704 | 31.672 | 84,2% | 37.668 |

De 137 gemengde secties kosten dicht opgeslagen 1.122.304 bytes met ushort of 2.244.608 bytes met uint. Hun huidige byte-arrays kosten 561.152 bytes. De proefpayload telt alle paletentries en indexwoorden. De inline struct groeit op x64 van 16 naar 24 bytes, over deze 336 secties samen 2.688 bytes extra. Gemengde paletsecties hebben bovendien twee arrayheaders tegenover één nu. De totale heap, jobqueues, GPU-residentie en GC-pauzes vallen buiten deze meting. Leeg en uniform gebruiken nul arraybytes. `Unknown` blijft het domein van de streamer en komt niet uit een generatorfixture.

De synthetische reeks bevat 18 kardinaliteiten van 1 tot 4.096. Hij controleert iedere positie, alle bitbreedtes 1–12, waarden over woordgrenzen, 255/256/257 lokale materialen, globale waarden tot `uint.MaxValue` en het dichte omslagpunt bij k = 2.560. Een afzonderlijke edit- en undoreeks houdt de oude snapshots leesbaar bij samenvoegen en herpakken.

## Kosten op de CPU

Dit zijn medianen van drie afzonderlijke Release-processen. Elk proces warmde de betreffende lus op en nam zeven batches. De scantijd geldt per voxel van een gemengde sectie. Paktijd en allocatie betreffen het bouwen uit vooraf klaargezette uint-invoer, inclusief het tijdelijke paletregister. Meshtijd gebruikt dezelfde greedy code en equivalente luchtgrenzen in alle drie de adapters. Bij de derde kolom met meshtijden telt het uitpakken naar een herbruikbare byte-workerbuffer mee.

| Wereld | Scan byte / palet, ns/voxel | Inpakken µs/sectie | Allocatie B/sectie | Mesh byte / direct palet / uitpakken + mesh, µs/sectie |
|---|---:|---:|---:|---:|
| Flat | 0,48 / 2,77 | 38,5 | 1.280 | 38,9 / 70,3 / 53,5 |
| Hills | 0,48 / 2,69 | 38,3 | 1.397 | 61,1 / 109,1 / 71,8 |
| Alpine | 0,48 / 2,85 | 39,9 | 1.684 | 65,5 / 116,8 / 77,5 |
| Vertical | 0,48 / 2,66 | 41,3 | 887 | 60,7 / 112,1 / 74,0 |

Het uitpakpad kan de originele byte-materialen van deze vier fixtures direct in de workerbuffer zetten. Voor brede handles moet die buffer lokale tokens bevatten met een vertaling bij quaduitgifte. De omzetting van vreemde buurpaletten en de tijden voor gemengde LOD-grenzen zijn nog open. De meting omvat geen camera, upload of edit-to-present.

## Stemming, shader en saves

- De stemproef vergelijkt de bestaande teller voor byte-ID's met een hergebruikte dictionary voor verspreide uint-ID's. Bij 4, 32 en 255 materialen kostte één stem respectievelijk 0,98 / 5,10, 1,65 / 5,83 en 1,63 / 5,47 ns (byte / uint-dictionary). Bij 400 materialen kostte de dictionary 5,47 ns per stem. Beide samplevolgordes en gelijke stemmen geven dezelfde globale winnaar. De cijfers pleiten voor een lokale compacte teller op het hete pad. De kosten van het aanmaken van zijn tokenvertaling moeten nog worden gemeten.
- De proef compileert het bestaande terrein-fragmentprogramma met het voorgestelde 24-bit slot en de nieuwe LOD-maskers. Bij 8, 256 en 4.096 synthetische enkelkleurige switch-cases meet de SPIR-V 8.532, 25.316 en 224.996 bytes. Met de read-only buffertabel blijft de shader 8.668 bytes. De aparte tabel kost dan 384, 12.288 en 196.608 bytes. Dit meet programmagrootte en tabelstride. De tabelvariant is offline gecompileerd. Voor de GPU-kosten is een echte draw met descriptor en meerdere zichtbare materialen nodig.
- De bestaande vertex meet 16 bytes. De bitproef controleert alle zes zijden, zestien mogelijke niveaus en slotwaarden van 0 tot 0xffffff naast het gereserveerde kruisvizierbit. De registerproef verifieert 400 aanvullingen in omgekeerde registratievolgorde en een extra namespace waardoor bestaande sessiehandles opschuiven.
- Een in-memory JSON-proef vertaalt echte v1- en v2-editstructuren bij een verticale sectiegrens, negatieve sectie-Y en expliciete lucht. Twee ontbrekende sleutels delen een visueel fallbackslot en houden aparte wereldhandles. Na serialisatie en herinstallatie resolveert de oorspronkelijke sleutel opnieuw. Dit is een proef van identiteit en adressering. De volledige v3-reader, schijfconversie en crashbestendigheid van die conversie zijn nog te bouwen.

## Reproductie

~~~powershell
dotnet build -c Release --no-restore
$env:DOTNET_TieredCompilation = '0'
dotnet exec bin/Release/net10.0/Voxelith.dll --material-storage-study
~~~

De drie processen draaiden na elkaar op .NET 10.0.14 x64, met tiered compilation uit om hercompilatie tijdens de korte meetlussen te vermijden. Controleer bij herhaling ook histogrammen, payload, vertexaantallen en shaderbytes. Tijden variëren met de machine. [Run 1](run-1.txt) · [Run 2](run-2.txt) · [Run 3](run-3.txt)

De Release-build gaf nul waarschuwingen. De bestaande sectie-, v1-save- en Vertical-smoketests slaagden, inclusief mislukte writes en v2-herstel. De bestaande renderer doorliep de diepteproef op een RTX 2070 SUPER met het lokale Khronos-manifest en synchronisatievalidatie. De loader bevestigde de laag op instance en device. Er verschenen geen validatiefouten of -waarschuwingen. Op 2.056–2.096 horizontale voxels werden 58 axiale en 178 diagonale LOD 6-pixels gevonden. Dit controleert het bestaande drawpad na het delen van de shadercompiler met de offline proef. [Referentie en oorspronkelijke zichtproef](../../volumetric-lod.md)
