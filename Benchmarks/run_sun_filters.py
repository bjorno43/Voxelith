"""Run from the repository root after dotnet build -c Release. Separate quality readback from GPU timings."""
import argparse
import csv
import json
import math
import os
from pathlib import Path
from statistics import mean

from run_cluster_lights import invoke

PROFILES = [(size, kernel) for size in (512, 1024) for kernel in ("nearest", "pcf2", "pcf3")]
SURFACE = ["--textures", "on", "--ao", "on"]


def table(path, rows):
    with path.open("w", newline="", encoding="utf-8") as file:
        writer = csv.DictWriter(file, fieldnames=rows[0].keys())
        writer.writeheader()
        writer.writerows(rows)


def timing(root, paired=False, profiles=PROFILES):
    assert os.environ.get("VOXELITH_VULKAN_VALIDATION") != "1"
    rows = []
    geometry = None
    order = list(enumerate((profiles, list(reversed(profiles))), 1))
    if paired:
        pair = [(512, "nearest"), (1024, "pcf2")]
        order = [(0, pair[:1]), (1, pair), (2, list(reversed(pair)))]
    for repeat, profiles in order:
        for size, kernel in profiles:
            out = root / f"timing-{repeat}-{size}-{kernel}"
            invoke(out, "gpu", ["--world-sun-route", "alpine", "1420", "combined", "gpu", out,
                                "--sun-filter", kernel, "--sun-size", size, *SURFACE])
            data = json.loads((out / "result.json").read_bytes())
            assert data["SunAtlasBytes"] == size**2 * 8 and data["ShadowBytes"] == 256**2 * 24
            assert geometry in (None, data["ActiveMeshBytes"])
            geometry = data["ActiveMeshBytes"]
            if repeat == 0:
                continue  # Discard one complete route to warm the device.
            for phase in ("static", "noon", "cycle", "flight"):
                frames = [s for s in data["samples"] if s["frame"]["phase"] == phase]
                intervals = sorted(s["interval"] for s in frames)
                assert len(frames) == 128
                rows.append(dict(size=size, kernel=kernel, repeat=repeat, phase=phase, frames=len(frames),
                                 gpu=mean(s["gpu"] for s in frames), solarDepthGpu=mean(s["sunGpu"] for s in frames),
                                 cpu=mean(s["frame"]["cpu"] for s in frames), p50=intervals[63], p95=intervals[121],
                                 p99=intervals[126], maximum=intervals[-1], atlas=data["SunAtlasBytes"]))
            table(root / "timing.csv", rows)
            print(out.name, flush=True)


def quality(root):
    rows, windows = [], []
    for size, kernel in PROFILES:
        for scene in ("alpine", "flat", "hut"):
            out = root / f"{scene}-{size}-{kernel}"
            mode = "quality" if scene == "hut" else "temporal"
            invoke(out, "quality", ["--sun-study", scene, "probe", 2, size, 128, out, mode,
                                    "--sun-filter", kernel, *SURFACE])
            if scene == "hut":
                d = json.loads((out / "result.json").read_bytes())
                windows.extend(dict(size=size, kernel=kernel, **check) for check in d["checks"])
                checks = d["checks"][:3]
                assert checks[1]["patchLit"] == checks[1]["leaks"] == checks[1]["peakClosedPatchGain"] == 0
                assert all(c["contact"] > 0 and c["contactLeaks"] == 0 for c in checks)
                assert all(c["patchLit"] >= .75*c["patch"] for c in checks[::2])
                if (size, kernel) == (1024, "pcf2"):
                    assert (out/"closed.ppm").read_bytes() == (out/"closed-ambient.ppm").read_bytes()
                    assert all(c["fullyBlockedContactLeaks"] == 0 for c in d["checks"])
                continue
            d = json.loads((out / "temporal.json").read_bytes())
            for segment in d["report"]:
                phases = segment["bands"]
                total = {k: sum(b[k] for b in phases) for k in phases[0]}
                for band, b in zip(("inner", "blend", "outer", "all"), [*phases, total]):
                    if not b["Stable"]:
                        continue
                    rows.append(dict(scene=scene, size=size, kernel=kernel, phase=segment["phase"], band=band,
                                     hardPer1000=1000*b["Hard"]/b["Stable"], backtrackPer1000=1000*b["Reversal"]/b["Stable"],
                                     rmsStable=math.sqrt(b["Squared"]/b["Stable"]), **b))
        print(size, kernel, flush=True)
    table(root / "quality.csv", rows)
    table(root / "window.csv", windows)
    def alpine(size, kernel, phase):
        return next(r for r in rows if (r["scene"], r["size"], r["kernel"], r["phase"], r["band"]) ==
                    ("alpine", size, kernel, phase, "all"))
    for phase in ("slow", "normal", "fast"):
        old, new = alpine(512, "nearest", phase), alpine(1024, "pcf2", phase)
        assert old["Hard"] > 100 and old["Crossing"] == new["Crossing"] > 0
        assert new["Hard"] < .6*old["Hard"] and new["rmsStable"] < .8*old["rmsStable"], (phase, old, new)


