# Tweede kwaliteitsproef voor volumetrische LOD

**Besluit.** Behoud de afstandsgestuurde LOD in de demo. De gemeten foutreductie per extra driehoek geeft op Flat een betere verdeling van het budget. Op Hills, Alpine en Vertical evenaart of overtreft de eenvoudige celgrootteprioriteit gemiddeld de nieuwe methode. Dit geldt zelfs als de nieuwe methode vooraf de exacte meshkosten van alle toegestane combinaties krijgt.

## Resultaat op de apart gehouden tegels

De tabel toont de gemiddelde foutscore op onafhankelijke X-, Y- en Z-probes in de vijf kandidaatgebieden. Lager is beter. De vier productiewerelden gebruiken twee nieuwe seeds, twee aparte tegels per seed en drie geometriebudgetten. Dat levert twaalf gepaarde uitkomsten per wereld op. De eerste kolom gebruikt het gewone afstandsvenster met radius 2 als nulmeting. De volgende vier kolommen besteden een vergelijkbare hoeveelheid **extra** geometrie.

| Wereld | Afstand, nulmeting | Dichtstbij eerst | Celgrootte | Eerdere foutmaat | Verwachte winst/kosten | Winst/gelijk/verlies tegenover celgrootte |
|---|---:|---:|---:|---:|---:|---:|
| Flat | 0,8333 | 0,5987 | 0,5138 | 0,5012 | **0,4236** | 6 / 4 / 2 |
| Hills | 4,5886 | 3,4575 | 3,2216 | 3,2010 | 3,2819 | 1 / 6 / 5 |
| Alpine | 9,1983 | 6,4794 | 5,8652 | 5,8960 | 5,8948 | 3 / 5 / 4 |
| Vertical | 3,2638 | 1,5595 | 1,6260 | 1,6273 | 1,6273 | 2 / 6 / 4 |

Over de 48 paren won de nieuwe methode twaalf keer, eindigden 21 paren gelijk en won celgrootte vijftien keer. De budgetten zijn herhaalde observaties van dezelfde scènes. Deze aantallen beschrijven het experiment en zijn geen 48 onafhankelijke statistische trekkingen. De mediaan van het absolute relatieve verschil in werkelijk ingezette extra driehoeken tussen beide methoden was 0,23%, met een maximum van 4,60%. Meshbytes vertonen exact hetzelfde relatieve verschil.

| Wereld | Gemiddelde extra driehoeken celgrootte / winst | Gemiddelde totale driehoeken celgrootte / winst | Gemiddelde totale mesh MiB celgrootte / winst |
|---|---:|---:|---:|
| Flat | 325 / 324 | 1.105 / 1.104 | 0,05 / 0,05 |
| Hills | 19.550 / 19.525 | 60.956 / 60.930 | 2,79 / 2,79 |
| Alpine | 51.203 / 50.681 | 161.496 / 160.974 | 7,39 / 7,37 |
| Vertical | 36.092 / 35.630 | 220.178 / 219.715 | 10,08 / 10,06 |

### Vergelijking met de productieplanner

Naast de nulmeting is dezelfde D2-afstandssolver daadwerkelijk op XZ-radius 3 en 4 gedraaid met dezelfde camera en Y-radius 2. In 31 van de 32 gevallen kon de proef binnen 95–100% van de gemeten extra meshkosten een alternatief samenstellen. Voor Vertical, seed 9014, tegel (2, −3), radius 4 waren de extra 92.642 driehoeken buiten die band voor de beschikbare combinaties. Die productiecut staat afzonderlijk in de gegevens.

De grotere afstandsvensters besteden een deel van hun budget rond de camera. Op de vijf kandidaatgebieden zijn de gemiddelde scores van het grotere afstandsvenster en de nieuwe methode respectievelijk 0,833 / 0,406 op Flat, 3,788 / 2,903 op Hills, 7,305 / 4,843 op Alpine en 2,350 / 1,073 op Vertical, uitsluitend over de gematchte gevallen. Op twee vaste controlegebieden dichter bij de camera haalde het grotere afstandsvenster in elk geval een score van nul. De nieuwe methode had daar gemiddeld nog 0,164, 0,904, 1,313 en 0,176 fout. Deze toets maakt zichtbaar waar elke methode haar geometrie uitgeeft. De vijf kandidaatgebieden alleen zouden een te gunstig beeld van het alternatief geven.

