# M1 — materiaalidentiteit en saveformaat v3

M1 maakt een materiaal herkenbaar over sessies en modsets heen. De historische materialen behouden hun numerieke rang. Een bewerkte voxel in v3 verwijst naar een blijvende sleutel via een woordenlijst. De broncode scheidt dit van de byteopslag van de huidige secties, LOD en renderer. [Register](../World/MaterialRegistry.cs) · [V3-contract](../World/MaterialWorldSave.cs) · [Oorspronkelijk ontwerp en proef](materiaalregister-en-opslag.md)

## Identiteit

Registreer definities met canonieke sleutels zoals `voxelith:stone` en `quarry:rock/basalt`. Namespace en ieder padsegment bevatten één of meer kleine ASCII-letters, cijfers, koppeltekens of underscores. Eén dubbele punt scheidt de namespace van het pad. De maximale lengte is 255 ASCII-bytes. Het register weigert dubbele registraties, ongeldige namen en herdefinitie van lucht.

| Handle en historische save-ID | Sleutel in namespace `voxelith` |
|---|---|
| 0 | air |
| 1–4 | grass, soil, stone, slate |
| 5–8 | snow, bark, leaves, marker |

Een wereld krijgt een onveranderlijk register uit de geïnstalleerde definities en de gevraagde sleutels. Vanaf 9 bepaalt ordinale sleutelsortering de 32-bit handles en de globale tie-breakrang. Ieder ontbrekend materiaal behoudt een afzonderlijke handle en de oorspronkelijke sleutel. Het register biedt daarvoor dezelfde magenta weergavedefinitie en vermeldt de ontbrekende entries via `MissingMaterials`. Een gewijzigde modset kan handles hernummeren. Lees de woordenlijst bij elke opening opnieuw door het wereldregister.

M1 accepteert bij interactief spelen uitsluitend edits voor lucht en geïnstalleerde historische materialen. Dit geldt ook voor een mod die toevallig handle 9 of 255 krijgt. Een v3-save met een gebruikte brede of ontbrekende definitie kan via de opslag-API volledig worden gelezen en herschreven. Interactief openen stopt vóór restore met de betreffende sleutel. Ongebruikte woordenlijstentries mogen blijven staan bij normaal openen en autosaven. De streamer bepaalt afzonderlijk of een sectie resident, leeg, homogeen of gemengd is.

## Bestandscontract

~~~json
{
  "schemaVersion": 3,
  "world": { "seed": 1337, "generatorId": "vertical", "generatorVersion": 1 },
  "sectionSize": 16,
  "minY": -1024,
  "maxYExclusive": 3072,
  "materialKeys": ["quarry:rock/basalt", "voxelith:air"],
  "sections": [
    { "x": -1, "y": -3, "z": 2, "voxels": [
      { "index": 0, "keyIndex": 1 },
      { "index": 4095, "keyIndex": 0 }
    ] }
  ]
}
~~~

Hier bewaart de eerste edit expliciete lucht. Woordenlijstindex nul staat in dit bestand voor basalt. De sectie-index is `localY * 256 + localZ * 16 + localX`. Een ontbrekende edit laat de generator de voxel bepalen. Een lege wereld kan twee lege arrays bevatten. De canonieke writer sorteert sleutels ordinaal, secties op X/Y/Z en edits op index. De reader accepteert andere volgordes met geldige verwijzingen. Ongebruikte gedeclareerde sleutels kunnen bij herschrijven worden behouden door de oorspronkelijke woordenlijst aan `Capture` te geven. De interactieve sessie doet dit automatisch.

De reader controleert de structuur, dubbele JSON-velden, vereiste velden en numerieke typen, sleutels, unieke secties, unieke voxelindices, indexbereiken en de absolute Y-grens van iedere edit. De v3-grenzen zijn 256 MiB JSON per bestand, 1.048.576 sleutels en maximaal 4.096 edits per sectie. De bestands- en woordenlijstlimiet gelden voor v3. De sessie controleert daarnaast generator-ID, generatorversie en gereconstrueerde grenzen vóór restore.

