# Vulkan-afsluitdiagnostiek

Onderzoek naar de incidentele `0xC0000374` na de resize-smoketest. De dichte referentie is `602f887`, fase 2 is `623677d`. De testmachine gebruikt Windows, de RTX 2070 SUPER en .NET 10.

## Bevestigde use-after-free

De oude `window.Run()`-extensie voert aan het einde `view.Reset()` uit. Silk.NET GLFW vernietigt daarbij het native venster. Pas daarna bereikt Voxelith de `using`-cleanup van `TerrainDemo`. De inputcontext bewaart het oude GLFW-handle en verwijdert zijn callbacks met dat handle. De GLFW-setter leest en schrijft de callbackstructuur direct via die pointer. [Silk.NET-eventlus](https://raw.githubusercontent.com/dotnet/Silk.NET/v2.23.0/src/Windowing/Silk.NET.Windowing.Common/WindowExtensions.cs) · [Silk.NET GLFW-venster](https://raw.githubusercontent.com/dotnet/Silk.NET/v2.23.0/src/Windowing/Silk.NET.Windowing.Glfw/GlfwWindow.cs) · [Silk.NET-inputcleanup](https://raw.githubusercontent.com/dotnet/Silk.NET/v2.23.0/src/Input/Silk.NET.Input.Glfw/GlfwEvents.cs) · [GLFW-callbacksetter](https://raw.githubusercontent.com/glfw/glfw/3.4/src/input.c#L908)

ProcDump legde op de dichte referentie een afsluitcrash vast nadat alle render- en resizecontroles geslaagd waren. `dotnet-dump analyze` identificeerde een `OutOfMemoryException` in de volgende stack. De fout ontstond bij het omzetten van de door GLFW geretourneerde callbackpointer.

```text
Marshal.GetDelegateForFunctionPointerInternal
Glfw.SetMouseButtonCallback
GlfwEvents.Dispose
GlfwInputPlatform.UnregisterWindow
GlfwInputContext.CoreDispose
TerrainDemo.Dispose
```

Een afzonderlijke run van de dichte referentie onder Vulkan-validatie stopte op `0x80131506` met `The RW block to unmap was not found` vanuit `NativeApiContainer.Dispose()`. Voor die run is geen dump beschikbaar.

De reparatie gebruikt de callback-overload van Silk.NET voor de bestaande eventlus. De `using`-volgorde ruimt eerst `TerrainDemo` op, inclusief de inputcontext, workers, Vulkan-device en surface. Pas daarna vernietigt Silk.NET het venster. Een opgeslagen controlebuild met de oude eventlus faalt de regressieassertie dat het venster na de eventlus nog geïnitialiseerd is. Zie `isolated-before/lifecycle-control.log` in de map met ruwe logs.

## Oorspronkelijke Windows-exitcode

De latere ProcDump-reeks reproduceerde `0xC0000374` eenmaal in drie processen op fase 2, met impliciete lagen uit. In de dump staat `VulkanRenderer.Dispose()` bovenaan de beheerde stack van de afsluitthread bij detectie van de fout. De plaats en het moment van de oorspronkelijke geheugencorruptie zijn onbekend. De dichte referentie kreeg in twee van de drie processen een andere afsluitfout. Met de reparatie eindigden alle drie de processen met exitcode 0. De volledige reeks en het dumpverslag staan in `dump-repeats/runs.txt` en `dump-repeats/phase2-1-analysis.log`.

## Vulkan-validatie

De officiële Windows x64-nightly is lokaal uitgepakt in `obj/vulkan-validation`. De manifestversie is 1.4.369. De SHA-256 van het gedownloade zipbestand is `C77C809C0D39EC711AC95EE09E4B9C2A99571E72ABFF7E97918D9448A05CA9C7`. De loader meldde de invoeging van de validatie-DLL voor instance en device. Alle isolatiefilters zijn alleen via de testprocessen ingesteld. [Khronos Validation Layers](https://github.com/KhronosGroup/Vulkan-ValidationLayers/releases/tag/nightly)

Met de gebruikelijke impliciete lagen rapporteerden zowel de referentie als fase 2 `VUID-VkSwapchainCreateInfoKHR-imageFormat-01778` en `VUID-VkImageViewCreateInfo-usage-02275`. Voxelith vraagt alleen kleurattachment-usage aan. Met uitsluitend Khronos-validatie en `VK_LAYER_CHEATHAPPENSLAYER` kwamen de meldingen terug, inclusief de toegevoegde storage-usage op het sRGB-format. Door OBS en de op dit systeem door FPS Monitor geladen `VK_LAYER_RENDERDOC_Capture` elk apart toe te laten kwamen de meldingen niet terug. Dit is een afzonderlijk gevonden laaginteractie. De afsluitcrash in de dump trad op terwijl alle impliciete lagen uitgeschakeld waren.

## Opgeslagen testresultaten van de oorspronkelijke sessie

| Test | Dichte referentie | Fase 2 | Met reparatie |
| --- | --- | --- | --- |
| Gewone Vulkan-smoke in aparte processen | 6/6 | 6/6 | — |
| Vulkan-smoke met Khronos en synchronisatievalidatie, impliciete lagen uit | 3/4, eenmaal `0x80131506` | 4/4 | 3/3 |
| Herhaalde Vulkan-smoke onder ProcDump, impliciete lagen uit | 1/3 | 2/3 | 3/3 |
| Levensduurtest met de oude eventlus als controle | — | Assertie faalt | — |

De vijf opgeslagen lifetime-logs onder `final/` bevatten elk drie voltooide cycli zonder validatiefouten. De historische GPU-assisted run bevat drie voltooide cycli en zes meldingen van het type `WARNING-Setting-Limit-Adjusted` over aangepaste laag- en device-instellingen. Die meldingen horen bij de GPU-assisted configuratie. De oude lifetime-test vroeg een VSync-wissel aan terwijl de renderer op FIFO bleef.

Bij de broncontrole bleek dat de renderer vóór nieuwe writes of readback op het vorige framefence wacht. Een verhuisbron wordt pas na succesvolle queue-submit een uitgesteld vrij te geven buffer. Het volgende frame retireert die buffer na de fence. Resize en shutdown gebruiken `vkDeviceWaitIdle`. Buffers worden via hun eigen handle gedemapt, vernietigd en vrijgegeven. Workers leveren arrays op en publiceren uitsluitend tijdens de tick op de hoofdthread.

De tests geven geen aanwijzing voor een dubbele free of foutieve toegang in de geteste arenapaden. De precieze oorzaak van de oorspronkelijke Windows-exitcode blijft open. Windows Event Log leverde hiervoor geen overeenkomstig crashrecord op. Een driver- of WSI-probleem bij zeldzame resize- of presentinterleavings blijft mogelijk. WSI-shutdown gebruikt de bestaande `vkDeviceWaitIdle`-route en heeft geen expliciete presentatie-fence. De Khronos Guide beschrijft de grenzen daarvan. [Khronos Guide voor swapchainsemaphores](https://docs.vulkan.org/guide/latest/swapchain_semaphore_reuse.html#_vk_ext_swapchain_maintenance1_extension)

## Verificatie voor het Git-checkpoint op 30 november 2026

De Release-build slaagde met nul waarschuwingen en fouten. De volgende tests slaagden op de RTX 2070 SUPER met Khronos-validatie 1.4.369, `VK_LAYER_VALIDATE_SYNC=1` en de impliciete lagen uitgeschakeld. De loader bevestigde bij elke instance en elk device dat de Khronos-laag was geladen.

| Test | Resultaat | Vulkan-validatiemeldingen |
| --- | --- | --- |
| `--vulkan-lifetime-smoke` | Exitcode 0, drie cycli in één proces | 0 fouten, 0 waarschuwingen |
| `--smoke` | Exitcode 0, presentatie, grensedit en resize geslaagd | 0 fouten, 0 waarschuwingen |
| `--stream-smoke` | Exitcode 0, overlappende grensedits, unload en reload geslaagd | 0 fouten, 0 waarschuwingen |

`--section-smoke`, `--save-smoke`, `--planner-smoke` en `--alpine-smoke` slaagden ook. De grafische tests en logs staan onder `artifacts/benchmarks/vulkan-diagnostics/checkpoint-final-20261130T211948/`.

De aangescherpte lifetime-test activeert het interactieve presentatiepad en controleert FIFO met VSync aan. Met VSync uit verwacht hij de beschikbare ongecapte modus of FIFO als de surface alleen die optie biedt. Elke cyclus gebruikte op deze machine Immediate, FIFO en daarna opnieuw Immediate. Per cyclus waren er drie resizes, twee arenakopieën, groei van de kandidaat-, indirecte en overlaybuffers, en controle van eerder ingediende meshdata en indirecte commando’s. De test gebruikt een echte inputcontext en sluit af met uitstaande detail- en LOD-jobs. Eén cyclus stopt na het indienen van de tweede arenakopie, zonder een volgend renderframe.

## Reproduceren op Windows

Pak de officiële Windows x64-validatielaag uit naar `obj/vulkan-validation`, met het manifest en de DLL naast elkaar. Start daarna vanuit de projectmap.

```powershell
dotnet build -c Release
$env:VK_LAYER_PATH = (Resolve-Path obj/vulkan-validation).Path
$env:VOXELITH_VULKAN_VALIDATION = '1'
$env:VK_LOADER_DEBUG = 'layer'
$env:VK_LAYER_VALIDATE_SYNC = '1'
$env:VK_LOADER_LAYERS_DISABLE = '~implicit~'
dotnet exec bin/Release/net10.0/Voxelith.dll --smoke
dotnet exec bin/Release/net10.0/Voxelith.dll --stream-smoke
dotnet exec bin/Release/net10.0/Voxelith.dll --vulkan-lifetime-smoke
```

Zoek in de uitvoer naar `Insert instance layer "VK_LAYER_KHRONOS_validation"`, `Inserted device layer`, meldingen van het type `Validation Error:` of `Validation Warning:` en de proces-exitcode. Bouw de Git-referenties apart om dezelfde smoketest daarop te herhalen. Ruwe logs en dumps staan lokaal onder `artifacts/benchmarks/vulkan-diagnostics/`.
