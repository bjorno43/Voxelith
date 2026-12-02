"""Paired streaming flights. Build Release and AoPilot before running from the repository root."""
import argparse
import csv
import json
from pathlib import Path
import statistics
import subprocess


def run(output, case, world, mode, width, height, detail, vert, radius, *more, lod=(256, 128)):
    directory = output / case
    directory.mkdir(parents=True, exist_ok=True)
    build = "AoPilot" if mode == "pilot" else "Release"
    draw = mode if mode in ("pilot", "legacy", "verify", "cpu") else "gpu"
    cmd = ["dotnet", "exec", f"bin/{build}/net10.0/Voxelith.dll", "--ao-route", world,
           str(width), str(height), str(directory), draw, "--volume-lod6", "--lod-horizontal", str(lod[0]),
           "--lod-vertical", str(lod[1]), "--detail-radius", str(detail), "--vertical-radius", str(vert)]
    if mode != "off":
        cmd += ["--ao", "on", "--ao-radius", str(radius)]
    with (directory / "run.log").open("wb") as stream:
        rc = subprocess.run(cmd + list(more), stdout=stream, stderr=subprocess.STDOUT).returncode
    if rc:
        raise SystemExit(f"{case} failed with {rc}: see run.log")
    print(case, flush=True)


def summary(run):
    stops = run["Checkpoints"]
    jobs = run["MeshJobs"]
    return dict(triangles=stops[0]["Triangles"], vertexBytes=stops[0]["VertexBytes"],
                peakBytes=run["peakBytes"], peakArena=run["peakArena"], workerMs=run["MeshWorkMs"]/jobs,
                temporaryKiB=run["MeshTemporaryBytes"]/jobs/1024, jobsPerSecond=run["PublishedPerSecond"],
                teleportMs=stops[3]["RecoveryMs"], returnMs=stops[4]["RecoveryMs"], coldMs=stops[0]["RecoveryMs"],
                editFirst=run["EditMs"][0], editNext=statistics.median(run["EditMs"][1:]), gpu=run["GpuMean"],
                p50=run["FlightP50"], p95=run["FlightP95"], p99=run["FlightP99"], maxFlight=run["FlightMax"],
                sourceCount=run["peakMasks"], sourceBytes=run["peakPayload"], sourceBuildMs=run["MaskBuildMs"],
                sourceBuilds=run["MaskBuilds"], workerPoolMax=run["WorkerPoolPeakBytes"])


def write_acceptance_csv(directory, cases):
    with (directory / "acceptance.csv").open("w", newline="", encoding="utf-8") as file:
        writer = None
        for case in cases:
            run = json.loads((directory / case / "result.json").read_bytes())
            radii = [stop["ActiveAoRadius"] for stop in run["Checkpoints"]]
            row = dict(case=case, world=run["World"], detail=run["detail"], vertical=run["vertical"],
                       requestedRadius=(run["Ao"] or {}).get("Radius", 0), minRadius=min(radii),
                       maxRadius=max(radii), p999=run["FlightP999"], over1667=run["FlightOver1667"],
                       flightFrames=run["FlightCount"], maxIncludingStart=run["FrameMax"],
                       peakActive=run["PeakActiveMeshBytes"], peakStaged=run["peakStagedBytes"],
                       peakResident=run["peakResidentBytes"], aoJobs=run["AoMeshJobs"],
                       radiusClamps=run["AoRadiusClamps"], aoFallbacks=run["AoFallbacks"],
                       geometryFallbacks=run["BudgetFallbacks"], **summary(run))
            if writer is None:
                writer = csv.DictWriter(file, fieldnames=row)
                writer.writeheader()
            writer.writerow(row)


def write_matrix(directory, repeats):
    maxima = {"peakBytes", "peakArena", "maxFlight", "sourceCount", "sourceBytes", "workerPoolMax"}
    with (directory / "matrix.csv").open("w", newline="", encoding="utf-8") as file:
        writer = None
        for world in ("alpine", "vertical"):
            for width in (1920, 3440):
                for mode in ("off", "integrated", "pilot"):
                    runs = [json.loads((directory / f"{world}-{width}-{mode}-{i}" / "result.json").read_bytes())
                            for i in range(1, repeats + 1)]
                    values = [summary(run) for run in runs]
                    row = dict(world=world, width=width, height=runs[0]["height"], mode=mode)
                    for key in values[0]:
                        reduce = max if key in maxima else statistics.median
                        row[key] = round(reduce(v[key] for v in values), 5)
                    if writer is None:
                        writer = csv.DictWriter(file, fieldnames=row)
                        writer.writeheader()
                    writer.writerow(row)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("output", type=Path)
    parser.add_argument("--repeats", type=int, default=2)
    suite = parser.add_mutually_exclusive_group()
    suite.add_argument("--controls", action="store_true")
    suite.add_argument("--acceptance", action="store_true", help="3440x1420, 2048/512, paired GPU flights")
    args = parser.parse_args()
    if args.repeats < 1:
        parser.error("--repeats must be at least one")
    if args.acceptance:
        cases = []
        flags = ("--volume-planner", "incremental", "--volume-publication", "full")
        for rep in range(1, args.repeats + 1):
            order = ("off", "integrated") if rep % 2 else ("integrated", "off")
            for world, large in (("alpine", (16, 3)), ("vertical", (7, 5))):
                for detail, vertical in ((3, 3), large):
                    for mode in order:
                        case = f"{world}-{detail}-{mode}-{rep}"
                        run(args.output, case, world, mode, 3440, 1420, detail, vertical, 48, *flags, lod=(2048, 512))
                        cases.append(case)
        for world in ("alpine", "vertical"):
            case = f"{world}-49"
            run(args.output, case, world, "integrated", 3440, 1420, 3, 3, 49, *flags, lod=(2048, 512))
            cases.append(case)
        write_acceptance_csv(args.output, cases)
        return
    if args.controls:
        for world in ("alpine", "vertical"):
            run(args.output, world+"-wider-zone", world, "integrated", 1920, 1080, 1, 2, 48)
            run(args.output, world+"-wider-detail", world, "integrated", 1920, 1080, 3, 3, 32)
        run(args.output, "zero-budget", "alpine", "integrated", 1920, 1080, 1, 2, 32, "--ao-masks", "0")
        run(args.output, "zero-strength", "alpine", "integrated", 1920, 1080, 1, 2, 32, "--ao-strength", "0")
        return
    for rep in range(1, args.repeats + 1):
        for world in ("alpine", "vertical"):
            for width, height, detail, vert, radius in ((1920, 1080, 1, 2, 32), (3440, 1420, 3, 3, 48)):
                order = ("off", "integrated", "pilot") if rep % 2 else ("pilot", "integrated", "off")
                for mode in order:
                    run(args.output, f"{world}-{width}-{mode}-{rep}", world, mode, width, height, detail, vert, radius)
    write_matrix(args.output, args.repeats)


if __name__ == "__main__":
    main()
