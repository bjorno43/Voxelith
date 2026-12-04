# Clustered forward lighting op voxelterrein

Vier logaritmische diepteschijven met lokale bronprioriteit brengen in de dichte nederzetting veel van de verlichting terug. Op de volledige heen- en terugvlucht op 1080p behield dit profiel met budget 32 **92,3%** van het directe licht. De globale lijst en de tweedimensionale tegels uit dezelfde referentie behielden respectievelijk 19,7% en 22,8%. De CPU-kosten van de lokale lijstopbouw op de renderthread maken deze uitvoering ongeschikt als interactief kwaliteitsprofiel. De globale lijst blijft de standaard. De proef blijft afzonderlijk reproduceerbaar en verdere optimalisatie van lichtselectie is geparkeerd.

![Pose 70. Boven globaal 32 en tweedimensionale tegels met cap 32. Onder vier diepteschijven met lokale prioriteit en de alle-bronnenreferentie.](vergelijking.png)

De gebouwen in de tweede rij en de straat rechts maken het verschil zichtbaar. Voor alle vier de beelden zijn dezelfde textures, camera en terreinmeshes gebruikt. De globale momentopname linksboven gebruikt de oorspronkelijke score zonder historie. De globale kwaliteitscijfers in de tabellen gebruiken de bestaande gestabiliseerde lijst.

## Diepte en prioriteit

Het rooster heeft tegels van 32 × 32 native pixels. De CPU projecteert elke geregistreerde lichtbol met de conservatieve schermprojectie van de tegelproef. Bronnen blijven in aanmerking komen wanneer ze de near plane snijden, de camera omsluiten of vanaf buiten beeld een ontvanger bereiken. Onafhankelijk hiervan overlapt de bol alle schijven tussen zijn kleinste en grootste diepte, met een kleine afrondingsmarge. De schijven beslaan het hele camerabereik van 0,1 tot 4.662 voxels bij een LOD-afstand van 2.048 × 512.

Beide processoren vergelijken dezelfde geüploade float-grenzen. De CPU gebruikt de positieve camera-space diepte van de camera-relatieve positie. In de perspectivische terreinshader is die diepte gelijk aan `1 / gl_FragCoord.w`. Een ontvanger precies op een binnengrens hoort bij de volgende schijf. De originele vlaknormaal, afstandsverzwakking en terreingeometrie zijn gedeeld met het globale pad.

De eerste selectieregel neemt per cluster de kandidaten met de hoogste bestaande camerascore. De tweede berekent bij overflow de kortste afstand van de bron tot een camera-space AABB die het hele ontvangende cluster omsluit. Met die afstand, de kleurpiek, intensiteit en het bereik berekent zij een bovengrens voor de directe bijdrage. De werkelijke ontvanger, vlaknormaal en materiaalkleur zijn op dit moment onbekend. Gelijke scores worden op stabiele runtime-ID geordend. De CPU sorteert de kandidaten van ieder vol cluster voor de lokale regel opnieuw. De camerascore heeft één sortering per frame nodig. Beide regels gebruiken dezelfde kandidaten. Een enkele schijf over de volledige beelddiepte dient als controle voor het effect van uitsluitend lokale prioriteit.

De nederzetting gebruikt de bestaande lampverdeling met seed 7331. Alpine en Vertical gebruiken wereldseed 1337. Alle directe verlichting in deze proef is ongeoccludeerd. De offline proef leest zichtbare ontvangers uit de bestaande Vulkan-diepte- en kleurprobe. De selectie ziet uitsluitend de camera en de lichtbronnen. De referentie evalueert elke geregistreerde lamp op iedere ontvanger. De brede vergelijking gebruikt 15 van de 141 vaste 1080p-camerastanden, met opeenvolgende paren voor de temporele meting, inclusief de omkering. Het betreft 36.262 geldige oppervlaktemonsters in de nederzetting. De andere werelden hebben eigen aantallen. De som van de directe bijdrage, de bewaarde bijdrage en het aantal ontvangers zijn voor de beschikbare globale en tegelcontroles op dezelfde standen tegen het vorige checkpoint gecontroleerd. De volledige vlucht van 141 standen is daarna apart doorgemeten voor de gekozen lokale regel.

### Ablatie in de dichte nederzetting

De waarden hieronder zijn percentages van de lineaire directe lichtbijdrage op dezelfde 15 standen met 512 bronnen. Cap 32 en cap 64 gelden per cluster. De proef telt verlies door de harde buffergrens mee.

