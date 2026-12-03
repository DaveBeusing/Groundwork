"""Validate complete paired runs and pool nearest-rank quantiles; Python standard library only."""

import argparse
import csv
import json
import math
from collections import defaultdict
from pathlib import Path


def quantile(values, fraction):
    ordered = sorted(values)
    return ordered[math.ceil(len(ordered) * fraction) - 1]


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("root", type=Path)
    parser.add_argument("--pairs", type=int, default=5)
    args = parser.parse_args()
    if args.pairs < 1:
        parser.error("--pairs must be positive")
    pooled = defaultdict(list)
    outputs = defaultdict(set)
    pair_rows = []
    fixtures = None
    counts = None
    durations = ["total_ms", "process_cpu_ms", "brick_ms", "plan_ms", "mesh_ms", "queue_wait_ms"]
    summed = durations + ["skipped_mesh_bricks", "brick_count", "charged_brick_bytes", "plan_bytes", "returned_mesh_bytes", "allocated_bytes"]
    memory = ["working_set_bytes", "private_bytes"]
    invariants = {}
    for pair in range(1, args.pairs + 1):
        pair_stats = {}
        for variant in ("master", "candidate"):
            run = args.root / f"pair-{pair}-{variant}"
            environment = json.loads((run / "environment.json").read_text(encoding="utf-8-sig"))
            run_counts = (environment["iterations"], environment["warmup"])
            if counts is None:
                counts = run_counts
            if counts != run_counts or counts[0] < 1 or counts[1] < 0:
                raise ValueError(f"Unequal or invalid iteration/warmup counts: {run}")
            if fixtures is None:
                fixtures = environment["Fixtures"]
            if fixtures != environment["Fixtures"]:
                raise ValueError(f"Fixture inputs differ: {run}")
            names = {fixture["Name"] for fixture in fixtures}
            if len(names) != len(fixtures) or not names:
                raise ValueError(f"Duplicate or missing fixture names: {run}")
            with (run / "samples.csv").open(encoding="utf-8-sig", newline="") as handle:
                rows = list(csv.DictReader(handle))
            keys = {(int(row["iteration"]), row["fixture"]) for row in rows}
            expected = {(iteration, name) for iteration in range(-environment["warmup"], environment["iterations"]) for name in names}
            if keys != expected or len(rows) != len(expected):
                raise ValueError(f"Incomplete or duplicate samples: {run}")
            iterations = defaultdict(list)
            for row in rows:
                sample = {key: float(row[key]) for key in summed + memory}
                if any(not math.isfinite(value) or value < 0 for value in sample.values()):
                    raise ValueError(f"Non-finite or negative observation: {run}")
                if row["warmup"] != ("1" if int(row["iteration"]) < 0 else "0"):
                    raise ValueError(f"Invalid warmup marker: {run}")
                outputs[row["fixture"]].add(row["output_sha256"])
                invariant = tuple(row[key] for key in ("seed", "generator", "skipped_mesh_bricks", "brick_count", "charged_brick_bytes", "plan_bytes", "returned_mesh_bytes"))
                previous = invariants.setdefault(row["fixture"], invariant)
                if previous != invariant:
                    raise ValueError(f"Changed geometry/resource counts: {run}, {row['fixture']}")
                if int(row["iteration"]) < 0:
                    continue
                pooled[variant, row["fixture"]].append(sample)
                iterations[int(row["iteration"])].append(sample)
            cohort = []
            for samples in iterations.values():
                aggregate = {key: sum(sample[key] for sample in samples) for key in summed}
                aggregate.update({key: max(sample[key] for sample in samples) for key in memory})
                pooled[variant, "all-cold-cohort"].append(aggregate)
                cohort.append(aggregate)
            pair_stats[variant] = {key: quantile([sample[key] for sample in cohort], 0.95) for key in durations}
        for metric in durations:
            baseline, candidate = pair_stats["master"][metric], pair_stats["candidate"][metric]
            delta = 100 * (candidate / baseline - 1) if baseline else (0 if candidate == 0 else None)
            pair_rows.append([pair, metric, baseline, candidate, delta])
    if any(len(hashes) != 1 for hashes in outputs.values()):
        raise ValueError("Canonical density/material/plan/geometry output hashes differ")
    with (args.root / "comparison.csv").open("w", encoding="utf-8", newline="") as handle:
        writer = csv.writer(handle)
        writer.writerow(["variant", "fixture", "n", "metric", "p50", "p95", "p99", "max"])
        for (variant, fixture), samples in sorted(pooled.items()):
            for metric in summed + memory:
                values = [sample[metric] for sample in samples]
                writer.writerow([variant, fixture, len(samples), metric, *(quantile(values, q) for q in (0.50, 0.95, 0.99)), max(values)])
    with (args.root / "paired-p95.csv").open("w", encoding="utf-8", newline="") as handle:
        writer = csv.writer(handle)
        writer.writerow(["pair", "metric", "master_p95", "candidate_p95", "candidate_delta_percent"])
        writer.writerows(pair_rows)
    print(f"PASSED: {args.pairs} complete pairs, {len(fixtures)} fixtures, matching output hashes and resource counts.")


if __name__ == "__main__":
    main()
