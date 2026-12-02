"""Run the fixed point-light gallery in independent Release processes from the repository root."""
import argparse
import csv
import json
import os
from pathlib import Path
import subprocess


def run(root, name, mode, *options):
    folder = root / name
    folder.mkdir(parents=True, exist_ok=True)
    cmd = ["dotnet", "exec", "bin/Release/net10.0/Voxelith.dll", "--point-light-study", mode, str(folder), *options]
    with (folder / "run.log").open("wb") as stream:
        subprocess.run(cmd, stdout=stream, stderr=subprocess.STDOUT, check=True)
    if os.environ.get("VOXELITH_VULKAN_VALIDATION") == "1":
        log = (folder / "run.log").read_text(encoding="utf-8", errors="replace")
        for marker in ("Validation Error", "Validation Warning", "VUID-", "SYNC-HAZARD"):
            if marker in log:
                raise RuntimeError(f"{name}: {marker} in run.log")
        if "layer" in os.environ.get("VK_LOADER_DEBUG", "").lower():
            for marker in ("Insert instance layer", "Inserted device layer"):
                if f'{marker} "VK_LAYER_KHRONOS_validation"' not in log:
                    raise RuntimeError(f"{name}: missing validation layer evidence: {marker}")
    print(name, flush=True)
    return json.loads((folder / "result.json").read_bytes())


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("output", type=Path)
    parser.add_argument("--checks", action="store_true", help="separate GPU correctness runs; inherits Vulkan validation settings")
    args = parser.parse_args()
    root = args.output
    if args.checks:
        verify = run(root, "verify", "verify", "--ao", "on")
        direct = run(root, "direct", "legacy", "--ao", "on")
        for key in ("referenceHash", "GalleryHash", "DirectHash", "depthHash"):
            assert verify["Checks"][key] == direct["Checks"][key], key
        run(root, "large", "verify", "large", "--ao", "on")
        run(root, "no-textures", "verify", "--textures", "off", "--ao", "on")
        run(root, "no-ao", "verify")
        run(root, "extreme-reference", "reference", "extreme", "--ao", "on")
        return
    results = {}
    for mode, name, extra in (("reference", "reference-1", []), ("gpu", "gpu-1", []), ("cpu", "cpu", []),
                              ("gpu", "gpu-2", ["reverse"]), ("reference", "reference-2", [])):
        results[name] = run(root, name, mode, *extra, "--ao", "on")
    baseline = results["reference-1"]
    for result in results.values():
        for key in ("referenceHash", "depthHash"):
            assert result["Checks"][key] == baseline["Checks"][key], key
        assert result["Geometry"] == baseline["Geometry"]
    for key in ("GalleryHash", "DirectHash"):
        assert results["gpu-1"]["Checks"][key] == results["cpu"]["Checks"][key] == results["gpu-2"]["Checks"][key]
    with (root / "matrix.csv").open("w", newline="", encoding="utf-8") as file:
        writer = csv.DictWriter(file, fieldnames=["process", *baseline["Rows"][0]])
        writer.writeheader()
        for name, result in results.items():
            for row in result["Rows"]:
                writer.writerow(dict(process=name, **row))


if __name__ == "__main__":
    main()
