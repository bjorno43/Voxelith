"""Compare AoPilot GPU captures on matching terrain pixels. Uses only the standard library."""
import argparse
from array import array
import json
import math
from pathlib import Path
import statistics
import sys


def colors(directory, view):
    with (directory / f"view-{view}.ppm").open("rb") as stream:
        if [stream.readline().strip() for _ in range(3)] != [b"P6", b"960 540", b"255"]:
            raise ValueError("Unexpected RGB capture format")
        return stream.read()


def depths(directory, view):
    values = array("f")
    values.frombytes((directory / f"depth-{view}.f32").read_bytes())
    if sys.byteorder != "little":
        values.byteswap()
    return values


def linear(x):
    s = x / 255
    return s / 12.92 if s <= .04045 else ((s + .055) / 1.055) ** 2.4


RED, GREEN, BLUE = ([weight * linear(i) for i in range(256)] for weight in (.2126, .7152, .0722))


def luminance(rgb, j):
    return RED[rgb[j]] + GREEN[rgb[j + 1]] + BLUE[rgb[j + 2]]


def distribution(values):
    values.sort()
    return dict(mean=statistics.fmean(values), p95=values[math.ceil(.95 * len(values)) - 1],
                p99=values[math.ceil(.99 * len(values)) - 1], maximum=values[-1])


def measure(root, view):
    def path(name):
        return root / (name + "-1")

    def rgb(name):
        return colors(path(name), view)

    off = rgb("mixed-off-0.6-fade")
    mixed_depth = depths(path("mixed-off-0.6-fade"), view)
    if off != rgb("mixed-exact-0-fade") or mixed_depth != depths(path("mixed-exact-0-fade"), view):
        raise ValueError(f"Zero strength differs from disabled AO in view {view}")
    fine_depth = depths(path("fine-off-0-fade"), view)
    fine_off = rgb("fine-off-0-fade")
    unit = rgb("mixed-unit-0.6-fade")
    terrain = [i for i, d in enumerate(mixed_depth) if .01 < d < 1]
    paired = [i for i in terrain if .01 < fine_depth[i] < 1 and abs(mixed_depth[i] - fine_depth[i]) <= 5e-7]
    new_silhouette = sum((x < 1) != (y < 1) for x, y in zip(mixed_depth, fine_depth))
    result = dict(mixedTerrain=len(terrain), sharedDepth=len(paired), changedSilhouette=new_silhouette)
    quality = {}
    for mode in ("corners", "exact", "off"):
        sample = rgb(f"mixed-{mode}-0.6-fade")
        errors = [max(abs(sample[3*i+k] - unit[3*i+k]) for k in range(3)) for i in terrain]
        quality[mode] = dict(distribution(errors), above2=sum(e > 2 for e in errors))
    result["rgbErrorVsUnit"] = quality
    if rgb("fine-exact-0.6-fade") != rgb("fine-source-0.6-fade"):
        raise ValueError(f"Source/cut AO differ on all-fine geometry in view {view}")
    for mode, fade in (("exact", "raw"), ("exact", "fade"), ("source", "raw"), ("source", "fade")):
        mixed = rgb(f"mixed-{mode}-0.6-{fade}")
        fine = rgb(f"fine-exact-0.6-{fade}")
        deltas = []
        for i in paired:
            j = i * 3
            fine_ratio = luminance(fine, j) / luminance(fine_off, j)
            mixed_ratio = luminance(mixed, j) / luminance(off, j)
            deltas.append(abs(fine_ratio - mixed_ratio))
        result[f"{mode}-{fade}"] = dict(distribution(deltas), above10Percent=sum(d > .10 for d in deltas))
    for strength in (.35, .6):
        mixed = rgb(f"mixed-exact-{strength}-fade")
        result[f"meanAttenuation{strength}"] = statistics.fmean(
            1 - luminance(mixed, 3*i) / luminance(off, 3*i) for i in terrain)
    return result


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("directory", type=Path)
    parser.add_argument("output", type=Path)
    args = parser.parse_args()
    report = {name: measure(args.directory, i) for i, name in
              enumerate(("overview", "cave", "stairsTree", "far", "edit"))}
    args.output.write_text(json.dumps(report, indent=2) + "\n", encoding="utf-8")


if __name__ == "__main__":
    main()