## Conversie en herstel

Sluit de bronwereld en kies een nieuwe doelnaam. Het commando verwacht een bestaande v1- of v2-save.

~~~powershell
dotnet run -c Release -- --convert-save saves/wereld.json saves/wereld-v3.json
dotnet run -c Release -- --world saves/wereld-v3.json
~~~

Een afwijkend historisch byte-ID heeft een expliciete mapping nodig. Een JSON-bestand met bijvoorbeeld `{"241":"quarry:rock/basalt"}` is voldoende wanneer 241 het enige onbekende ID is. Gebruik dan het volgende commando.

~~~powershell
dotnet run -c Release -- --convert-save saves/modwereld.json saves/modwereld-v3.json --legacy-material-map materiaalmap.json
~~~

De converter houdt het bronslot vast. V1-chunkoffsets gaan naar sectie-Y en lokale index met deling en rest door 4.096. V2 behoudt zijn signed XYZ-adressen en grenzen. De converter schrijft naast het doel, flusht naar schijf, leest de tijdelijke v3 opnieuw en vergelijkt werelddefinitie, woordenlijst en iedere edit op adres en sleutel. Pas daarna krijgt de kopie haar uiteindelijke naam. Een bestaande of tijdens het schrijven nieuw verschenen bestemming wordt geweigerd. Een normale fout ruimt het eigen tijdelijke bestand op. Een abrupte processtop kan een tijdelijk bestand achterlaten. Een nieuwe poging gebruikt een eigen tijdelijke naam. De bron blijft beschikbaar voor de oude engine. [Conversie](../World/WorldSaveMigration.cs) · [Writer en validatie](../World/WorldSaveStore.cs)

Een nieuwe interactieve wereld start voorlopig met het bestaande generatorschema. Autosave behoudt het geopende schema, ook bij `--volume-lod6`. Een onondersteunde handle wordt vóór voxelmutatie, revisieverhoging en remeshing geweigerd. Ook de legacywriter controleert alle opgeslagen materialen vóór het maken van een tijdelijk bestand. Voor een v3-autosave neemt de eigenaarthread een editsnapshot. De saveworker maakt de woordenlijst en schrijft de gegevens.

## Verificatie

- Release en QualityPilot bouwden zonder waarschuwingen. `--material-save-smoke` controleerde onder meer de rangorde van 400, 4.096 en 70.000 aanvullende definities in beide registratievolgordes. De schijftest herstelde woordenlijstindex 69.999 en sessiehandle 70.008. Twee ontbrekende mods bleven apart herkenbaar na herschrijven en herinstallatie. Herschikken van een geldige invoer gaf na canoniek herschrijven weer dezelfde bytes.
- V1 en v2 zijn via de converter én de publieke commandoregel gecontroleerd, met onder meer negatieve adressen, expliciete lucht, een mapping voor ID 241, bezette doelnaam en bronvergelijking op bytes. `--material-save-smoke` injecteert ook een gewijzigde edit in de geflushte kopie en simuleert een concurrerende doelcreatie. De eerder ontstane bestemming bleef intact.
- `--save-smoke` beëindigde een apart conversieproces tussen flush en publiceren, controleerde de bron en herhaalde daarna de conversie. De sectie-, Vertical-, Alpine-, volume- en incrementele plannertests slaagden, inclusief de bestaande v2-hersteltest en de vergelijking van 216 planningssnapshots.
- De bestaande Vulkan-smoketest en de LOD 6-diepteproef draaiden op de RTX 2070 SUPER met de lokale Khronos-laag en synchronisatievalidatie. Er verschenen geen validatiefouten of -waarschuwingen. Op 2.056–2.096 horizontale voxels reproduceerde de proef 58 axiale en 178 diagonale treffers. Deze run betreft de huidige renderer met de historische materialen. Paletresidentie en GPU-kosten met veel zichtbare materialen horen bij M2 en M3.
