"""Audit the archived tiled controls and collect the clustered benchmark CSVs."""
import argparse
import csv
import json
from pathlib import Path
import shutil
import statistics
import zipfile


def save(path, rows):
    with path.open("w", newline="", encoding="utf-8") as file:
        writer = csv.DictWriter(file, rows[0])
        writer.writeheader()
        writer.writerows(rows)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("root", type=Path)
    parser.add_argument("output", type=Path)
    opt = parser.parse_args()
    opt.output.mkdir(parents=True, exist_ok=True)
    quality = []
    steps = (0, 1, 23, 24, 46, 47, 69, 70, 71, 92, 93, 115, 116, 139, 140)
    with zipfile.ZipFile("docs/benchmarks/2026-12-04-tiled-forward/metingen.zip") as old:
        for file in sorted(opt.root.glob("*/sweep.csv")):
            with file.open() as stream:
                rows = list(csv.DictReader(stream))
            assert len(rows) == 40
            quality.extend(rows)
            for row in rows:
                if row["world"] != "settlement" or row["slices"] not in ("-1", "0"):
                    continue
                count, fixture, cap = row["sources"], row["fixture"], int(row["cap"])
                if row["slices"] == "0" and cap == 64 and fixture != "mixed":
                    continue  # these two tiled-64 controls are new
                recorded = cap if row["slices"] == "0" else 32
                key = f"quality/settlement-1080-{count}-tile32-{recorded}-quality-{fixture}-1/result.json"
                d = json.loads(old.read(key))
                poses = d["TileExperiment"]["Quality"] if row["slices"] == "0" else next(
                    c["Poses"] for c in d["Quality"] if c["Stable"] and c["Budget"] == cap)
                for field in ("Reference", "Kept", "Samples"):
                    assert abs(sum(poses[i][field] for i in steps) - float(row[field.lower()])) < .0002, (key, field)
    assert len(quality) == 240
    save(opt.output / "quality.csv", quality)
    native = opt.root / "native/matrix.csv"
    with native.open() as stream:
        matrix = list(csv.DictReader(stream))
    assert len({tuple(r[k] for k in ("world", "res", "sources", "fixture", "cap", "profile")) for r in matrix}) == len(matrix) == 84
    assert all(int(r["poolDrops"]) == 0 for r in matrix)
    shutil.copyfile(native, opt.output / "native.csv")
    fragments = []
    for file in sorted((opt.root / "fragments").glob("*/fragment.json")):
        d = json.loads(file.read_bytes())
        lit, unlit = d["LitMs"], d["UnlitMs"]
        assert len(lit) == len(unlit) == 48
        fragments.append(dict(run=file.parent.name, width=d["width"], cap=d["budget"], fixture=d["fixture"],
                              samples=len(lit), litMs=statistics.mean(lit), unlitMs=statistics.mean(unlit),
                              deltaMs=d["DeltaMs"], litP95=sorted(lit)[45], unlitP95=sorted(unlit)[45]))
    assert len(fragments) == 30
    save(opt.output / "fragments.csv", fragments)


if __name__ == "__main__":
    main()