## Meting per splitsing

- De vier historische scènes gebruiken seed 1337 op tegel (−1, 0). De zestien beoordelingsscènes kruisen seeds 2027 en 9014 met tegels (2, −3) en (−4, 1). Camerapositie, vijf doelcoördinaten, projectiegewichten en probes liggen vast in de benchmark. De doelcoördinaten op Vertical dekken onder meer beide grotniveaus, de richel en de platformhoogte.
- Elke kandidaat is een werkelijk blad uit de afstandscut. De drie opties zijn de ouder behouden, alle geldige kinderen, of alle geldige kleinkinderen. Ouder en beide alternatieven worden op **dezelfde bronlijnen** gemeten. In deze beperkte zoekruimte zijn er 3⁵ = 243 combinaties per scène. Afzonderlijke kleinkinderen selecteren is geen onderdeel van de proef.
- Elke combinatie krijgt de bestaande 2:1-balancering en greedy grensmesher. De kosten komen uit de vertexaantallen van de volledige selectie, inclusief gewijzigde buurmeshes, lege meshes en world-boundary-banden. Een driehoek bestaat hier uit drie vertices van 16 bytes. De benchmark bewaart per brick en geordende buurconfiguratie het gemeten aantal en controleert de deltarekening steekproefsgewijs tegen een volledige hertelling. Bij de 48 geselecteerde winstvarianten kwamen er door balans 24–364 bladeren bij boven de expliciet aangevraagde selectie. Buiten de vijf kandidaatgebieden veranderde de mesh met +138 tot +43.160 driehoeken door balans en grensvlakken.
- De drie budgetten zijn het 25e, 50e en 75e percentiel van de positieve extra meshkosten binnen een scène. Een keuze moet 95–100% van het betreffende **extra** budget gebruiken. Per band bleven 5–16 verschillende combinaties over, mediaan 8. Alle methoden krijgen dezelfde mogelijkheden. Dichtstbij, celgrootte en de eerste foutmaat geven lexicografisch voorrang aan de hoogst gerangschikte splits. De laatste twee gebruiken dezelfde geprojecteerde celzijde en dezelfde verticale p90-residufunctie als de eerste proef. Het geometriebudget vervangt hier de eerdere pixel- en splitlimiet.
- De nieuwe methode maximaliseert de som van de geschatte dalingen van ouder naar gekozen diepte, gewogen met het kwadraat van brickzijde gedeeld door camera-afstand, per werkelijk extra driehoek. De afstand is gemeten tot de begrensde AABB met één celzijde als ondergrens. Dit is een benadering van beeldoppervlak. Werkelijke occlusie is alleen in de aanvullende beeldprobes bemonsterd. Een balanssplit kan ook de kwaliteit van een buur veranderen. De evaluatie leest de daadwerkelijk gebalanceerde cut.

Bij 12 van de 80 apart beoordeelde ouderbricks hielp een eerste splitsing hooguit 1%, terwijl twee splitsingen minstens 10% hielpen op de onafhankelijke probes. Alle twaalf lagen op Flat. Voor seed 2027 op tegel (−4, 1), LOD 3-brick (X=−30, Y=0, Z=12), bleef de gemeten fout na één split 0,667 en werd na twee splits nul. De volledige mesh ging van 744 naar 784 en 908 driehoeken. Daarvan lagen respectievelijk 28 en 104 extra driehoeken buiten de kandidaatgebieden. Over de zestien scènes was de mediane Spearman-rangcorrelatie 0,939 tussen geschatte en gemeten verbetering per driehoek voor de afzonderlijke één- en tweestapsopties met positieve kosten. Beide rangordes delen dezelfde gemeten kosten en hetzelfde projectiegewicht. Voor de uiteindelijke keuze zijn vooral de kleine verschillen tussen combinaties binnen één kostenband van belang.

## Oppervlakken, materiaal en zeldzame vormen

