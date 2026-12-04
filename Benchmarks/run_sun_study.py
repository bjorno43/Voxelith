"""Run from the repo root after a Release build. Use separate shells for timing and validation."""
import argparse
import csv
import json
import math
import os
from pathlib import Path
from statistics import mean

from run_cluster_lights import invoke


def run(root, scene, height, profile, side=512, distance=128, route="timing", ao=False):
    key = f"{scene}-{height}-{profile}-{side}-{distance}-{route}"
    folder = root / key
    invoke(folder, "run", ["--sun-study", scene, height, profile, side, distance, folder, route,
                           "--textures", "on", *(["--ao", "on"] if ao else [])])
    print(key, flush=True)
    return json.loads((folder / "result.json").read_bytes())


def save(path, rows):
    with path.open("w", newline="", encoding="utf-8") as file:
        writer = csv.DictWriter(file, fieldnames=rows[0])
        writer.writeheader()
        writer.writerows(rows)


def timing(root):
    rows = []
    geometry = {}
    for scene in ("hut", "alpine"):
        for height in ("1080", "1420"):
            cases = [(p, 512, 128, "timing") for p in ("reference", "direct", 1, 2, 3, 4)]
            cases += [(p, 512, 128, "combo") for p in ("reference", "direct", 2)]
            if height == "1420":
                cases += [(2, s, d, "timing") for s, d in ((256, 128), (1024, 128), (512, 64), (512, 256))]
            for profile, side, distance, route in cases:
                d = run(root, scene, height, profile, side, distance, route)
                assert geometry.setdefault(scene, d["ActiveMeshBytes"]) == d["ActiveMeshBytes"]
                assert d["isolatedMeshJobs"] == d["isolatedUploads"] == 0
                for phase, name in enumerate(("static", "dawn", "noon", "dusk", "flight")):
                    s = [x for x in d["samples"] if x["frame"]["phase"] == phase]
                    assert len(s) == 128
                    t = sorted(x["interval"] for x in s)
                    def avg(key):
                        return round(mean(x["frame"][key] for x in s), 5)
                    rows.append(dict(scene=scene, height=height, profile=profile, size=side, distance=distance,
                        route=route, phase=name, gpu=mean(x["gpu"] for x in s), depthGpu=mean(x["sunGpu"] for x in s),
                        pointGpu=mean(x["pointGpu"] for x in s), cpu=avg("cpu"), select=avg("SunPrepareMs"),
                        record=avg("SunRecordMs"), draws=avg("SunDraws"), vertices=avg("SunVertices"),
                        updates=sum(x["frame"]["Updates"] for x in s), hits=sum(x["frame"]["Hits"] for x in s),
                        overflow=sum(x["frame"]["Overflows"] for x in s), candidates=avg("Candidates"),
                        pointUpdates=sum(x["frame"]["pointUpdates"] for x in s), pointDraws=avg("ShadowDrawCalls"),
                        atlas=d["SunAtlasBytes"], pointAtlas=d["ShadowBytes"], mesh=d["ActiveMeshBytes"],
                        p50=t[math.ceil(.5*len(t))-1], p95=t[math.ceil(.95*len(t))-1], p99=t[math.ceil(.99*len(t))-1], maximum=t[-1],
                        editMs=mean(x["ms"] for x in d["edits"]), editUpdates=mean(x["updates"] for x in d["edits"])))
    save(root / "timing.csv", rows)


def verify(root):
    if os.environ.get("VOXELITH_VULKAN_VALIDATION") != "1" or os.environ.get("VK_LOADER_DEBUG") != "layer":
        raise ValueError("Verification requires Khronos validation and loader evidence.")
    rows = []
    for scene in ("hut", "alpine"):
        for count, side, distance in [(n, 512, 128) for n in (1, 2, 3, 4)] + [(2,256,128),(2,1024,128),(2,512,64),(2,512,256)]:
            d = run(root, scene, "probe", count, side, distance, "quality", True)
            assert d["VerifiedCandidates"] > 0
            rows += [dict(scene=scene, count=count, side=side, distance=distance, **check) for check in d["checks"]]
        d = run(root, scene, "1080" if scene == "hut" else "1420", 2, route="verify", ao=True)
        assert d["VerifiedCandidates"] > 0
    save(root / "quality.csv", rows)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("root", type=Path)
    parser.add_argument("phase", choices=("timing","verify"))
    args = parser.parse_args()
    (timing if args.phase == "timing" else verify)(args.root)
