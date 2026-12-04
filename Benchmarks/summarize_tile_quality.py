"""Summarize visible-receiver quality and independently replay every recorded tile overflow."""
import argparse
import csv
import json
import struct
from pathlib import Path


def replay(path, poses, cols, rows, limit):
    data = path.read_bytes()
    offset = 0

    def read(fmt):
        nonlocal offset
        values = struct.unpack_from(fmt, data, offset)
        offset += struct.calcsize(fmt)
        return values

    for p in poses:
        step, tiles, pairs = read("<iii")
        assert (step, tiles, pairs) == (p["step"], p["Overflow"], p["Dropped"])
        if not tiles:
            continue
        # Difference grid from independent priority-ordered rectangles. Counts ignore the cap.
        stride = cols + 1
        delta = [0] * (stride * (rows + 1))
        (count,) = read("<i")
        ids = set()
        for _ in range(count):
            source, x0, x1, y0, y1 = read("<iHHHH")
            assert source not in ids and 0 <= x0 <= x1 < cols and 0 <= y0 <= y1 < rows
            ids.add(source)
            delta[y0 * stride + x0] += 1
            delta[y0 * stride + x1 + 1] -= 1
            delta[(y1 + 1) * stride + x0] -= 1
            delta[(y1 + 1) * stride + x1 + 1] += 1
        over = drops = 0
        for y in range(rows):
            coverage = 0
            for i in range(y * stride, y * stride + cols):
                if y:
                    delta[i] += delta[i - stride]
                coverage += delta[i]
                if coverage > limit:
                    over += 1
                    drops += coverage - limit
        assert (over, drops) == (tiles, pairs), (path, step, over, drops)
    assert offset == len(data)


def summary(poses, tiled):
    def total(field):
        return sum(p[field] for p in poses)
    samples = total("Samples")
    metrics = poses if tiled else [p["tileComparison"] for p in poses]
    matched = sum(m["JumpSamples" if tiled else "Matched"] for m in metrics)
    return dict(poses=len(poses), samples=samples, retainedPct=100 * total("Kept") / total("Reference"),
                meanError=sum(p["Samples"] * m["MeanError"] for p, m in zip(poses, metrics)) / samples,
                worstPoseP95=max(m["P95Error"] for m in metrics), maxError=max(m["MaxError"] for m in metrics),
                matched=matched, jumpAbove2Pct=100 * sum(m["JumpAbove2"] for m in metrics) / matched,
                jumpAbove10Pct=100 * sum(m["JumpAbove10"] for m in metrics) / matched,
                evaluations=sum(p["evaluations"] if tiled else p["Selected"] * p["Samples"] for p in poses) / samples,
                lostSamples=total("droppedSamples") if tiled else None, overflowTiles=total("Overflow") if tiled else None,
                rejectedPairs=total("Dropped") if tiled else None,
                gpuP95Max=max(p["GpuP95"] for p in poses) if tiled else None)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("quality", type=Path)
    parser.add_argument("csv", type=Path)
    opt = parser.parse_args()
    rows = {}
    for file in sorted(opt.quality.glob("*/result.json")):
        d = json.loads(file.read_bytes())
        exp = d["TileExperiment"]
        poses = exp["Quality"]
        assert len(poses) == 141
        size, cap, fixture = exp["Size"], exp["Budget"], exp["fixture"]
        replay(file.with_name("overflow.bin"), poses, exp["Columns"], exp["Rows"], cap)
        res = file.parent.name.split("-")[1]

        def add(profile, budget, row):
            key = (res, d["count"], fixture, profile, budget)
            if key in rows:
                assert rows[key] == row, (file, key)
            rows[key] = row
        add(f"tile{size}", cap, summary(poses, True))
        for c in d["Quality"]:
            add("global-stable" if c["Stable"] else "global-raw", c["Budget"], summary(c["Poses"], False))
    with opt.csv.open("w", newline="", encoding="utf-8") as file:
        writer = csv.writer(file)
        writer.writerow(["res", "registered", "fixture", "profile", "cap", *next(iter(rows.values()))])
        for key, row in sorted(rows.items()):
            writer.writerow([*key, *row.values()])


if __name__ == "__main__":
    main()
