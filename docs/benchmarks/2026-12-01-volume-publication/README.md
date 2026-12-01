# Mijlpaal C – volledige en lokale meshpublicatie

De vergelijking draait op de RTX 2070 SUPER met seed 1337, 1920 × 1080, Immediate en GPU-frustumculling. Elk paar draait dezelfde route, instellingen en edits met eerst `full` en dan `local`. Hills, Flat en Alpine gebruiken de volumetrische compatibiliteitsroute uit B. Er zijn twee XZ-detailvensters, 7 × 7 en 15 × 15, beide met verticale detailradius 3. De verticale test gebruikt de wereld van 65.536 voxels hoog, een venster van 15 × 15 × 11 en zichtafstanden van 2.048 XZ en 1.024 Y. Het stresspaar herhaalt de route met abrupte richtingswissels en teleports op de standaardhoogte van 4.096 voxels.

~~~powershell
dotnet build -c Release
foreach ($radius in 3, 7) {
    foreach ($world in 'hills', 'flat', 'alpine') {
        foreach ($mode in 'full', 'local') {
            dotnet exec bin/Release/net10.0/Voxelith.dll --compat-benchmark $world volume --detail-radius $radius --volume-publication $mode
        }
    }
}
foreach ($route in 'tall', 'stress') {
    foreach ($mode in 'full', 'local') {
        dotnet exec bin/Release/net10.0/Voxelith.dll --volume-benchmark $route --volume-lod6 --detail-radius 7 --vertical-radius 5 --lod-horizontal 2048 --lod-vertical 1024 --volume-publication $mode
    }
}
~~~

