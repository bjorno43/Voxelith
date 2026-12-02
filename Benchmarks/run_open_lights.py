"""Run from the repo root after a Release build. Timings and offline probes use separate processes."""
import argparse
import csv
import json
import os
from pathlib import Path
import subprocess


def run(root, name, world, size, count, budget, mode, ao=False):
    target = root / name
    target.mkdir(parents=True, exist_ok=True)
    command = ["dotnet", "exec", "bin/Release/net10.0/Voxelith.dll", "--open-light-route",
               world, size, str(count), str(budget), mode, str(target), "--textures", "on"]
    if ao:
        command.extend(["--ao", "on", "--ao-radius", "48"])
    with (target / "run.log").open("wb") as stream:
        subprocess.run(command, stdout=stream, stderr=subprocess.STDOUT, check=True)
    log = (target / "run.log").read_text(encoding="utf-8", errors="replace")
    if os.environ.get("VOXELITH_VULKAN_VALIDATION") == "1":
        if any(s in log for s in ("Validation Error", "Validation Warning", "VUID-", "SYNC-HAZARD")):
            raise RuntimeError(f"Vulkan validation findings in {target}")
        if "layer" in os.environ.get("VK_LOADER_DEBUG", ""):
            for marker in ('Insert instance layer', 'Inserted device layer'):
                assert f'{marker} "VK_LAYER_KHRONOS_validation"' in log
    d = json.loads((target / "result.json").read_bytes())
    assert d["TextureMetrics"]["Enabled"] and d["IsolatedMeshJobs"] == d["IsolatedMeshUploads"] == d["EditRevisionDelta"] == 0
    assert d["OccupancyRevisionDelta"] == 0 and d["StationaryMutations"] == 48
    print(name, flush=True)
    return d


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("output", type=Path)
    parser.add_argument("--checks", action="store_true")
    parser.add_argument("--repeats", type=int, default=2)
    args = parser.parse_args()
    root = args.output
    if args.checks:
        for world, size in (("alpine", "1080"), ("vertical", "1420")):
            d = run(root, world, world, size, 512, 32, "verify", True)
            assert d["VerifiedCandidates"] > 0
        return
    for n in (128, 512):
        run(root, f"quality-{n}", "settlement", "probe", n, 32, "quality")
    cases = [("settlement", "1080", n, k, mode, False) for n in (128, 512)
             for k in (8, 32, 64) for mode in ("raw", "stable")]
    cases += [(world, size, 512, 32, mode, ao) for world in ("alpine", "vertical")
              for size in ("1080", "1420") for ao in (False, True) for mode in ("reference", "stable")]
    meshes = {}
    rows = []
    for repeat in range(args.repeats):
        for world, size, n, k, mode, ao in (reversed(cases) if repeat % 2 else cases):
            name = f"{world}-{size}-{n}-{k}-{mode}-ao{int(ao)}-r{repeat+1}"
            d = run(root, name, world, size, n, k, mode, ao)
            key = world, size, ao
            # An AO brick can retain its mask one section further after an intervening async commit.
            # Identical camera stops require identical draw keys; splitting quads for retained AO can change bytes.
            geometry = (d["InitialMeshBytes"], d["FinalDrawKeys"], None if ao else d["FinalMeshBytes"])
            assert geometry == meshes.setdefault(key, geometry), name
            keys = ("world", "width", "height", "count", "budget", "mode", "Ao", "Selected", "Candidates",
                    "StationaryGpuMs", "InitialMeshBytes", "FlightUploads", "RouteMeshJobs", "IsolatedMeshUploads", "IsolatedMeshJobs", "FinalMeshBytes", "peakArena")
            rows.append(dict(run=name, **{k: d[k] for k in keys}, **d["timings"]))
            with (root / "matrix.csv").open("w", newline="", encoding="utf-8") as file:
                writer = csv.DictWriter(file, rows[0])
                writer.writeheader()
                writer.writerows(rows)


if __name__ == "__main__":
    main()
