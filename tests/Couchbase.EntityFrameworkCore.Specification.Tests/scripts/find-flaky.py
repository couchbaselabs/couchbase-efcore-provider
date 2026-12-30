#!/usr/bin/env python3
"""Find spec tests that passed in one run and failed in another, and add them to flaky.txt.

Give each run as one directory: the downloaded artifacts of a CI run (every spec-results directory
under it is read, so both shards count as one run) or the output directory of run-suites.sh. Use
runs of the same code, for example consecutive nightly runs of main: a test that a code change
fixed or broke also changes outcome, but it is not flaky.

With --update, the tests are added to flaky.txt and removed from known-failures.txt. Without it,
they are only listed.

It also lists the flaky.txt entries whose outcome did not change: those that passed in every run
where they ran (perhaps no longer flaky) and those that failed in every run where they ran (perhaps
a real failure). An entry that did not run is in neither list. With --update, an entry that ran in
at least --min-runs runs (default 7, for example the last seven nightlies) with the same outcome
each time leaves flaky.txt: one that always passed is removed, and one that always failed moves to
known-failures.txt. Entries with fewer runs are only listed. Both lists must exist.

Usage: find-flaky.py --runs DIR DIR [DIR...] [--baseline FILE] [--flaky FILE] [--min-runs N] [--update]
"""
import argparse
import os
import sys

from testlists import (DEFAULT_BASELINE, DEFAULT_FLAKY, read_baseline, read_flaky, read_results,
                       write_baseline, write_flaky)


def result_dirs(run_dir):
    dirs = [root for root, _, files in os.walk(run_dir) if any(f.endswith(".trx") for f in files)]
    if not dirs:
        sys.exit(f"No TRX files under {run_dir}")
    return dirs


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--runs", required=True, nargs="+")
    parser.add_argument("--baseline", default=DEFAULT_BASELINE)
    parser.add_argument("--flaky", default=DEFAULT_FLAKY)
    parser.add_argument("--min-runs", type=int, default=7)
    parser.add_argument("--update", action="store_true")
    args = parser.parse_args()
    if len(args.runs) < 2:
        sys.exit("Give at least two runs.")

    # Read the lists first, so that a wrong path stops before anything is written.
    flaky = read_flaky(args.flaky)
    known, known_aborted = read_baseline(args.baseline)
    passed, failed = set(), set()
    runs_of = {}  # flaky entry -> number of runs in which it passed or failed
    for run_dir in args.runs:
        run_passed, run_failed, _, _ = read_results(result_dirs(run_dir))
        passed |= run_passed
        failed |= run_failed
        for name in flaky & (run_passed | run_failed):
            runs_of[name] = runs_of.get(name, 0) + 1

    found = (passed & failed) - flaky
    print(f"{len(args.runs)} runs: {len(passed & failed)} tests both passed and failed; "
          f"{len(found)} are not in {os.path.basename(args.flaky)} yet")
    for name in sorted(found):
        print(f"  {name}")

    always_passed = flaky & (passed - failed)
    always_failed = flaky & (failed - passed)
    for title, items in ((f"In {os.path.basename(args.flaky)} but passed in every run where they ran",
                          always_passed),
                         (f"In {os.path.basename(args.flaky)} but failed in every run where they ran",
                          always_failed)):
        if items:
            print(f"\n{title} ({len(items)}):")
            for name in sorted(items):
                enough = "" if runs_of[name] >= args.min_runs else f"; fewer than {args.min_runs}, kept"
                print(f"  {name} ({runs_of[name]} runs{enough})")

    settled_passed = {n for n in always_passed if runs_of[n] >= args.min_runs}
    settled_failed = {n for n in always_failed if runs_of[n] >= args.min_runs}
    if args.update and (found or settled_passed or settled_failed):
        write_flaky(args.flaky, (flaky | found) - settled_passed - settled_failed)
        write_baseline(args.baseline, (known - found) | settled_failed, known_aborted)
        print(f"\nAdded {len(found)} to {args.flaky}; removed {len(known & found)} from {args.baseline}")
        print(f"Removed {len(settled_passed)} that always passed; moved {len(settled_failed)} that always "
              f"failed to {args.baseline}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
