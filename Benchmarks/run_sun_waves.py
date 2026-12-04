"""Reproduce the rotating voxel shadow artifact against checkpoint 1f43194's PCF2."""
import argparse
import json
import math
import os
from pathlib import Path

from run_cluster_lights import invoke
from run_sun_filters import SURFACE, table


def study(root, scene, kernel, route):
    out = root / f"{scene}-{kernel}-{route}"
    res = "1420" if route.startswith("wave") else "probe"
    invoke(out, "capture", ["--sun-study", scene, res, 2, 1024, 128, out, route, "--sun-filter", kernel, *SURFACE])
    print(out.name, flush=True)
    name = "result" if route == "quality" else "temporal"
    return json.loads((out / (name + ".json")).read_bytes())


def wave(root):
    rows = []
    for route in ("wave", "wave-late"):
        sets = {}
        full_view = {}
        for kernel in ("pcf2", "voxel"):
            frame = study(root, "alpine", kernel, route)["report"][0]
            sets[kernel] = frame["patches"]
            values = frame["bands"]
            total = {k: sum(b[k] for b in values) for k in values[0]}
            rms = math.sqrt(total["Squared"] / total["Stable"])
            backtrack = total["Reversal"] / total["Stable"]
            full_view[kernel] = (rms, backtrack)
            for p in frame["patches"]:
                rows.append(dict(route=route, kernel=kernel, fullViewRms=rms,
                                 fullViewBacktrack=backtrack, **p))
            table(root / "waves.csv", rows)
        assert full_view["voxel"][0] < .6 * full_view["pcf2"][0]
        assert full_view["voxel"][1] < .15 * full_view["pcf2"][1]
        assert len(sets["pcf2"]) == len(sets["voxel"]) > 0
        if route == "wave":
            assert len(sets["pcf2"]) == 4 and all(p["patches"] >= 10 for p in sets["pcf2"])
        for old, new in zip(sets["pcf2"], sets["voxel"], strict=True):
            for key in ("area", "side", "receivers", "steps", "patches"):
                assert new[key] == old[key]
            # A region fully in shadow can have zero baseline variation. Preserve that floor.
            assert new["meanBacktrack"] <= max(.00001, .4*old["meanBacktrack"]), (route, old, new)


def verify(root):
    if os.environ.get("VOXELITH_VULKAN_VALIDATION") != "1" or os.environ.get("VK_LOADER_DEBUG") != "layer":
        raise RuntimeError("Enable synchronization validation and loader logging.")
    for scene in ("alpine", "flat"):
        old, new = (study(root, scene, k, "temporal") for k in ("pcf2","voxel"))
        assert old["receiverCounts"] == new["receiverCounts"]
        for a,b in zip(old["report"], new["report"], strict=True):
            for field in ("Stable","Crossing","Unknown"):
                assert [v[field] for v in a["bands"]] == [v[field] for v in b["bands"]]
            if scene == "alpine" and a["phase"] in ("slow","normal","fast"):
                assert sum(v["EdgeVariation"] for v in b["bands"]) > .75*sum(v["Crossing"] for v in b["bands"]) > 0
                for field in ("FalseDark","FalseLight"):
                    assert sum(v[field] for v in b["bands"]) < sum(v[field] for v in a["bands"])
                assert sum(v["Hard"] for v in b["bands"]) < .15*sum(v["Hard"] for v in a["bands"])
                assert sum(v["Reversal"] for v in b["bands"]) < .12*sum(v["Reversal"] for v in a["bands"])
    hut = study(root, "hut", "voxel", "quality")
    checks = hut["checks"]
    assert checks[1]["leaks"] == checks[1]["patchLit"] == 0
    assert all(c["patchLit"] >= .9*c["patch"] for c in checks[:3:2])
    assert all(c["fullyBlockedContactLeaks"] == 0 for c in checks)
    room = root/"hut-voxel-quality"
    assert (room/"closed.ppm").read_bytes() == (room/"closed-ambient.ppm").read_bytes()
    for scene in ("alpine","vertical"):
        images = None
        for mode in ("cpu","verify"):
            out = root / f"{scene}-voxel-{mode}"
            invoke(out, "validation", ["--world-sun-route", scene,"probe","combined",mode,out,
                                      "--sun-filter","voxel","--sun-size",1024,*SURFACE])
            current = {p.name:p.read_bytes() for p in out.glob("*.ppm")}
            assert len(current) == 7 and (images is None or images == current)
            images = current


def coverage(root):
    if os.environ.get("VOXELITH_VULKAN_VALIDATION") != "1" or os.environ.get("VK_LOADER_DEBUG") != "layer":
        raise RuntimeError("Enable synchronization validation and loader logging.")
    for scene in ("alpine", "hut"):
        for cascades, size in ((1,256),(4,512)):
            original = None
            for kernel in ("pcf2","voxel"):
                out = root/f"{scene}-{cascades}-{size}-{kernel}"
                invoke(out, "validation", ["--sun-study",scene,"probe",cascades,size,256,out,"quality",
                                          "--sun-filter",kernel,*SURFACE])
                if cascades == 1:  # Every sample footprint exceeds one unit voxel.
                    images = {p.name:p.read_bytes() for p in out.glob("*.ppm")}
                    assert images and (original is None or original == images)
                    original = images


def timing(root):
    import run_sun_filters
    warm = root / "warm"
    invoke(warm, "gpu", ["--world-sun-route","alpine","1420","combined","gpu",warm,
                         "--sun-filter","pcf2","--sun-size",1024,*SURFACE])
    run_sun_filters.timing(root, profiles=[(1024,"pcf2"),(1024,"voxel")])


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("root", type=Path)
    parser.add_argument("phase", choices=("wave","verify","timing","coverage"))
    args = parser.parse_args()
    {"wave":wave, "verify":verify, "coverage":coverage, "timing":timing}[args.phase](args.root)