| Schijven | Verdeling | Camera / 32 | Lokaal / 32 | Camera / 64 | Lokaal / 64 |
| --- | ---: | ---: | ---: | ---: | ---: |
| 1 | Lineair | 23,2 | 60,0 | 54,0 | 91,4 |
| 4 | Lineair | 23,2 | 61,6 | 54,0 | 93,5 |
| 4 | Logaritmisch | 26,7 | 91,9 | 60,5 | 99,6 |
| 8 | Lineair | 23,2 | 63,0 | 54,0 | 94,2 |
| 8 | Logaritmisch | 28,0 | 95,7 | 61,7 | 99,8 |
| 16 | Lineair | 23,2 | 64,8 | 54,0 | 94,9 |
| 16 | Logaritmisch | 43,6 | 98,5 | 85,8 | 100,0 |
| 32 | Lineair | 23,2 | 70,8 | 54,0 | 97,6 |
| 32 | Logaritmisch | 48,8 | 99,4 | 90,5 | 87,7 |

Bij vier schijven ligt de eerste lineaire binnengrens al op circa 1.166 voxels. De hele kwaliteitsmeting ligt binnen 180 voxels van de camera. Logaritmische schijven onderscheiden juist de straten, daken en gebouwen op die afstanden. Met één schijf verbetert de lokale score cap 32 van 23,2% naar 60,0%. Vier logaritmische schijven tillen de camerascore naar 26,8% en de lokale score naar 91,9%. De twee ingrepen hebben dus aantoonbaar afzonderlijke effecten.

### Zichtbare ontvangers per scène

Elke cel geeft behouden direct licht bij **cap 32 / cap 64** op de offline standen. De varianten zijn vóór de native timing geselecteerd. Vier logaritmische schijven met lokale prioriteit benaderden bij cap 64 de referentie in de dichte nederzetting. Zestien logaritmische schijven met camerascore boden een goedkoper alternatief voor sortering in elk vol cluster.

| Scène | Globaal | 2D | 4 log, lokaal | 16 log, camera |
| --- | ---: | ---: | ---: | ---: |
| Nederzetting 128 | 50,5 / 87,2 | 96,2 / 100,0 | 100,0 / 100,0 | 100,0 / 100,0 |
| Nederzetting 512 | 21,3 / 41,9 | 23,2 / 54,0 | 91,9 / 99,6 | 43,6 / 85,8 |
| Klein en verspreid 512 | 59,4 / 84,9 | 100,0 / 100,0 | 100,0 / 100,0 | 100,0 / 100,0 |
| Sterke overlap 512 | 5,7 / 12,1 | 5,7 / 12,2 | 8,3 / 18,3 | 5,7 / 12,2 |
| Alpine 512 | 63,1 / 73,7 | 72,4 / 95,0 | 74,2 / 98,7 | 80,7 / 98,8 |
| Vertical 512 | 93,7 / 99,5 | 100,0 / 100,0 | 99,4 / 100,0 | 100,0 / 100,0 |

De kwaliteits-CSV bevat per configuratie de gemiddelde, p95- en maximale helderheidsfout in weergegeven sRGB8-luminantiestappen. De temporele maat vergelijkt dezelfde zichtbare ontvanger met zijn selectie op de vorige camerapositie, na herprojectie en dieptetoets. Ze telt sprongen boven twee en tien stappen. De evaluaties per fragment zijn de gemiddelde en grootste werkelijke lijstlengte op de bemonsterde terreinoppervlakken. Overdraw en helperinvocaties vallen buiten die schatting. [Alle 240 offline configuraties](quality.csv)

Bij 512 gemengde bronnen en cap 32 daalde de gemiddelde helderheidsfout op de 15 standen van 54,48 stappen met 2D-tegels naar 5,17 met vier lokaal geprioriteerde schijven. Toch steeg het aandeel gematchte ontvangers met een selectiesprong boven twee stappen van 3,71% naar 4,03%. Met cap 64 hield dezelfde lokale regel 99,58% van de bijdrage vast en daalde het sprongpercentage naar 0,70%. In de verspreide fixture waren alle directe bijdragen al aanwezig bij cap 32. Vier schijven brachten het gemiddelde van 6,98 naar 6,16 evaluaties per zichtbaar monster, met een maximum van 28. In de sterk overlappende fixture bleven alle 32 evaluaties nodig en ging zelfs met lokale prioriteit ruim 91% van de bijdrage verloren.

