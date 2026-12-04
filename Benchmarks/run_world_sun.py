"""Run from the repository root. Separate timing and Khronos synchronization validation."""
import argparse
import csv
import json
import math
import os
import statistics
from pathlib import Path

from run_cluster_lights import invoke


def route(root, world, height, profile, mode="gpu", ao=True):
    folder = root / f"{world}-{height}-{profile}-{mode}-ao{int(ao)}"
    invoke(folder, "run", ["--world-sun-route", world, height, profile, mode, folder,
                          "--textures", "on", "--ao", "on" if ao else "off"])
    print(folder.name, flush=True)
    data = json.loads((folder / "result.json").read_bytes())
    sun = profile in ("sun", "combined")
    points = profile in ("points", "combined")
    assert data["SunAtlasBytes"] == (2 * 512**2 * 4 if sun else 0)
    assert data["ShadowBytes"] == (6 * 256**2 * 4 if points else 0)
    for name in ("static", "cycle", "noon", "flight"):
        frames = [s["frame"] for s in data["samples"] if s["frame"]["phase"] == name]
        assert len(frames) == 128
        if name == "static":
            assert sum(f["hits"] for f in frames) == (256 if sun else 0)
        if name == "cycle" and sun:
            assert 56 <= sum(f["night"] for f in frames) <= 68
            assert all(f["updates"] == f["SunDraws"] == 0 for f in frames if f["night"])
            if points:
                assert sum(f["pointUpdates"] for f in frames if f["night"]) > 50
    for name in ("place", "remove"):
        frames = [s["frame"] for s in data["samples"] if s["frame"]["phase"] == name]
        if sun:
            assert sum(f["updates"] for f in frames) >= 1
    if mode == "verify":
        assert data["VerifiedCandidates"] > 0
    return folder, data


def write_summary(root, datasets):
    rows = []
    for d in datasets:
        for phase in dict.fromkeys(s["frame"]["phase"] for s in d["samples"]):
            s = [x for x in d["samples"] if x["frame"]["phase"] == phase]
            f = [x["frame"] for x in s]
            intervals = sorted(x["interval"] for x in s)
            def percentile(p):
                return intervals[math.ceil(p * len(s)) - 1]
            rows.append(dict(scene=d["scene"], height=d["height"], profile=d["profile"], ao=d["ao"], phase=phase,
                frames=len(s), gpu=statistics.mean(x["gpu"] for x in s), depthGpu=statistics.mean(x["sunGpu"] for x in s),
                pointGpu=statistics.mean(x["pointGpu"] for x in s), cpu=statistics.mean(x["cpu"] for x in f),
                p50=percentile(.5), p95=percentile(.95), p99=percentile(.99), maximum=intervals[-1], totalMs=sum(intervals),
                updates=sum(x["updates"] for x in f), hits=sum(x["hits"] for x in f), overflow=sum(x["overflow"] for x in f),
                nightFrames=sum(x["night"] for x in f), pointUpdates=sum(x["pointUpdates"] for x in f),
                draws=statistics.mean(x["SunDraws"] for x in f), vertices=statistics.mean(x["SunVertices"] for x in f),
                solarAtlas=d["SunAtlasBytes"], pointAtlas=d["ShadowBytes"], meshPeak=max(x["mesh"] for x in f),
                arenaPeak=max(x["arena"] for x in f), devicePeak=max(x["device"] for x in f)))
    with (root / "timing.csv").open("w", newline="", encoding="utf-8") as file:
        writer = csv.DictWriter(file, fieldnames=rows[0])
        writer.writeheader()
        writer.writerows(rows)


def timing(root):
    datasets = []
    geometry = {}
    for world in ("alpine", "vertical"):
        for height in ("1080", "1420"):
            cases = [(p, True) for p in ("original", "direct", "sun", "points", "combined")]
            if world == "alpine":
                cases.extend((p, False) for p in ("original", "direct", "sun"))
            for profile, ao in cases:
                _, d = route(root, world, height, profile, ao=ao)
                assert geometry.setdefault((world, ao), d["ActiveMeshBytes"]) == d["ActiveMeshBytes"]
                datasets.append(d)
    write_summary(root, datasets)


