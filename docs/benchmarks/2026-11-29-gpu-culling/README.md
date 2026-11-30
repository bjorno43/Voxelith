# CPU- en GPU-frustumculling

Op 29 november 2026 draaiden drie Release-runs per modus op de RTX 2070 Super met driver 621.01. Elke run gebruikte dezelfde route en checkpoints van `lod-flight-v1`, met 2.460 frames op 1920 × 1080, immediate present en een verborgen venster. Elke modus gebruikte dezelfde gedeelde vertexopslag, projectie en grafische pipeline. De volgorde waarin streamingjobs klaar waren gaf kleine verschillen in het aantal kandidaten.

| Metriek | Zonder culling | CPU-frustumculling | GPU-frustumculling |
| --- | ---: | ---: | ---: |
| Mediane frametijd per run | 1,83–1,88 ms | 1,16–1,23 ms | 1,10–1,12 ms |
| p99-frametijd per run | 3,05–4,36 ms | 1,73–2,70 ms | 2,04–2,87 ms |
| p99,9-frametijd per run | 4,10–5,43 ms | 3,49–4,06 ms | 2,61–3,69 ms |
| Mediane GPU-tijd | 0,868–0,873 ms | 0,235–0,239 ms | 0,241–0,242 ms |
| Mediane CPU-tijd voor terreincommando's | 0,097–0,098 ms | 0,092–0,094 ms | 0,012–0,015 ms |
| Mediane CPU-tijd voor record en submit | 0,146–0,150 ms | 0,131–0,144 ms | 0,057–0,063 ms |
| Gemiddelde Vulkan-drawaanroepen voor terrein | 185–186 | ongeveer 47 | 1 |

De CPU-meting voor terrein omvat het verzamelen van kandidaten, culling of compute-dispatch vastleggen en de draw-aanroepen vastleggen. De bredere record- en submitmeting omvat ook de andere commando's voor het frame. De gedeelde vertexbuffer reserveerde 32 MiB.

De GPU schrijft één indirect commando per kandidaat. Een afgekeurde kandidaat krijgt nul instanties. De draw gebruikt de kandidaten in dezelfde volgorde als de CPU, met één Vulkan-aanroep voor het terrein. Het interactieve prototype gebruikt standaard CPU-culling. Op deze drie runs had dat pad de lagere p99. GPU-culling had lagere mediane CPU-kosten en een lagere mediane frametijd. [Khronos-voorbeeld voor multi-draw indirect](https://docs.vulkan.org/samples/latest/samples/performance/multi_draw_indirect/README.html)

De verificatierun vergeleek 472.875 GPU-commando's, verdeeld over 2.608 frames inclusief opwarming, met de CPU-referentie. Een afzonderlijke Vulkan-readback leverde op twee camerastandpunten identieke 720 × 480-framebuffers op voor de oude renderer, directe draws zonder culling, CPU-culling en GPU-culling. De CPU-formule en GPU-shader gebruiken dezelfde Vulkan-frustumvlakken.

~~~powershell
dotnet run -c Release -- --lod-benchmark unculled
dotnet run -c Release -- --lod-benchmark cpu
dotnet run -c Release -- --lod-benchmark gpu
dotnet run -c Release -- --lod-benchmark verify
~~~

[Ruwe traces en samenvattingen van de tien runs](raw-runs.zip)