Per as gebruikt de samenvatting 6 × 6 gestratificeerde lijnen door iedere brick. De onafhankelijke evaluatie gebruikt 12 × 12 lijnen per as. De twee dwarse coördinaten zijn even bij het schatten en oneven bij het beoordelen. Langs de lijn wordt iedere originele voxel bezocht. Een binnengrens van het meetgebied creëert geen kunstmatig afsluitvlak. Waar de bronwereld werkelijk eindigt telt het buitenvlak mee. De scorer vergelijkt blootgestelde materiaal-ID's van het juiste positieve of negatieve vlak.

Een geordende één-op-één-koppeling vergelijkt alleen vlakken met dezelfde normaalrichting. Een ongekoppeld vlak kost acht eenheden in de vergelijking. Gekoppelde vlakken leveren hun absolute afstand in voxels. Een verschillend materiaal kost daarnaast twee eenheden. De rapportage bewaart ontbrekende en extra vlakken, afstandsom, aantal echte koppelingen en materiaalverschillen afzonderlijk per as. De evaluatiescore is de onbegrensde som van die drie bijdragen per lijn, gemiddeld over de vijf gebieden met de vaste projectiegewichten. Dezelfde voorkeuren gelden bij het schatten en beoordelen. De aparte materiaal-, structuur- en silhouettoetsen laten zien wat een gemiddelde score kan verbergen.

Bij de schatting wordt lijnverlies op 48 begrensd. De basis is het gemiddelde. De variant met extra gewicht voor zeldzame fouten telt 20% van het gemiddelde van de tweede tot en met vijfde slechtste lijn erbij. Eén uitschieter kan zo maximaal 48/108 aan het gewone gemiddelde bijdragen en krijgt op zichzelf geen staartbonus. `gain-no-tail` gebruikt uitsluitend het begrensde gemiddelde.

| Onafhankelijke telling over de drie budgetten | Celgrootte | Winst/kosten | Winst/kosten zonder staartbonus |
|---|---:|---:|---:|
| Vertical platformdoorsneden behouden, van 18 | **16** | 10 | 3 |
| Vertical ondergrondse holtedoorsneden behouden, van 528 | 338 | **367** | 338 |
| Alpine rotsricheldoorsneden behouden, van 399 | **292** | 286 | 290 |
| Hills verkeerd bovenmateriaal, 8.640 gekoppelde bovenoppervlakken | **441** | 499 | 487 |

Een behouden doorsnede vereist twee opeenvolgende grensvlakken in de juiste richting, elk binnen vier voxels van de originele positie. Vertical-platforms gebruiken de bronhoogtes 313–333, holtes zijn begrensde luchtreeksen onder Y=0. De Alpine-test telt verhoogde steen-/leistenen reeksen met een onderkant op Y=35–43. Dit is een operationele benadering van de rotsrichel. Dezelfde doorsnede wordt bij elk budget opnieuw beoordeeld. Het kleine aantal platformwaarnemingen beperkt de generaliseerbaarheid.

De drie assen geven aanvullende informatie. Op Vertical veranderden de ontbrekende vlakken bij celgrootte → winst/kosten van 669 → 559 op X, 441 → 407 op Y en 513 → 582 op Z. Extra vlakken waren respectievelijk 65 → 72, 54 → 44 en 116 → 109. De gemiddelde positieafwijking op alle werkelijk gekoppelde vlakken ging van 1,743 naar 1,734 voxels en het aantal afwijkende materialen van 544 naar 604. De staartbonus hielp de grotten. De eenvoudige controle behield de meeste platformdoorsneden.

Op seed 2027, tegel (2, −3), zijn ook twee schuine perspectiefaanzichten per geselecteerd meetgebied 2 en 4 beoordeeld op 320 × 180 stralen. De DDA vergelijkt de afgeknipte brick met dezelfde originele voxels. Over de drie budgetten daalde het aantal afwijkende maskpixels op Flat van 1.848 naar 924. Op Hills steeg het van 1.711 naar 1.790 en op Alpine van 2.897 naar 3.105. Op Vertical gaven beide methoden 2.970. Dit zijn vormmetingen van de bemonsterde gebieden. De proef doet geen uitspraak over volledige interactieve frames of GPU-tijden.

## Haalbaarheid en edits