def verify(root):
    if os.environ.get("VOXELITH_VULKAN_VALIDATION") != "1" or os.environ.get("VK_LOADER_DEBUG") != "layer":
        raise ValueError("Khronos validation and loader evidence are required.")
    for world in ("alpine", "vertical"):
        reference, _ = route(root, world, "probe", "original", "verify")
        for profile in ("sun", "combined"):
            cpu, _ = route(root, world, "probe", profile, "cpu")
            gpu, _ = route(root, world, "probe", profile, "verify")
            for image in ("day", "night", "direct", "restored", "enabled", "reference", "reference-later"):
                assert (cpu / (image + ".ppm")).read_bytes() == (gpu / (image + ".ppm")).read_bytes(), (world, profile, image)
            assert (cpu/"day.ppm").read_bytes() != (cpu/"night.ppm").read_bytes()
            assert (gpu/"reference.ppm").read_bytes() == (reference/"day.ppm").read_bytes()


def paired(root, dll):
    import run_cluster_lights as runner
    if not dll or not dll.is_file() or os.environ.get("VOXELITH_VULKAN_VALIDATION") == "1":
        raise ValueError("Provide the pilot DLL and run timings outside validation.")
    integrated = runner.DLL
    for height in ("1080", "1420"):
        for pilot in ((True, False) if height == "1080" else (False, True)):
            runner.DLL = str(dll) if pilot else integrated
            if pilot:
                folder = root / ("pilot-" + height)
                invoke(folder, "run", ["--sun-study", "alpine", height, 2, 512, 128, folder, "timing", "--textures", "on"])
            else:
                route(root, "alpine", height, "sun", ao=False)


def checkpoint(root, dll):
    import run_cluster_lights
    if not dll or not dll.is_file():
        raise ValueError("Provide the Release DLL built from 87e9c24 with --pilot-dll.")
    if os.environ.get("VOXELITH_VULKAN_VALIDATION") != "1" or os.environ.get("VK_LOADER_DEBUG") != "layer":
        raise ValueError("Enable validation for the archived executable.")
    run_cluster_lights.DLL = str(dll)
    for world in ("alpine", "hut"):
        folder = root / "checkpoint" / world
        invoke(folder, "run", ["--sun-study", world, "probe", 2, 512, 128, folder, "quality", "--textures", "on", "--ao", "on"])
        current = root / "pilot" / f"{world}-probe-2-512-128-quality"
        historical = json.loads((folder/"result.json").read_bytes())["checks"]
        measured = json.loads((current/"result.json").read_bytes())["checks"]
        for old, new in zip(historical, measured, strict=True):
            assert all(new[key] == value for key, value in old.items()), world
        for image in folder.glob("*.ppm"):
            assert image.read_bytes() == (current/image.name).read_bytes(), (world, image.name)
    old = (root/"checkpoint/alpine/open.ppm").read_bytes().split(b"\n", 3)[3]
    new = (root/"verify/alpine-probe-sun-verify-ao1/day.ppm").read_bytes().split(b"\n", 3)[3]
    assert len(old) == len(new) == 640*360*3
    for y in range(360):
        # The regular world adds a crosshair. Compare every other RGB value exactly.
        for start, end in (((0, 310), (331, 640)) if abs(y-180) <= 10 else ((0, 640),)):
            region = slice((y*640+start)*3, (y*640+end)*3)
            assert old[region] == new[region], (y, start, end)
    print("Archived pilot images and 229959 world pixels matched.", flush=True)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("root", type=Path)
    parser.add_argument("phase", choices=("timing", "verify", "checkpoint", "paired"))
    parser.add_argument("--pilot-dll", type=Path)
    args = parser.parse_args()
    if args.phase == "paired":
        paired(args.root, args.pilot_dll)
    elif args.phase == "checkpoint":
        checkpoint(args.root, args.pilot_dll)
    else:
        (timing if args.phase == "timing" else verify)(args.root)
