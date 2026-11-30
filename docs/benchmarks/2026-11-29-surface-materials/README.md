# Oppervlaktebewuste LOD-materialen

Op de RTX 2070 Super draaiden drie Release-runs per materiaalvariant op dezelfde `lod-flight-v1`-route. De runs gebruikten seed 1337, 2.460 frames op 1920 × 1080 en CPU-frustumculling. De checkpoints en cameraposities kwamen frame voor frame overeen. Een afzonderlijke verificatierun vergeleek 529.795 GPU-commando's met de CPU-selectie.

| Metriek | Volumemateriaal | Oppervlak per zijde |
| --- | ---: | ---: |
| Mediane frametijd | 1,07–1,11 ms | 1,06–1,07 ms |
| p99-frametijd | 1,43–1,73 ms | 1,37–1,44 ms |
| Mediane GPU-tijd | 0,151–0,153 ms | 0,151 ms |
| Mediaan LOD-build inclusief meshing | 0,46–0,51 ms | 0,57–0,64 ms |
| Mediaan build op LOD 2 | 0,63–0,70 ms | 0,90–0,94 ms |
| Mediaan build op LOD 6 | 1,46–1,63 ms | 2,87–3,12 ms |
| Mediane managed allocaties per build | 101–103 KiB | 94,6 KiB |
| Piek resident meshdata | 5.432.832 B | 5.202.048 B |
| Gereserveerde Vulkan-vertexarena | 8 MiB | 8 MiB |

De buildmeting start op de worker en omvat bemonstering, materiaalkeuze en meshing. Wachttijd in de queue, snapshotkopieën op de renderthread en GPU-upload vallen buiten die scope. Elke run bevat ook de tijdens opwarming voltooide builds en LOD 0-fallbacks. Gewijzigde materiaalgrenzen kunnen quads samenvoegen of splitsen, waardoor de resident meshdata verschilt bij dezelfde voxelbezetting. Het nieuwe pad leent per actieve coarse worker een hoogtecache van 48 KiB uit een pool. Managed allocaties per build meten nieuw toegewezen geheugen en omvatten hergebruikte buffers alleen als er een nieuwe poolbuffer wordt toegewezen.

De tests controleren dat begraven steen onder een grasoppervlak aanwezig blijft zonder de bovenzijde over te nemen. Ze gebruiken ook materiaal-ID's buiten het huidige palet, verven een oppervlak tussen de reguliere steekproefpunten, blokkeren een blootgestelde wand met een edit in de buurtegels en keren de volgorde van de edits om. Het verwachte resultaat blijft deterministisch. De controle van greedy meshes verifieert de materiaalgrenzen van alle in het testvolume blootgestelde vlakken.

[Ruwe frametraces en samenvattingen van de zeven runs](raw-runs.zip)
