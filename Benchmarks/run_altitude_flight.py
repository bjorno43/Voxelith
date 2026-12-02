"""Run the Alpine flight from the project root and compare the two settled GPU traces."""
import argparse
import csv
import json
from pathlib import Path
import subprocess


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("directory", type=Path)
    parser.add_argument("--binary", type=Path, default=Path("bin/Release/net10.0/Voxelith.dll"))
    args = parser.parse_args()
    args.directory.mkdir(parents=True, exist_ok=True)
    traces = {}
    for mode in ("off", "on"):
        path = args.directory / f"textures-{mode}.csv"
        log = args.directory / f"textures-{mode}.log"
        with log.open("wb") as stream:
            subprocess.run(["dotnet", "exec", args.binary, "--alpine-altitude-flight", path, "--textures", mode],
                           check=True, stdout=stream, stderr=subprocess.STDOUT)
        metrics = [json.loads(line) for line in log.read_text(encoding="utf-8", errors="replace").splitlines()
                   if line.startswith('{"Enabled":')]
        if len(metrics) != 1 or metrics[0]["Enabled"] != (mode == "on") or (metrics[0]["TextureLayers"] > 0) != (mode == "on"):
            raise SystemExit(f"The renderer did not confirm the requested texture mode {mode}. See {log}.")
        with path.open(newline="") as stream:
            traces[mode] = [row for row in csv.DictReader(stream) if row["phase"] == "settled"]
    a, b = traces["off"], traces["on"]
    if not a or len(a) != len(b):
        raise SystemExit("Missing settled stops in the paired altitude trace.")
    for left, right in zip(a, b):
        # The arena can grow at different frames while an asynchronous partition is staged.
        changed = [key for key in left if key != "arena_bytes" and left[key] != right[key]]
        if changed:
            raise SystemExit(f"Texture parity failed at stop {left['stop']}, Y={left['y']}: {changed}")
    print(f"{len(a)} stops: matching active LODs, coverage, mesh bytes and GPU depth with textures off/on.")


if __name__ == "__main__":
    main()
