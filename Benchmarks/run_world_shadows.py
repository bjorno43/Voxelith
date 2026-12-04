"""Run from the repository root with a Release build. Timings and validation use separate processes."""
import argparse
import csv
import json
import math
import os
from pathlib import Path
import statistics

from run_cluster_lights import invoke


def timing(root):
    cases = [(w, h, budget, size) for w in ("alpine", "vertical") for h in ("1080", "1420")
             for budget in (8, 32) for size in ("reference", "256")]
    rows = []
    geometry = {}
    for rep, order in enumerate((cases, reversed(cases)), start=1):
        for world, height, budget, size in order:
            folder = root / f"{rep}-{world}-{height}-{budget}-{size}"
            invoke(folder, "run", ["--world-shadow-route", world, height, budget, size, folder, "--textures", "on"])
            d = json.loads((folder / "result.json").read_bytes())
            assert d["isolatedUploads"] == d["isolatedJobs"] == 0
            assert geometry.setdefault(world, d["ActiveMeshBytes"]) == d["ActiveMeshBytes"]
            for phase in ("static", "lamp", "camera"):
                frames = [s for s in d["samples"] if s["frame"]["phase"] == phase]
                assert len(frames) == 144
                cpu = [s["frame"] for s in frames]
                intervals = sorted(s["interval"] for s in frames)
                def mean(items):
                    return round(statistics.mean(items), 5)
                def pct(q):
                    return intervals[math.ceil(q*len(intervals))-1]
                rows.append(dict(rep=rep, world=world, height=height, budget=budget, size=d["size"], phase=phase,
                    gpu=mean(s["gpu"] for s in frames), depthGpu=mean(s["depth"] for s in frames),
                    cpu=mean(s["cpu"] for s in cpu), depthCpu=mean(s["ShadowRecordMs"] for s in cpu),
                    selectCpu=mean(s["LightSelectionMs"] for s in cpu), updates=sum(s["Updates"] for s in cpu),
                    hits=sum(s["Hits"] for s in cpu), draws=mean(s["ShadowDrawCalls"] for s in cpu),
                    vertices=mean(s["ShadowVertices"] for s in cpu), atlas=d["ShadowBytes"], mesh=d["ActiveMeshBytes"],
                    arena=d["TerrainArenaBytes"], p50=pct(.5), p95=pct(.95), p99=pct(.99), maximum=intervals[-1],
                    editMs=mean(s["ms"] for s in d["edits"]), editUpdates=sum(s["updates"] for s in d["edits"]),
                    teleportMissing=sum(s["missing"] for s in d["transitions"]), teleportPartial=sum(s["partial"] for s in d["transitions"])))
            print(folder.name, flush=True)
    with (root / "timing.csv").open("w", newline="", encoding="utf-8") as f:
        writer = csv.DictWriter(f, fieldnames=rows[0])
        writer.writeheader()
        writer.writerows(rows)


def verify(root):
    if os.environ.get("VOXELITH_VULKAN_VALIDATION") != "1" or os.environ.get("VK_LOADER_DEBUG") != "layer":
        raise ValueError("Verification needs Khronos validation and VK_LOADER_DEBUG=layer.")
    for world, height, side in (("alpine", "1080", "128"), ("vertical", "1420", "512")):
        folder = root / (world + "-flight")
        invoke(folder, "run", ["--world-shadow-route", world, height, 32, side, folder, "verify", "--ao", "on"])
        d = json.loads((folder / "result.json").read_bytes())
        assert d["VerifiedArenaCopies"] > 0 and d["VerifiedCandidates"] > 0
    for scene in ("room", "alpine"):
        for mode in ("world-quality", "world-mixed"):
            folder = root / f"{scene}-{mode}"
            invoke(folder, "run", ["--point-shadow-study", scene, "probe", 1, 256, mode, folder, "--ao", "on"])
    for size in (128, 512):
        folder = root / f"boundary-{size}"
        invoke(folder, "run", ["--shadow-boundary", size, folder])
    folder = root / "construction"
    invoke(folder, "run", ["--shadow-build-smoke", folder, "--ao", "on"])


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("root", type=Path)
    parser.add_argument("phase", choices=("timing", "verify"))
    args = parser.parse_args()
    (timing if args.phase == "timing" else verify)(args.root)
