"""Compare sampled GPU luminance for matched camera rays, separated from depth/silhouette changes."""
import argparse
import gzip
import json
import math
from pathlib import Path
import statistics
import struct

PIXEL = struct.Struct("<f9B")
LINEAR = [((i / 255 + .055) / 1.055) ** 2.4 if i / 255 > .04045 else i / 255 / 12.92 for i in range(256)]


def luminance(pixel, offset):
    return sum(weight * LINEAR[channel] for weight, channel in
               zip((.2126, .7152, .0722), pixel[offset:offset+3]))


def quantile(values, q):
    return values[math.ceil(q * len(values)) - 1]


def delta(a, b, moving=False):
    diffs = []
    silhouettes = 0
    for p, q in zip(PIXEL.iter_unpack(a), PIXEL.iter_unpack(b), strict=True):
        silhouettes += (p[0] < 1) != (q[0] < 1)
        if not (.01 < p[0] < 1 and .01 < q[0] < 1 and abs(p[0]-q[0]) <= 5e-7):
            continue
        first, second = luminance(p, 1), luminance(q, 1)
        if min(first, second) == 0:
            continue
        diffs.append(100 * abs(luminance(p, 4)/first - luminance(q, 7 if moving else 4)/second))
    diffs.sort()
    return dict(paired=len(diffs), changedSilhouette=silhouettes, mean=statistics.fmean(diffs),
                p95=quantile(diffs,.95), p99=quantile(diffs,.99), maximum=diffs[-1], above10=sum(d>10 for d in diffs))


def range_sweep(folder):
    with gzip.open(folder / "view-0.gz", "rb") as stream:
        samples = list(PIXEL.iter_unpack(stream.read()))
    ground = [(i, base) for i, pixel in enumerate(samples) if .01 < pixel[0] < 1
              and (base := luminance(pixel, 1)) > 0]
    with gzip.open(folder / "range.gz", "rb") as stream:
        steps, = struct.unpack("<i", stream.read(4))
        previous = []
        rows = []
        for step in range(steps + 1):
            frame = stream.read(3 * len(samples))
            current = [100 * (.2126 * LINEAR[frame[i*3]] + .7152 * LINEAR[frame[i*3+1]] +
                              .0722 * LINEAR[frame[i*3+2]]) / base for i, base in ground]
            if previous:
                changes = sorted(abs(x-y) for x, y in zip(current, previous))
                rows.append(dict(step=step, mean=statistics.fmean(changes), p99=quantile(changes, .99),
                                 maximum=changes[-1], above10=sum(d > 10 for d in changes)))
            previous = current
        if stream.read(1):
            raise ValueError("Unexpected trailing range samples")
    return dict(paired=len(ground), steps=rows)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("matrix", type=Path)
    parser.add_argument("output", type=Path)
    parser.add_argument("--validation", type=Path, help="directory with verify and sync GPU range sweeps")
    args = parser.parse_args()
    if args.validation:
        sweeps = {name: range_sweep(args.validation / name) for name in ("verify", "sync")}
        args.output.with_name("range.json").write_text(json.dumps(sweeps, indent=2)+"\n", encoding="utf-8")
    rows = {}
    for folder in sorted(args.matrix.glob("*-integrated-*")):
        ref = folder.with_name(folder.name.replace("-integrated-", "-pilot-"))
        with gzip.open(folder / "view-0.gz", "rb") as stream:
            start = stream.read()
        result = {}
        for stop in (0,1,2,4):
            with gzip.open(folder / f"view-{stop}.gz", "rb") as stream:
                cut = stream.read()
            with gzip.open(ref / f"view-{stop}.gz", "rb") as stream:
                pilot = stream.read()
            result[stop] = dict(reference=delta(pilot,cut), changedCut=delta(start,cut),
                                movingObserver=delta(cut,cut,True))
        rows[folder.name] = result
    args.output.write_text(json.dumps(rows, indent=2)+"\n", encoding="utf-8")


if __name__ == "__main__":
    main()