Medianen per wereld over vier beoordelingsscènes, op de bestaande Release-host. De bouwtijd omvat lokaal genereren van de benodigde grids, bronprobes en matching voor vijf ouders. De eerdere foutmaat krijgt een eigen lege gridcache. De generator en JIT kunnen al warm zijn. De exacte geometriekosten van 243 combinaties dienen als offline referentie. De bijbehorende allocaties zijn cumulatieve managed toewijzingen op één thread.

| Wereld | Nieuwe samenvatting ms / MiB gealloceerd | Eerdere foutmaat ms / MiB | Exacte kostenbank s / MiB gealloceerd |
|---|---:|---:|---:|
| Flat | 62 / 9,23 | 36 / 4,50 | 0,55 / 143 |
| Hills | 103 / 9,24 | 66 / 4,50 | 0,86 / 170 |
| Alpine | 205 / 12,02 | 129 / 5,90 | 1,61 / 222 |
| Vertical | 169 / 24,33 | 89 / 10,60 | 2,42 / 576 |

Een behouden slot gebruikt 80 bytes voor key, lokale inhoudsgeneratie, geldigheid en zes scalars. De vijf slots gebruiken 400 bytes payload exclusief object-/arrayheaders. De blijvende samenvatting verwijst niet naar een grid of mesh. Vijf warme opvragingen samen kostten mediaan 0,083 µs in een herhaalde lus. De eenvoudige celgrootteprioriteit leest alleen key en camera.

De proefcache hoort bij één wereld, seed en generator-/aggregatieversie. Alle probes blijven binnen de ouder. Een edit verhoogt de lokale generatie van de overlappende samenvatting en laat de vier andere slots bruikbaar. De proef wijzigt een echte bronvoxel op een bemonsterde lijn, probeert een resultaat met de oude generatie te plaatsen, bouwt lokaal opnieuw en vergelijkt met een onafhankelijk nieuw opgebouwde samenvatting. Undo herhaalt dezelfde controle. In de zestien beoordelingsscènes waren er 32 lokale herberekeningen, 128 hergebruikte resultaten en 32 verworpen oude resultaten. In alle zestien veranderde de samenvatting bij de edit en keerde hij na undo terug op de oorspronkelijke waarde. De mediane lokale herberekening per wijziging lag per wereld op 4,72, 7,77, 17,24 en 43,16 ms. De proef voert de revisiecontrole serieel uit. Een productiecache zou deze jobs moeten begrenzen en het publiceren van een resultaat op de eigenaarthread serialiseren.

## Reproductie

De twintig scènes zijn opnieuw uitgevoerd. Keuzes, totale en individuele meshkosten, samenvattingen, drieassige kwaliteitsscores en perspectiefmasks kwamen exact overeen met het archief. De eerste Alpine-proef reproduceerde de bestaande resultaten na het hergebruiken van haar DDA. De Release-build, volumetrische geometrie-, incrementele en asynchrone publicatietests slaagden. De Vulkan-diepteproef met actieve Khronos-validatie gaf 58 axiale en 178 diagonale treffers op 2.056–2.096 voxels, zonder validatiewaarschuwing of -fout.

~~~powershell
dotnet build -c Release
$binary = 'bin/Release/net10.0/Voxelith.dll'
foreach ($worldId in 'flat','hills','alpine','vertical') {
    dotnet exec $binary --volume-gain-study $worldId
}
python Benchmarks/Read-VolumeGainStudy.py
~~~

De twintig JSON-bestanden komen onder `artifacts/benchmarks/volume-gain-study`. De Python-uitlezing gebruikt de standaardbibliotheek vanaf Python 3.10. Elke scène bewaart de referentie, de twee afzonderlijke splitsingskosten, de drie verlieswaarden per ouder, alle gekozen cuts, controles bij de camera, revisietest en metingen per gebied en as. Het CSV-bestand bevat één rij per budget en methode. Budget 0 is de oorspronkelijke afstandscut, −3 en −4 zijn de extra referentiebudgetten van de werkelijke afstandsvensters. [Ruwe scènes](scenes.zip) · [Gepaarde metingen](cases.csv) · [Eerste kwaliteitsproef](../2026-12-01-volume-quality-pilot/README.md)
