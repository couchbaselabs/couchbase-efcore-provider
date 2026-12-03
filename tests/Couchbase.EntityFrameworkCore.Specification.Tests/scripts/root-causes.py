#!/usr/bin/env python3
"""Group a spec-suite run's failures by root cause.

Reads the TRX files in one or more result directories (for example one per CI shard) and matches
each failed test's error message, and optionally its stack trace, against scripts/root-causes.tsv.
Prints the pass rate, the count and ticket for each known cause, the failures whose cause has no
ticket yet, the pass rate of the tests no known cause stopped, and the most common failures that
match no cause (candidates for new rows), each with the first provider or EF Core frame of its
stack.

Usage: root-causes.py --results DIR [DIR...] [--causes FILE] [--top N]
"""
import argparse
import collections
import os
import re

from trx import read_trx_errors

DEFAULT_CAUSES = os.path.join(os.path.dirname(os.path.abspath(__file__)), "root-causes.tsv")


def read_causes(path):
    causes = []
    with open(path) as f:
        for line in f:
            line = line.rstrip("\n")
            if not line or line.startswith("#"):
                continue
            # id, message regex, description, then three optional columns: the Jira ticket for the
            # fix, a regex that the stack trace must also match, and a file in causes/ that lists
            # the tests the cause fails (one per line, as measured with a prototype of the fix).
            cause_id, pattern, description, *rest = line.split("\t")
            ticket = rest[0] if rest else ""
            stack = re.compile(rest[1]) if len(rest) > 1 and rest[1] else None
            tests = None
            if len(rest) > 2 and rest[2]:
                with open(os.path.join(os.path.dirname(os.path.abspath(path)), "causes", rest[2])) as t:
                    tests = {name.strip() for name in t if name.strip() and not name.startswith("#")}
            causes.append(Cause(cause_id, re.compile(pattern), description, ticket, stack, tests))
    return causes


class Cause:
    def __init__(self, cause_id, pattern, description, ticket, stack, tests):
        self.id, self.pattern, self.description = cause_id, pattern, description
        self.ticket, self.stack, self.tests = ticket, stack, tests

    def matches(self, name, message, stack):
        return (bool(self.pattern.search(message))
                and (self.stack is None or bool(self.stack.search(stack)))
                and (self.tests is None or name in self.tests))


def read_results(dirs):
    """Return (name, outcome, message, stack) once for each test name, as compare-baseline.py
    counts them."""
    results = {}
    for results_dir in dirs:
        for name, outcome, message, stack in read_trx_errors(results_dir):
            results[name] = (name, outcome, message, stack)
    return results.values()


# The first frame in provider, EF Core runtime or SDK code; failures with the same message but a
# different frame usually have different causes.
FRAME = re.compile(r"^\s*at ((?:Couchbase\.EntityFrameworkCore\.(?!SpecificationTests)|"
                   r"Microsoft\.EntityFrameworkCore\.(?:Query|Storage|Update|ChangeTracking|Metadata|"
                   r"Infrastructure|Internal)\.|Couchbase\.(?!EntityFrameworkCore))[^(]*)", re.M)


def first_frame(stack):
    match = FRAME.search(stack)
    if match:
        return match.group(1)[:120]
    match = re.search(r"^\s*at ([^(]*)", stack, re.M)
    return ("test: " + match.group(1)[:110]) if match else "?"


def normalize(message):
    """First line of a message, with names and numbers masked so similar messages group."""
    line = message.strip().split("\n")[0]
    line = re.sub(r"'[^']*'", "'…'", line)
    line = re.sub(r'"[^"]*"', '"…"', line)
    line = re.sub(r"\d+", "N", line)
    return line[:160]


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--results", required=True, nargs="+")
    parser.add_argument("--causes", default=DEFAULT_CAUSES)
    parser.add_argument("--top", type=int, default=25)
    args = parser.parse_args()

    causes = read_causes(args.causes)
    outcomes = collections.Counter()
    by_cause = collections.Counter()
    unmatched = collections.Counter()
    for name, outcome, message, stack in read_results(args.results):
        outcomes[outcome] += 1
        if outcome != "Failed":
            continue
        cause = next((c for c in causes if c.matches(name, message, stack)), None)
        if cause:
            by_cause[cause.id] += 1
        else:
            unmatched[(normalize(message), first_frame(stack))] += 1

    passed, failed = outcomes["Passed"], outcomes["Failed"]
    total = sum(outcomes.values())
    blocked = sum(by_cause.values())
    other = failed - blocked
    print(f"Tests: {total}  passed {passed} ({passed / max(1, total):.1%})  failed {failed}  "
          f"not run {total - passed - failed}")
    print(f"Failures with a known cause: {blocked}; other failures: {other}")
    print(f"Pass rate without the known causes: {passed / max(1, passed + other):.1%}")

    print("\nKnown causes:")
    for cause in causes:
        if by_cause[cause.id]:
            print(f"  {by_cause[cause.id]:6d}  {cause.id:24s} {cause.ticket or '-':9s} {cause.description}")
    no_ticket = sum(by_cause[c.id] for c in causes if not c.ticket)
    print(f"Failures whose cause has no ticket: {no_ticket}")

    print(f"\nMost common other failures (top {args.top} of {len(unmatched)} distinct messages):")
    for (message, frame), count in unmatched.most_common(args.top):
        print(f"  {count:6d}  {message}\n          at {frame}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