[Matrix met zestien runs](matrix.csv). De lokale runmappen onder `artifacts/benchmarks` bevatten `summary.json`, `frames.csv` en `publication.csv`. De historische [mijlpaal A-vergelijking](../../volumetric-lod.md#mijlpaal-a--volumetrische-lod-06) en [mijlpaal B-vergelijking](../2026-11-30-legacy-volume/README.md) blijven apart beschikbaar.

## Meetdefinities

- Eerste dekking meet de eerste presentatie met terrein. Eerste detail meet de eerste presentatie met een LOD 0-mesh bij de editfixture. Eerste dekking en eerste detail beginnen bij de start van streaming. Volledig herstel meet vanaf het einde van de vlucht tot een afgeronde selectie met lege uploadwachtrij. De verticale stressroute eindigt met een terugkeer na 6,5 s en telt 9 s vlucht.
- Upload-to-present omvat nieuwe meshes die zijn geüpload en voor het eerst actief werden op een gepresenteerd frame. Lege meshes en verworpen uploads vallen buiten de latencypercentielen. Edit-to-present meet voor elk van de vier bewerkingen de eerste presentatie waarop de nieuwe materiaalmesh bij de fixture actief is.
- Actieve groepen zijn gepubliceerde groepen uit de huidige of laatst gestarte overgang. Wachtende groepen moeten nog publiceren. Een volledige partitie telt als één groep. `GroupsPublished` telt publicaties over de hele run.
- Gestagede meshpayload telt GPU-allocaties die buiten de actieve tekenlijst vallen. De arena meet gereserveerde capaciteit en vrije ruimte. Externe fragmentatie is `1 − grootste vrije reeks / totale vrije ruimte`. De ruwe trace registreert ook de gaten binnen het benutte arenabereik afzonderlijk van de vrije staart.
- Frametijd loopt van renderstart tot renderstart. De meting koppelt het vorige Vulkan-frame en de huidige streamingfase aan dat interval. De streamingtijd omvat de synchrone LOD-planning, groepspublicatie, workerplanning en verwerking van uitkomsten. De Vulkan-fasen en .NET-pauzeteller helpen de grootste uitschieters te verklaren. GC-tijd kan samenvallen met andere blokken en telt daar niet nogmaals bij.

## Resultaten

Per cel staat eerst `full` en daarna `local`.

| Route | Eerste terrein (s) | Eerste detail (s) | Volledig herstel (s) | Upload → present p95 (ms) | Vlucht-p99 (ms) |
| --- | ---: | ---: | ---: | ---: | ---: |
| Hills 7 × 7 | 0,72 / 0,75 | 1,42 / 1,31 | 0,16 / 0,05 | 121 / 129 | 1,66 / 1,75 |
| Hills 15 × 15 | 0,72 / 0,92 | 1,78 / 1,97 | 0,59 / 0,30 | 382 / 620 | 1,97 / 2,15 |
| Flat 7 × 7 | 0,68 / 0,94 | 1,43 / 1,56 | 0,12 / 0,01 | 93 / 120 | 1,64 / 1,65 |
| Flat 15 × 15 | 0,91 / 0,74 | 1,80 / 1,75 | 0,51 / 0,12 | 294 / 567 | 1,88 / 2,09 |
| Alpine 7 × 7 | 0,49 / 0,49 | 1,54 / 1,45 | 0,26 / 0,13 | 148 / 184 | 1,80 / 1,95 |
| Alpine 15 × 15 | 0,50 / 0,49 | 2,44 / 2,08 | 0,91 / 0,40 | 398 / 798 | 2,27 / 2,92 |
| Vertical 65.536 hoog | 0,76 / 0,94 | 3,96 / 3,72 | 4,34 / 3,07 | 2.128 / 2.030 | 2,48 / 2,20 |
| Vertical stress | 0,89 / 0,96 | 4,04 / 3,66 | 1,59 / 1,21 | 2.092 / 3.161 | 2,31 / 2,35 |

De eerste grove preview gebruikt in beide paden een volledige wisseling. Variatie in de tijd tot die eerste presentatie is hier dus geen aangetoond effect van lokaal publiceren. De detailmesh bij de editfixture wordt tijdens het opstarten in dezelfde transactie als de andere eerste detailmeshes actief. Het lokale pad kan meshes al uploaden terwijl de rest van hun groep nog wordt gegenereerd. Dat kan upload-to-present verlengen terwijl het herstel van de hele selectie versnelt.

Alle acht paren herstelden in deze meting sneller met lokale publicatie. De lokale runs registreerden maximaal drie actieve en vier wachtende groepen. Edit-to-present lag op 9,7–20,6 ms voor `full` en 14,6–23,0 ms voor `local`. De gemiddelde hoofdthreadtijd per vluchtframe lag op 0,070–0,114 ms voor `full` en 0,071–0,143 ms voor `local`. De GPU-gemiddelden waren respectievelijk 0,053–0,345 ms en 0,062–0,363 ms.

De maximale actieve meshpayload was 18,82 MiB voor `full` en 27,56 MiB voor `local`. De gestagede pieken waren respectievelijk 15,77 en 19,49 MiB. Beide modi reserveerden maximaal 64 MiB arena. De gaten binnen het benutte deel piekten op 20,64 en 27,21 MiB. De grootste externe fragmentatie was respectievelijk 96,6% en 94,0%. Deze maxima kunnen op verschillende frames vallen. Er waren geen budgetfallbacks en geen vluchtframes buiten de actieve dekking in de verticale paren. De bestaande harde limieten blijven gelden.

## Langste frames

In de zes compatibiliteitsroutes met volledige publicatie waren de langste vluchtframes 13,02–18,42 ms. Daarvan zat 11,10–13,32 ms in de synchrone LOD-planfase. De vorige complete Vulkan-aanroep kostte op diezelfde frames circa 1,09–1,47 ms. Daarmee is het eerdere patroon gereproduceerd en is het grootste gemeten aandeel toe te wijzen aan LOD-planning op de hoofdthread. De oude B-traces bevatten geen metingen per fase. De uitspraak geldt voor deze herhaling van dezelfde routes.

De nieuwe groepsplanning valt in dezelfde synchrone fase. In de hoge verticale wereld steeg het maximum van 20,03 naar 60,24 ms, waarvan 58,18 ms in LOD-planning zat. In de stressroute ging het maximum van 20,66 naar 45,84 ms, waarvan 43,97 ms in LOD-planning. Lokaal publiceren geeft op deze routes sneller volledig herstel, met hogere individuele frametijdpieken. Daarom blijft het een opt-in.

## Regressies en Vulkan

De Release-build slaagde zonder waarschuwingen. `--publication-smoke` test aangrenzende verfijning en coarsening, onafhankelijke groepen met vertraagde uploads, twee aangrenzende sectie-edits, verouderde resultaten, omkeren en een verre teleport. Tijdens de tussenpartities controleert de test volledige dekking zonder overlappende bricks, de 2:1-verhouding en actuele gridreferenties bij de grensmeshes. Ook de volume-, verticale, sectie-, Alpine-, planner-, save-, streaming-, grafische en Vulkan-lifetime-smokes slaagden.

Met `VK_LAYER_KHRONOS_validation` actief vergeleken vier lokale Verify-runs 9.592.827 GPU-kandidaten en zes arenakopieën. De lokale zichttest gaf opnieuw 58 axiale en 178 diagonale LOD 6-pixels op 2.056–2.096 horizontale voxels. De grafische verificatie en een afzonderlijke brede lokale stressrun gaven nul Vulkan-validatiefouten en -waarschuwingen. De uitvoer staat in `artifacts/benchmarks/publication-validation-20261201T152830`.
