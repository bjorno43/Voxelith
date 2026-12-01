"""Write one row per edit from the four-world route summaries (arguments: route directory, CSV)."""

import csv
import json
import sys
from pathlib import Path
from statistics import median


def describe(events, reported):
    def times(phase):
        return [e["Ms"] for e in events if e["Phase"] == phase]

    def jobs(phase):
        return {
            (e["Level"], *(e["First"][axis] for axis in "XYZ")): (e["Ms"], e["Role"])
            for e in events if e["Phase"] == phase
        }

    queued, start, end = (jobs(p) for p in ("mesh-queued", "mesh-start", "mesh-end"))
    assert queued.keys() == start.keys() == end.keys()
    waits = [t - queued[key][0] for key, (t, role) in start.items()]
    own = [end[key][0] - t for key, (t, role) in start.items() if role == "own"]
    adjacent = [end[key][0] - t for key, (t, role) in start.items() if role == "neighbor"]
    mutation, palette, done = (min(times(p)) for p in ("mutation-start", "palette-start", "mutation-end"))
    up_start, up_end = min(times("upload-start")), max(times("upload-end"))
    published = max(times("published"))
    return dict(
        edit_to_present_ms=reported, pre_mutation_ms=mutation, remember_edit_ms=palette-mutation,
        section_write_ms=done-palette, mutation_to_queued_ms=min(times("mesh-queued"))-done,
        solver_ms=max(times("solve-end"))-min(times("solve-start")), worker_wait_median_ms=median(waits),
        own_mesh_ms=max(own), neighbor_mesh_max_ms=max(adjacent, default=0), mesh_jobs=len(waits),
        mesh_window_ms=max(times("mesh-end"))-min(times("mesh-queued")),
        last_mesh_to_upload_ms=up_start-max(times("mesh-end")), upload_window_ms=up_end-up_start,
        uploads_to_publication_ms=published-up_end, publication_to_present_ms=reported-published,
    )


def main(source, destination):
    rows = []
    for path in sorted(Path(source).glob("*.json")):
        run = json.loads(path.read_text(encoding="utf-8-sig"))
        for i, (events, total) in enumerate(zip(run["EditChainEvents"], run["EditToPresentMs"], strict=True)):
            rows.append(dict(run=path.stem, edit=i+1, **describe(events, total)))
    with open(destination, "w", newline="", encoding="utf-8") as output:
        writer = csv.DictWriter(output, fieldnames=rows[0].keys())
        writer.writeheader()
        writer.writerows(rows)


if __name__ == "__main__":
    main(*sys.argv[1:])