De volledige kwaliteitscontrole bij de andere beeldverhouding gebruikte 503.042 ontvangers over 141 ultrawide-standen. Vier lokale schijven met cap 32 behielden **92,58%**. De bijbehorende globale en 2D-referenties behielden 20,12% en 22,88%. Zestien schijven met camerascore en cap 64 behaalden 80,92% op diezelfde ontvangers. Deze standen zijn afzonderlijk van de native timing gerenderd op een 688 × 284-proberaster met de werkelijke ultrawide-tegelgrenzen.

## Buffergrens en verlies

Een volledig bitmasker van het register zou 512 bytes per cluster vragen. Op ultrawide zijn er 108 × 45 schermtegels. Met 32 schijven zou alleen het masker daarmee 75,94 MiB kosten. Een vaste lijst van 64 ongecomprimeerde 16-bit indices voor elk cluster zou 18,98 MiB kosten, plus de directory.

Beide gemeten varianten gebruiken dezelfde bestaande GPU-bufferreservering als de 32-pixeltegelproef. Elke clusterheader bevat een woordoffset en een 7-bit aantal. Lege clusters krijgen een nulheader. Identieke lijsten kunnen hun payload delen via een vaste cache van 16.384 hashingangen en een volledige inhoudsvergelijking. Bij een hashbotsing kan later een tweede kopie van dezelfde lijst ruimte innemen. De behouden lidmaatschappen blijven deterministisch. De bitsetvariant schrijft per unieke lijst één bit per **geprojecteerde** bron, afgerond op 32. De indexvariant pakt twee 16-bit indices per woord. Een fragment leest dan uitsluitend de indices van zijn eigen lijst. De directory wordt elk frame volledig geschreven, ook wanneer veel clusters leeg zijn. Op ultrawide kost de directory 77.760 bytes voor vier schijven en 311.040 bytes voor zestien. De afzonderlijke records gebruiken camera-relatieve posities en blijven 32 bytes per bron.

De harde grenzen zijn 4.096 geregistreerde bronnen, 64 bronnen per cluster en 32.768 XY-tegels. Er gelden daarnaast maximaal 32 schijven en 262.144 logische clusters. Directory en payload delen de bestaande woordcapaciteit van de tegelbuffer. De Vulkan-opstart controleert descriptorlimieten, opslagbereik en allocatiebudget voor beide SSBO's. Als een nieuwe lijst niet meer past, blijft haar header leeg. Geometrie, emissie en omgevingslicht blijven beschikbaar. De opbouwvolgorde is vast, van voor naar achter en dan per rij. `overflow` telt clusters boven hun lokale cap, `dropped` alle geweigerde bron-clusterparen en `poolDrops` het deel daarvan door de harde buffergrens.

Op de brede kwaliteitsproef raakte alleen 32 logaritmische schijven met lokale prioriteit en cap 64 in de dichte nederzetting de harde buffergrens. Over 15 standen werden daardoor nog 2.021.252 paren geweigerd. Het behoud daalde daar tot 87,7%. Het registermaximum, de GPU-bufferlimiet en het 16-byte terreinvertexformaat zijn behouden.

De dichte ultrawide-timingvlucht met vier schijven en cap 32 registreerde 2.786.080 overvolle clusters in 192 frames en 108.128.691 geweigerde bron-clusterparen. Eenzelfde bron kan in meerdere schijven voorkomen. Het aantal geweigerde paren over verschillende roostergroottes zegt daarom minder over het beeld dan de behouden energie op zichtbare ontvangers. Bitsets en indexlijsten hadden hier exact dezelfde overflow en pasten allebei in 2,50 MiB gereserveerde GPU-lichtbuffers inclusief records, uniformbuffer en materiaalemissie. De CPU-arrays gebruikten 3,00 MiB, exclusief arrayheaders en het gedeelde register.

Bij cap 32 schreven bitsets gemiddeld 243 kB per frame en gepakte indices 291 kB. Bij cap 64 werd dat 284 en 579 kB. De bitsets profiteren in deze dichte scène van veel gedeelde lijsten en een relatief klein aantal geprojecteerde records. De indexshader heeft juist bij weinig relevante lampen een korte lus. De meetmatrix geeft de kosten per verdeling en het piekverkeer.

## Native GPU en frametijden

