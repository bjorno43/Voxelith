# Fragmentkleur en greedy meshing

Op 29 november 2026 draaiden we drie opeenvolgende Release-builds op de RTX 2070 Super met driver 621.01. Per build draaiden de vaste benchmark en de streamingvlucht elk twee keer op 1920 × 1080 in een verborgen Vulkan-venster met immediate present. De vaste route behield zijn gearchiveerde routehash. De streamingcamera en checkpoints kwamen per frame overeen.

1. **CPU-kleur.** Een quad per zichtbaar voxelvlak, met kleur meegegeven per vertex.
2. **Fragmentkleur.** Nog steeds één quad per zichtbaar voxelvlak. De shader berekent de bestaande tint uit de positie. De vertex bevat nu een compacte materiaal- en richtingscode en de chunkorigin gaat per draw mee. De stride daalt van 24 naar 16 bytes.
3. **Greedy meshing.** De vertexindeling en de shader uit stap 2 blijven gelijk. De mesher voegt zichtbare, coplanaire vlakken met hetzelfde materiaal en dezelfde richting samen.

| Metriek | CPU-kleur | Fragmentkleur | Greedy meshing |
| --- | ---: | ---: | ---: |
| Piek resident Vulkan-meshallocaties tijdens streaming | 6.537.024 B | 4.358.016 B | 753.984 B |
| Mediaan GPU-commando’s tijdens streaming | 0,50 ms | 0,34 ms | 0,10 ms |
| Mediaan totale frametijd tijdens streaming | 1,32–1,35 ms | 1,16 ms | 0,95–0,98 ms |
| p99,9 totale frametijd tijdens streaming | 3,15–3,92 ms | 3,04–3,05 ms | 3,14–3,16 ms |
| Mediaan CPU-remeshing per edit op de vaste route | 0,40–0,41 ms | 0,39 ms | 0,56–0,58 ms |

De gecombineerde wijziging verlaagde de piek aan resident Vulkan-meshallocaties met 88,5%. Greedy meshing verlaagde het gebruik met 82,7% ten opzichte van de tussenstap met fragmentkleur. Die tussenstap meet ook de gewijzigde vertexindeling en draw-data. De CPU-tijd voor het opnieuw meshen van een edit nam toe. De GPU-tijd en het resident meshgeheugen namen af.

De geometriecheck bevestigde dat de bovenkant van een plaat van 16 × 16 voxels één quad wordt. De test controleerde ook gemengde materialen, holtes, winding, chunkgrenzen en herbouw na een edit. Beide Vulkan-smoketests slaagden. Het uiterlijk van de tint is tijdens deze runs niet handmatig beoordeeld.

[Ruwe CSV- en JSON-resultaten van alle twaalf runs](raw-runs.zip)
