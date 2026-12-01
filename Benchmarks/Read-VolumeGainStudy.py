"""Summarize the split-gain pilot from the generated scene directory or its archived ZIP."""
import argparse
import csv
import json
import statistics
import zipfile
from pathlib import Path


def load(path):
    if path.is_dir():
        return [json.loads(p.read_bytes()) for p in sorted(path.glob("*/*.json"))]
    with zipfile.ZipFile(path) as archive:
        return [json.loads(archive.read(p)) for p in sorted(archive.namelist()) if p.endswith(".json")]


def rows(scene):
    for r in scene["Rows"]:
        evaluation = scene["Evaluations"][str(r["Code"])]
        regions = evaluation["Regions"][:len(scene["Regions"])]
        axes = [a for region in regions for a in region["Axis"]]
        masks = [view for region in regions for view in (region["Masks"] or [])]
        row = dict(world=scene["World"], seed=scene["Seed"], tile=f'{scene["TileX"]}/{scene["TileZ"]}',
                   budget=r["Budget"], cap=r["Cap"], options=r["Options"], mode=r["Method"], code=r["Code"],
                   triangles=r["Cost"]["Triangles"], mesh_bytes=r["Cost"]["MeshBytes"],
                   extra_triangles=r["Cost"]["Triangles"] - scene["BaseTriangles"],
                   collateral_triangles=r["Cost"]["CollateralDelta"], balance_leaves=r["Cost"]["BalanceLeaves"],
                   loss=evaluation["WeightedLoss"], guard_loss=evaluation["GuardLoss"],
                   mask_fn=sum(m[0] for m in masks) if masks else None,
                   mask_fp=sum(m[1] for m in masks) if masks else None)
        for field in ("Lines", "Missing", "Extra", "Matched", "Displacement", "WrongMaterial",
                      "TopMatched", "WrongTop", "Platforms", "PlatformsKept", "Caves", "CavesKept", "Shelves", "ShelvesKept"):
            row[field] = sum(a[field] for a in axes)
        assert row["mesh_bytes"] == 48 * row["triangles"]
        if r["Method"] != "distance":
            assert .95 * r["Cap"] <= row["extra_triangles"] <= r["Cap"]
        yield row


def total(group, key):
    return sum(row[key] for row in group if row[key] is not None)


def ranks(values):
    ordered = sorted(values)
    return [ordered.index(v) + (ordered.count(v) - 1) / 2 for v in values]


def prediction(scenes):
    delays = []
    correlations = []
    for scene in scenes:
        predicted, measured = [], []
        for i, region in enumerate(scene["Regions"]):
            estimate = [region["Summary"][name]["Weighted"] for name in ("Parent", "Children", "Grandchildren")]
            actual = []
            for code in scene["UniformDepthCodes"]:
                axis = scene["Evaluations"][str(code)]["Regions"][i]["Axis"]
                actual.append(total(axis, "RawLoss") / total(axis, "Lines"))
            if actual[0] > 0 and actual[1] >= .99 * actual[0] and actual[2] <= .9 * actual[0]:
                delays.append((scene["World"], scene["Seed"], scene["TileX"], i, actual, estimate))
            for depth, name in enumerate(("SingleSplitCost", "DoubleSplitCost"), 1):
                cost = region[name]["Triangles"] - scene["BaseTriangles"]
                if cost > 0:
                    predicted.append(region["Weight"] * (estimate[0] - estimate[depth]) / cost)
                    measured.append(region["Weight"] * (actual[0] - actual[depth]) / cost)
        if len(set(predicted)) > 1 and len(set(measured)) > 1:
            correlations.append(statistics.correlation(ranks(predicted), ranks(measured)))
    print("Within-scene Spearman median, valid scenes:", round(statistics.median(correlations), 3), len(correlations))
    print("Delayed improvement (first <=1%, two levels >=10%):", len(delays))
    if delays:
        print("Example:", delays[0])


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("source", type=Path, nargs="?", default=Path("artifacts/benchmarks/volume-gain-study"))
    parser.add_argument("--csv", type=Path)
    args = parser.parse_args()
    scenes = load(args.source)
    data = [row for scene in scenes for row in rows(scene)]
    if args.csv:
        with args.csv.open("w", newline="", encoding="utf-8") as file:
            writer = csv.DictWriter(file, data[0].keys(), lineterminator="\n")
            writer.writeheader()
            writer.writerows(data)
    held = [s for s in scenes if s["Seed"] != 1337]
    matched = [r for r in data if r["seed"] != 1337 and r["budget"] > 0]
    for world in ("flat", "hills", "alpine", "vertical"):
        print("\n" + world)
        group = [r for r in matched if r["world"] == world]
        controls = [r for r in group if r["mode"] == "step"]
        for name in ("nearest", "step", "residual", "gain", "gain-no-tail"):
            selected = [r for r in group if r["mode"] == name]
            pairs = list(zip(selected, controls, strict=True))
            assert all((a["seed"], a["tile"], a["budget"]) == (b["seed"], b["tile"], b["budget"]) for a, b in pairs)
            print(name, "mean loss", round(statistics.mean(r["loss"] for r in selected), 4),
                  "W/T/L", [sum(test(a["loss"] - b["loss"]) for a, b in pairs)
                             for test in (lambda d: d < -1e-8, lambda d: abs(d) <= 1e-8, lambda d: d > 1e-8)],
                  "FN/FP/MAE/material", total(selected, "Missing"), total(selected, "Extra"),
                  round(total(selected, "Displacement") / max(1, total(selected, "Matched")), 4),
                  total(selected, "WrongMaterial"), "mask FN/FP", total(selected, "mask_fn"), total(selected, "mask_fp"),
                  "platform/cave/shelf/wrong top", *(total(selected, k) for k in ("PlatformsKept", "CavesKept", "ShelvesKept", "WrongTop")))
        ws = [s for s in held if s["World"] == world]
        print("Median catalog ms, MiB, legacy ms, MiB, exact cost s, MiB",
              *(round(statistics.median(s[k] for s in ws) / scale, 3) for k, scale in (
                  ("BuildMs", 1), ("BuildAllocatedBytes", 2**20), ("OldBuildMs", 1), ("OldBuildAllocatedBytes", 2**20),
                  ("GeometryMs", 1000), ("GeometryAllocatedBytes", 2**20))))
    prediction(held)
    windows = [r for r in data if r["seed"] != 1337 and r["budget"] < 0]
    print("Matched extended distance windows:", sum(r["mode"] == "step" for r in windows), "/", sum(r["mode"] == "distance" for r in windows))
    print("Edit plus undo (rebuild/reuse/stale):", *(sum(s["CacheCheck"][k] for s in held) for k in ("Rebuilt", "Reused", "StaleResultsRejected")))


if __name__ == "__main__":
    main()
