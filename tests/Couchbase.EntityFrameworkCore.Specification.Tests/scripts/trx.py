"""Read test results from the TRX files of a spec-suite run.

Shared, through testlists.py, by compare-baseline.py and find-flaky.py, and by root-causes.py, so
that all three count the same tests. run-suites.sh writes the TRX files directly into its output
directory, so only that directory is searched, not its subdirectories; find-flaky.py finds the
result directories under a downloaded CI run itself.
"""
import glob
import os
import xml.etree.ElementTree as ET

NS = {"t": "http://microsoft.com/schemas/VisualStudio/TeamTest/2010"}


def read_trx(results_dir):
    """Yield (test name, outcome, error message) for each result in the directory's TRX files."""
    for name, outcome, message, _ in read_trx_errors(results_dir):
        yield name, outcome, message


def read_trx_errors(results_dir):
    """Yield (test name, outcome, error message, stack trace) for each result in the directory's
    TRX files."""
    for path in sorted(glob.glob(os.path.join(results_dir, "*.trx"))):
        try:
            root = ET.parse(path).getroot()
        except ET.ParseError:
            continue
        for result in root.iterfind(".//t:UnitTestResult", NS):
            yield (result.get("testName"), result.get("outcome"),
                   _text(result, "t:Output/t:ErrorInfo/t:Message"),
                   _text(result, "t:Output/t:ErrorInfo/t:StackTrace"))


def _text(result, path):
    element = result.find(path, NS)
    return (element.text or "") if element is not None else ""
