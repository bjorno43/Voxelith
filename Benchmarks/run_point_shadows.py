"""Run from the repository root with a Release build. One Vulkan process at a time."""
import argparse
import csv
import hashlib
import json
import os
from pathlib import Path
import statistics

from run_cluster_lights import invoke


def run(root, scene, viewport, casters, size, mode, ao=False):
    folder = root / f"{scene}-{viewport}-{casters}-{size}-{mode}{'-ao' if ao else ''}"
    invoke(folder, "run", ["--point-shadow-study", scene, viewport, casters, size, mode, folder,
                          "--textures", "on", *(["--ao", "on"] if ao else [])])
    print(folder.name, flush=True)
    return folder, json.loads((folder / "result.json").read_bytes())


def save(path, rows):
    with path.open("w", newline="", encoding="utf-8") as f:
        writer = csv.DictWriter(f, fieldnames=rows[0])
        writer.writeheader()
        writer.writerows(rows)


def timing(root):
    rows = []
    geometry = {}
    for scene in ("room", "alpine"):
        for viewport in ("1080", "1420"):
            for n, size in [(0, 256), *((n, s) for s in (128, 256) for n in (1, 2, 4, 8)), (1, 512)]:
                _, d = run(root, scene, viewport, n, size, "timing")
                mesh = (d["ActiveMeshBytes"], d["levels"])
                assert geometry.setdefault((scene, viewport), mesh) == mesh
                for motion in (0, 1, 8):
                    samples = [v for v in d["samples"] if v["cpu"]["motion"] == motion]
                    assert len(samples) == 128
                    cpu = [v["cpu"] for v in samples]
                    assert all(v["Updates"] == min(motion, n, 2) and v["Missing"] == 0 for v in cpu)
                    assert all(v["Pending"] == max(min(motion, n) - 2, 0) for v in cpu)
                    intervals = sorted(v["intervalMs"] for v in samples)
                    def mean(items):
                        return round(statistics.mean(items), 5)
                    rows.append(dict(scene=scene, viewport=viewport, casters=n, side=size, moving=motion,
                        gpuMs=mean(v["gpuMs"] for v in samples), depthGpuMs=mean(v["shadowGpuMs"] for v in samples),
                        cpuMs=mean(v["cpuMs"] for v in cpu), selectMs=mean(v["selectMs"] for v in cpu),
                        depthRecordMs=mean(v["ShadowRecordMs"] for v in cpu), draws=mean(v["ShadowDrawCalls"] for v in cpu),
                        vertices=mean(v["ShadowVertices"] for v in cpu), pending=mean(v["Pending"] for v in cpu),
                        atlasBytes=d["ShadowBytes"], meshBytes=d["ActiveMeshBytes"], recoveryFrames=d["recoveryFrames"],
                        p50=intervals[63], p95=intervals[121], p99=intervals[126], maximum=intervals[-1],
                        editMs=mean(v["ms"] for v in d["edits"]), editRows=mean(v["editUpdates"] for v in d["edits"]),
                        editDraws=mean(v["editDraws"] for v in d["edits"]), editDepthGpuMs=mean(v["editBuild"] for v in d["edits"])))
    save(root / "timing.csv", rows)


def quality(root, verify):
    rows, dda = [], []
    if verify:
        if os.environ.get("VOXELITH_VULKAN_VALIDATION") != "1" or os.environ.get("VK_LOADER_DEBUG") != "layer":
            raise ValueError("Verification needs Khronos validation and VK_LOADER_DEBUG=layer")
        cases = [(w, 256, m, True) for w in ("room", "alpine") for m in ("verify", "quality-cpu")]
    else:
        cases = [(w, s, m, False) for w in ("room", "alpine") for s in (128, 256, 512) for m in ("quality", "mixed")]
    hashes = {}
    for world, side, mode, ao in cases:
        folder, d = run(root, world, "probe", 1, side, mode, ao)
        if verify:
            images = [hashlib.sha256((folder / (name + ".ppm")).read_bytes()).digest() for name in ("open", "closed", "reference")]
            assert hashes.setdefault(world, images) == images
        for c in d["checks"]:
            key = dict(scene=world, side=side, mode=mode, ao=ao)
            rows.append({**key, **{k: v for k, v in c.items() if k != "traversal"}})
            for traversal in c["traversal"]:
                dda.append({**key, "label": c["label"], **traversal})
    if verify:
        for world in ("room", "alpine"):
            run(root, world, "probe", 2, 256, "verify", True)
        run(root, "alpine", "1080", 8, 256, "timing", True)
    save(root / "quality.csv", rows)
    save(root / "dda.csv", dda)


if __name__ == "__main__":
    args = argparse.ArgumentParser()
    args.add_argument("root", type=Path)
    args.add_argument("phase", choices=("timing", "quality", "verify"))
    opt = args.parse_args()
    if opt.phase == "timing":
        timing(opt.root)
    else:
        quality(opt.root, opt.phase == "verify")
