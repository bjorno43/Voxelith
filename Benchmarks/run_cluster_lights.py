"""Run from the repo root after a Release build. The offline sweep precedes native profile selection."""
import argparse
import csv
import hashlib
import json
import os
from pathlib import Path
import subprocess

DLL = "bin/Release/net10.0/Voxelith.dll"
CASES = [("settlement", 512, "mixed"), ("settlement", 128, "mixed"), ("settlement", 512, "sparse"),
         ("settlement", 512, "overlap"), ("alpine", 512, "mixed"), ("vertical", 512, "mixed")]


def invoke(folder, logname, args):
    folder.mkdir(parents=True, exist_ok=True)
    file = folder / (logname + ".log")
    with file.open("wb") as stream:
        subprocess.run(["dotnet", "exec", DLL, *map(str, args)], check=True, stdout=stream, stderr=subprocess.STDOUT)
    if os.environ.get("VOXELITH_VULKAN_VALIDATION") == "1":
        log = file.read_text(encoding="utf-8", errors="replace")
        assert not any(m in log for m in ("VUID-", "SYNC-HAZARD", "Validation Error", "Validation Warning")), folder
        if os.environ.get("VK_LOADER_DEBUG") == "layer":
            for marker in ("Insert instance layer", "Inserted device layer"):
                assert f'{marker} "VK_LAYER_KHRONOS_validation"' in log, folder


def run(root, world, res, count, fixture, profile, cap, mode="timing", ao=False):
    folder = root / f"{world}-{res}-{count}-{fixture}-{profile}-{cap}-{mode}"
    if profile in ("global", "tile32"):
        args = ["--tile-light-route", world, res, count, profile, cap, mode, folder]
        if fixture != "mixed":
            args.append(fixture)
    else:
        slices, rank, encoding = profile.split("-")
        args = ["--cluster-route", world, res, count, fixture, folder, slices, "log", rank, encoding, cap, mode]
    invoke(folder, "run", [*args, "--textures", "on", *(["--ao", "on"] if ao else [])])
    if mode == "fragment":
        print(folder.name, flush=True)
        return folder, json.loads((folder / "fragment.json").read_bytes())
    d = json.loads((folder / "result.json").read_bytes())
    assert d["IsolatedMeshJobs"] == d["IsolatedMeshUploads"] == d["EditRevisionDelta"] == d["OccupancyRevisionDelta"] == 0
    assert (d["HorizontalDistance"], d["VerticalDistance"]) == (2048, 512) and d["BudgetFallbacks"] == 0
    if profile not in ("global", "tile32"):
        assert d["TileExperiment"]["poolDrops"] == 0, "Chosen native profile exhausted its list buffer"
    if mode == "verify":
        assert d["VerifiedCandidates"] > 0
    print(folder.name, flush=True)
    return folder, d


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("root", type=Path)
    parser.add_argument("phase", choices=("offline", "native", "verify", "fragments"))
    opt = parser.parse_args()
    root = opt.root
    if opt.phase == "offline":
        for world, count, fixture in CASES:
            folder = root / f"{world}-1080-{count}-{fixture}"
            params = [world, 1080, count, fixture, folder]
            invoke(folder, "capture", ["--cluster-capture", *params, "--textures", "on"])
            invoke(folder, "replay", ["--cluster-replay", *params, "sweep"])
        return
    if opt.phase == "fragments":
        for fixture in ("mixed", "sparse"):
            for res in (1080, 1420):
                for cap in ((32, 64) if fixture == "mixed" else (32,)):
                    for profile in ("global", "tile32", "4-local-packed", "4-local-bits", "16-camera-packed"):
                        run(root, "settlement", res, 512, fixture, profile, cap, "fragment")
        return
    if opt.phase == "verify":
        for world, res, profile in (("alpine", 1080, "4-local-packed"), ("vertical", 1420, "16-camera-bits")):
            run(root, world, res, 512, "mixed", profile, 64, "verify", True)
        hashes = []
        traces = []
        for profile, mode in (("4-local-packed", "quality"), ("4-local-bits", "quality"), ("4-local-packed", "quality-cpu")):
            folder, d = run(root, "settlement", 1080, 512, "mixed", profile, 32, mode)
            traces.append(d["TileExperiment"]["Quality"])
            hashes.append([hashlib.sha256((folder / (s + ".ppm")).read_bytes()).digest() for s in ("tiled", "all")])
            assert max(p["GpuP95"] for p in d["TileExperiment"]["Quality"]) <= 3
        assert hashes[0] == hashes[1] == hashes[2] and traces[0] == traces[1] == traces[2]
        for profile, cap in (("4-local-packed", 32), ("16-camera-packed", 64)):
            _, d = run(root, "settlement", 1420, 512, "mixed", profile, cap, "quality")
            assert max(p["GpuP95"] for p in d["TileExperiment"]["Quality"]) <= 3
        return

    rows = []
    geometry = {}
    for world, count, fixture in CASES:
        for res in (1080, 1420):
            profiles = ["global", "tile32", "4-local-packed"]
            if world == "settlement" and count == 512 and fixture == "mixed":
                profiles += ["16-camera-packed", "4-local-bits"]
            elif fixture == "sparse":
                profiles += ["4-local-bits"]
            for cap in (32, 64):
                for profile in profiles:
                    _, d = run(root, world, res, count, fixture, profile, cap)
                    key = (world, res)
                    shape = (d["InitialMeshBytes"], d["FinalMeshBytes"], d["FinalDrawKeys"])
                    assert shape == geometry.setdefault(key, shape)
                    t = d["TileExperiment"]
                    rows.append(dict(world=world, res=res, sources=count, fixture=fixture, profile=profile, cap=cap,
                                     **d["timings"], buildMs=t["MeanBuildMs"], uploadMs=t["MeanUploadMs"],
                                     uploadBytes=t["MeanUploadBytes"], peakUpload=t["maxUpload"],
                                     gpuBytes=d["LightBufferBytes"]+d["EmissionBytes"]+t["TileGpuBytes"],
                                     cpuArrays=t["CpuArrayBytes"] or 0, overflow=t["overflow"], drops=t["drops"],
                                     poolDrops=t["poolDrops"], flightUploads=d["FlightUploads"]))
                    with (root / "matrix.csv").open("w", newline="", encoding="utf-8") as file:
                        writer = csv.DictWriter(file, rows[0])
                        writer.writeheader()
                        writer.writerows(rows)


if __name__ == "__main__":
    main()
