"""Run from the project root after dotnet build -c AoPilot. Measurements use the real Vulkan device."""
import argparse
from pathlib import Path
import subprocess


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("output", type=Path)
    args = parser.parse_args()
    variants = ["off", "corners", "exact", "source", "unit"]
    cases = [(mode, "mixed", 0.6, True, rep) for rep in range(1, 4)
             for mode in (variants if rep % 2 else reversed(variants))]
    cases += [("off", "fine", 0, True, 1), ("exact", "fine", 0.6, True, 1),
              ("exact", "mixed", 0.6, False, 1), ("exact", "fine", 0.6, False, 1),
              ("exact", "mixed", 0.35, True, 1), ("exact", "mixed", 0, True, 1),
              ("source", "fine", 0.6, True, 1), ("source", "mixed", 0.6, False, 1)]
    for mode, cut, strength, fade, rep in cases:
        folder = args.output / f"{cut}-{mode}-{strength}-{'fade' if fade else 'raw'}-{rep}"
        folder.mkdir(parents=True, exist_ok=True)
        cmd = ["dotnet", "exec", "bin/AoPilot/net10.0/Voxelith.dll", "--ao-study",
               "exact" if mode == "source" else mode, str(strength), cut, str(folder)]
        if mode == "source":
            cmd.append("--source-ao")
        if not fade:
            cmd.append("--unfaded")
        with (folder / "process.log").open("wb") as log:
            result = subprocess.run(cmd, stdout=log, stderr=subprocess.STDOUT)
        if result.returncode:
            raise SystemExit(f"{folder}: process exited {result.returncode}; see process.log")
        print(folder.name, flush=True)


if __name__ == "__main__":
    main()