De native vluchten gebruiken GPU-culling, textures, AO uit, de incrementele planner en volledige publicatie. Elke route heeft dezelfde 192 frames, seed, camera's, resolutie en geometrie als de overeenkomstige controle. Framepercentielen meten ook streaming, wachten en presentatie. De afzonderlijke fragmentproef wisselt op exact dezelfde stilstaande geometrie de oorspronkelijke en de belichte fragmentpipeline af in ABBA-volgorde. Per stand en profiel zijn 48 GPU-timestampmetingen per pipeline bewaard, na opwarming. Het verschil in gemiddelde GPU-tijd schat de extra kosten van de belichte shader op die camera, inclusief verlichtingstoegang en berekening. Er is geen aparte lichtselectie-dispatch.

| Raster | Cap | Profiel | CPU-selectie (ms) | CPU-lijsten (ms) | GPU (ms) | Frame p95 (ms) | Frame p99 (ms) |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| 1080p | 32 | global | 0,12 | 0,00 | 0,90 | 3,47 | 4,83 |
| 1080p | 32 | tile32 | 0,13 | 0,07 | 1,16 | 4,49 | 5,74 |
| 1080p | 32 | 16-camera-packed | 0,13 | 2,32 | 1,04 | 6,72 | 7,44 |
| 1080p | 32 | 4-local-packed | 0,09 | 15,44 | 1,15 | 22,02 | 24,30 |
| 1080p | 32 | 4-local-bits | 0,09 | 15,21 | 1,09 | 22,33 | 25,00 |
| 1080p | 64 | global | 0,14 | 0,00 | 1,63 | 4,63 | 8,56 |
| 1080p | 64 | tile32 | 0,13 | 0,12 | 2,40 | 6,14 | 6,80 |
| 1080p | 64 | 16-camera-packed | 0,13 | 3,00 | 1,82 | 8,54 | 9,26 |
| 1080p | 64 | 4-local-packed | 0,09 | 11,30 | 2,04 | 19,06 | 21,33 |
| 1080p | 64 | 4-local-bits | 0,09 | 10,93 | 2,02 | 18,95 | 20,74 |
| 1420p | 32 | global | 0,11 | 0,00 | 1,90 | 6,95 | 7,34 |
| 1420p | 32 | tile32 | 0,12 | 0,17 | 3,06 | 8,74 | 9,09 |
| 1420p | 32 | 16-camera-packed | 0,10 | 5,22 | 2,52 | 13,92 | 15,51 |
| 1420p | 32 | 4-local-packed | 0,10 | 35,23 | 3,04 | 48,94 | 51,81 |
| 1420p | 32 | 4-local-bits | 0,10 | 34,18 | 2,89 | 45,14 | 54,48 |
| 1420p | 64 | global | 0,05 | 0,00 | 3,72 | 9,32 | 9,75 |
| 1420p | 64 | tile32 | 0,12 | 0,18 | 4,64 | 11,49 | 11,89 |
| 1420p | 64 | 16-camera-packed | 0,10 | 6,78 | 3,83 | 17,02 | 19,04 |
| 1420p | 64 | 4-local-packed | 0,10 | 26,84 | 5,89 | 41,91 | 44,04 |
| 1420p | 64 | 4-local-bits | 0,10 | 24,88 | 5,19 | 40,72 | 42,90 |

Op de andere ultrawide-routes laat de CPU-opbouw bij cap 32 zien hoe sterk de kosten van de bronverdeling afhangen.

| Scène | CPU 4 lokaal (ms) | GPU globaal (ms) | GPU 2D (ms) | GPU 4 lokaal (ms) | Frame p99 4 lokaal (ms) |
| --- | ---: | ---: | ---: | ---: | ---: |
| Nederzetting 128 | 1,15 | 1,59 | 1,99 | 1,84 | 9,34 |
| Klein en verspreid 512 | 0,51 | 1,56 | 0,91 | 0,81 | 7,34 |
| Sterke overlap 512 | 199,61 | 1,92 | 2,27 | 2,75 | 279,64 |
| Alpine 512 | 11,85 | 2,73 | 3,72 | 3,36 | 25,20 |
| Vertical 512 | 0,36 | 2,97 | 1,18 | 0,97 | 5,87 |

Op ultrawide hielden zestien schijven met camerascore en cap 32 de CPU-lijstopbouw op 5,22 ms in de dichte nederzetting. De vijftien kwaliteitsstanden op 1080p lieten met die selectie 43,6% lichtbehoud zien, dicht bij de globale cap 64 met 41,9%. Met cap 64 bracht de camerascore het behoud op 85,8%, maar op de ultrawide-timingroute kwam het frame-p99 dan uit op 19,04 ms. Van de twee native clusterprofielen behielden vier lokale schijven in de dichte nederzetting het meeste licht bij dezelfde cap. Hun frame-p99 overschreed zelfs bij cap 32 ruim een frame van 16,67 ms.

