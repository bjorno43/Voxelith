"""Run the tiled light pilot from the repository root after a Release build."""
import argparse
import csv
import hashlib
import json
import os
from pathlib import Path
import subprocess


def run(root, world, res, count, profile, cap, mode, fixture="mixed", repeat=1, ao=False):
    name = f"{world}-{res}-{count}-{profile}-{cap}-{mode}-{fixture}-{repeat}"
    folder = root / name
    folder.mkdir(parents=True, exist_ok=True)
    cmd = ["dotnet", "exec", "bin/Release/net10.0/Voxelith.dll", "--tile-light-route", world, res,
           str(count), profile, str(cap), mode, str(folder), *([] if fixture == "mixed" else [fixture]), "--textures", "on"]
    if ao:
        cmd.extend(["--ao", "on"])
    with (folder / "run.log").open("wb") as file:
        subprocess.run(cmd, check=True, stdout=file, stderr=subprocess.STDOUT)
    log = (folder / "run.log").read_text(encoding="utf-8", errors="replace")
    if os.environ.get("VOXELITH_VULKAN_VALIDATION") == "1":
        assert not any(m in log for m in ("VUID-", "SYNC-HAZARD", "Validation Error", "Validation Warning")), name
        if "layer" in os.environ.get("VK_LOADER_DEBUG", ""):
            for marker in ('Insert instance layer', 'Inserted device layer'):
                assert f'{marker} "VK_LAYER_KHRONOS_validation"' in log
    d = json.loads((folder / "result.json").read_bytes())
    assert d["IsolatedMeshJobs"] == d["IsolatedMeshUploads"] == d["EditRevisionDelta"] == d["OccupancyRevisionDelta"] == 0
    assert (d["HorizontalDistance"], d["VerticalDistance"]) == (2048, 512) and d["BudgetFallbacks"] == 0
    print(name, flush=True)
    return name, d


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("output", type=Path)
    parser.add_argument("part", choices=("timing", "matrix", "quality", "checks"))
    opt = parser.parse_args()
    root = opt.output
    if opt.part == "checks":
        for world, res in (("alpine", "1080"), ("vertical", "1420")):
            _, d = run(root, world, res, 512, "tile16", 32, "verify", ao=True)
            assert d["VerifiedCandidates"] > 0
        captures = []
        for mode in ("quality", "quality-cpu"):
            name, _ = run(root, "settlement", "1080", 128, "tile32", 32, mode)
            captures.append([hashlib.sha256((root / name / (s + ".ppm")).read_bytes()).digest() for s in ("tiled", "all")])
        assert captures[0] == captures[1], "Different culling outputs"
        return
    if opt.part == "quality":
        for n in (128, 512):
            for res in ("1080", "1420"):
                for tile in ("tile16", "tile32"):
                    for cap in (32, 64):
                        run(root, "settlement", res, n, tile, cap, "quality")
        for fixture, n in (("large", 1), ("overlap", 512), ("sparse", 512)):
            run(root, "settlement", "1080", n, "tile32", 32, "quality", fixture)
        return
    profiles = [("global", k) for k in (8, 32, 64)] + [(s, k) for s in ("tile16", "tile32") for k in (32, 64)]
    cases = [(w, res, n, s, k, "mixed", 1) for w, n in (("settlement", 128), ("settlement", 512),
             ("alpine", 512), ("vertical", 512)) for res in ("1080", "1420") for s, k in profiles]
    cases += [("settlement", "1420", 512, s, k, "mixed", 2) for s, k in reversed(profiles)]
    cases += [("settlement", "1080", n, s, 32, f, 1) for n, f in ((1, "large"), (512, "overlap"), (512, "sparse"))
              for s in ("global", "tile32")]
    rows = []
    geometry = {}
    for w, res, n, s, k, f, repeat in cases:
        if opt.part == "matrix":
            name = f"{w}-{res}-{n}-{s}-{k}-timing-{f}-{repeat}"
            d = json.loads((root / name / "result.json").read_bytes())
        else:
            name, d = run(root, w, res, n, s, k, "timing", f, repeat)
        shape = (d["InitialMeshBytes"], d["FinalMeshBytes"], d["FinalDrawKeys"])
        assert shape == geometry.setdefault((w, res), shape), name
        t = d["TileExperiment"]
        hist = t["Histogram"]
        total = sum(hist)
        def percentile(q):
            ntiles = 0
            for i, count in enumerate(hist):
                ntiles += count
                if ntiles >= total * q:
                    return i
            return 0
        rows.append(dict(run=name, world=w, res=res, registered=n, profile=s, cap=k, fixture=f, repeat=repeat,
                         **d["timings"], build=t["MeanBuildMs"], upload=t["MeanUploadMs"], bytes=t["MeanUploadBytes"],
                         peakUpload=t["maxUpload"], gpuBuffers=d["LightBufferBytes"]+d["EmissionBytes"]+t["TileGpuBytes"],
                         cpuArrays=t["CpuArrayBytes"] or 0, drops=t["drops"], overflow=t["overflow"], overflowFrames=t["overflowFrames"],
                         meanCandidates=sum(i*c for i,c in enumerate(hist))/total if total else d["Candidates"],
                         p95Candidates=percentile(.95) if total else None, maxCandidates=percentile(1) if total else None,
                         meanList=sum(min(i,k)*c for i,c in enumerate(hist))/total if total else d["Selected"],
                         p95List=min(percentile(.95),k) if total else None,
                         maxList=min(percentile(1),k) if total else None))
        with (root / "matrix.csv").open("w", newline="", encoding="utf-8") as file:
            writer = csv.DictWriter(file, rows[0])
            writer.writeheader()
            writer.writerows(rows)


if __name__ == "__main__":
    main()
