"""Run from the project root after a Release build; arguments: layer directory and output directory."""
import os
from pathlib import Path
import re
import subprocess
import sys

CASES = (
    "--texture-smoke gpu --anisotropy 1",
    "--texture-smoke cpu --anisotropy 4",
    "--texture-smoke verify --anisotropy 1",
    "--texture-smoke legacy --anisotropy 1",
    "--material-gpu-study 4096 verify high --textures on",
    "--material-gpu-study 4096 cpu high --textures off",
    "--smoke --textures on",
    "--stream-smoke --textures on",
    "--volume-sight --volume-lod6 --detail-radius 3 --vertical-radius 3 --textures on",
    "--vulkan-lifetime-smoke --textures on",
    "--compat-benchmark alpine volume verify --detail-radius 3 --vertical-radius 3 --textures on",
    "--volume-benchmark verify --volume-lod6 --detail-radius 3 --vertical-radius 3 --textures on",
    "--compat-benchmark hills volume verify --detail-radius 3 --vertical-radius 3 --textures on",
    "--compat-benchmark flat volume verify --detail-radius 3 --vertical-radius 3 --textures on",
)


def main(layer_directory, output_directory):
    env = dict(os.environ, VK_LAYER_PATH=str(Path(layer_directory).resolve()),
               VOXELITH_VULKAN_VALIDATION="1", VK_LAYER_VALIDATE_SYNC="1",
               VK_LOADER_LAYERS_DISABLE="~implicit~", VK_LOADER_DEBUG="layer")
    directory = Path(output_directory)
    directory.mkdir(parents=True, exist_ok=True)
    failed = []
    for index, case in enumerate(CASES, 1):
        command = ["dotnet", "exec", "bin/Release/net10.0/Voxelith.dll", *case.split()]
        result = subprocess.run(command, env=env, stdout=subprocess.PIPE, stderr=subprocess.STDOUT)
        output = result.stdout.decode("utf-8", errors="replace")
        path = directory / f"{index:02d}-{case.split()[0][2:]}.log"
        path.write_bytes(result.stdout)
        instance = 'Insert instance layer "VK_LAYER_KHRONOS_validation"'
        device = 'Inserted device layer "VK_LAYER_KHRONOS_validation"'
        if result.returncode or instance not in output or device not in output or re.search(r"Validation (?:Error|Warning):|VUID-", output):
            failed.append(str(path))
        print(f"{index:02d} {case}: {result.returncode}", flush=True)
    if failed:
        raise SystemExit("Failed validation: " + ", ".join(failed))


if __name__ == "__main__":
    if len(sys.argv) != 3:
        raise SystemExit(__doc__)
    main(*sys.argv[1:])