De gepaarde fragmentmeting op de dichte ultrawide-nederzetting levert de volgende schatting voor de extra GPU-tijd boven de oorspronkelijke terreinshader op.

| Cap | Globaal (ms) | 2D (ms) | 16 camera, indices (ms) | 4 lokaal, indices (ms) | 4 lokaal, bits (ms) |
| --- | ---: | ---: | ---: | ---: | ---: |
| 32 | 1,54 | 2,89 | 2,38 | 2,29 | 2,18 |
| 64 | 4,73 | 6,99 | 3,86 | 4,76 | 5,48 |

De volledige CSV geeft ook projectie/sortering, lijstopbouw, gemapte kopietijd, werkelijke en maximale uploadbytes, bufferreserveringen en gehele-frame-p50/p95/p99/max. Dit is een beperkte meting op één GeForce RTX 2070 SUPER met driver 621.01. De routeconfiguraties zijn eenmaal uitgevoerd. De 48 paren van de fragmentproef zijn herhaalde metingen van één camerastand. [Native matrix](native.csv) · [Afzonderlijke fragmentmetingen](fragments.csv)

## Verificatie en reproductie

De clusterregressie controleerde 127.994 punten in zichtbare lichtvolumes en 202.752 lidmaatschappen voor de twee bufferindelingen, inclusief getekende wereldcoördinaten, near/far, exacte schijfgrenzen, stabiele ID's en een lege herbouw. De sterkste configuratie die de pool vulde is tweemaal op dezelfde camera opgebouwd. De headers bleven binnen de buffer en zowel de payload als het geregistreerde verlies waren identiek. Een herhaling met de definitieve Release-build reproduceerde alle 40 kwaliteitsregels voor 128 bronnen tot op de vastgelegde precisie, exclusief de CPU-timer.

Alle 84 native routes eindigden met dezelfde drawkeys en meshpayload als hun geometrische referentie. Bij in totaal 4.032 geïsoleerde lichtmutaties bleven de terreinmeshtaken, meshuploads en beide voxelrevisiedelta's nul. Geen geselecteerd native profiel putte zijn lijstpool uit. De 32-schijvengrensproef staat afzonderlijk in de offline matrix.

De Vulkan-validatielaag inclusief synchronisatiecontrole is geverifieerd op Alpine en Vertical met AO, en op beide kwaliteitsresoluties. Op de 1080p-route leverden CPU- en GPU-culling en beide bufferindelingen identieke controlebeelden én identieke kwaliteitsrecords voor alle 141 standen. De grootste fout-p95 per stand tussen analytische kleur en clusterfragmentshader bleef onder één sRGB8-stap per kanaal. De bestaande tests voor onder meer volumetrische selectie, geometrische grenzen, publicatie, saves, materialen, textures, AO, twee kilometer zichtafstand en Vulkan-resourcelevensduur slaagden, evenals de globale en tweedimensionale lichtcontroles. Release, AoPilot en QualityPilot bouwden zonder waarschuwingen.

Voer de commando's vanaf de repositoryroot uit. Gebruik voor de verificatiefase de Khronos-validatielaag met synchronisatiecontrole zoals in de tegelproef. Offline captures schrijven lokale receiverbestanden die door de CPU-proef opnieuw kunnen worden ingelezen.

```powershell
dotnet build -c Release
dotnet exec bin/Release/net10.0/Voxelith.dll --cluster-light-smoke
python Benchmarks/run_cluster_lights.py artifacts/benchmarks/clusters offline
python Benchmarks/run_cluster_lights.py artifacts/benchmarks/clusters/native native
python Benchmarks/run_cluster_lights.py artifacts/benchmarks/clusters/fragments fragments
python Benchmarks/run_cluster_lights.py artifacts/benchmarks/clusters/validation verify
python Benchmarks/summarize_cluster_lights.py artifacts/benchmarks/clusters artifacts/benchmarks/clusters/report
```

Voor alleen het onderste linkerbeeld en de volledige kwaliteitstrace van dat profiel volstaat één proces.

```powershell
dotnet exec bin/Release/net10.0/Voxelith.dll --cluster-route settlement 1080 512 mixed artifacts/benchmarks/cluster-beeld 4 log local packed 32 quality --textures on
```

[Meetbestanden en validatielogs](metingen.zip) · [Tweedimensionale referentie](../2026-12-04-tiled-forward/README.md)