def native_images(root):
    rows = []
    for size, kernel in PROFILES:
        out = root / f"lit-{size}-{kernel}"
        invoke(out, "capture", ["--sun-study", "alpine", "1420", 2, size, 128, out, "temporal-lit",
                                "--sun-filter", kernel, *SURFACE])
        d = json.loads((out / "temporal.json").read_bytes())
        assert (d["w"],d["h"]) == (3440,1420) and not d["diagnosticVisibility"]
        bands = d["report"][0]["bands"]
        total = {k: sum(b[k] for b in bands) for k in bands[0]}
        rows.append(dict(size=size, kernel=kernel, receivers=sum(d["receiverCounts"]),
                         luminanceRms=math.sqrt(total["Squared"]/total["Stable"]),
                         luminanceBacktrack=total["Reversal"]/total["Stable"],
                         stable=total["Stable"], crossing=total["Crossing"], hard=total["Hard"],
                         meanStepAtCrossing=total["EdgeVariation"]/max(1,total["Crossing"])))
        table(root / "native-images.csv", rows)
        print(out.name, flush=True)
    old = rows[0]
    selected = next(r for r in rows if (r["size"],r["kernel"]) == (1024,"pcf2"))
    assert selected["stable"] == old["stable"] and selected["crossing"] == old["crossing"] > 0
    assert selected["luminanceRms"] < .6*old["luminanceRms"]
    assert selected["luminanceBacktrack"] < .85*old["luminanceBacktrack"]


def verify(root):
    if os.environ.get("VOXELITH_VULKAN_VALIDATION") != "1" or os.environ.get("VK_LOADER_DEBUG") != "layer":
        raise RuntimeError("Enable Khronos synchronization validation and loader logging.")
    for scene in ("alpine", "vertical"):
        images = None
        for mode in ("cpu", "verify"):
            out = root / f"{scene}-pcf2-{mode}"
            invoke(out, "validation", ["--world-sun-route", scene, "probe", "combined", mode, out,
                                      "--sun-filter", "pcf2", "--sun-size", 1024, *SURFACE])
            current = {p.name: p.read_bytes() for p in out.glob("*.ppm")}
            assert len(current) == 7 and (images is None or images == current)
            images = current
    for size, kernel in PROFILES:
        out = root / f"hut-{size}-{kernel}"
        invoke(out, "validation", ["--sun-study", "hut", "probe", 2, size, 128, out, "quality",
                                   "--sun-filter", kernel, *SURFACE])
        checks = json.loads((out/"result.json").read_bytes())["checks"]
        assert checks[1]["leaks"] == checks[1]["peakClosedPatchGain"] == 0


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("root", type=Path)
    parser.add_argument("phase", choices=("timing","paired","quality","native-images","verify"))
    args = parser.parse_args()
    {"timing": timing, "paired": lambda root: timing(root, paired=True), "quality": quality, "native-images": native_images, "verify": verify}[args.phase](args.root)
