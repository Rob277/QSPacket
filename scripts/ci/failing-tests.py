#!/usr/bin/env python3
"""Name the tests that failed, in a form a reader can see from GitHub.

The job log is private to the repository's admins, but a workflow error
annotation and the step summary are readable by anyone who can read the repo.
So when a test step fails, this script reads the TRX files it is given and
writes one annotation per failed test plus a short table into the step summary.

Usage: failing-tests.py TestResults/core.trx [TestResults/app.trx ...]

It never fails the step: the test step already did that.
"""

import os
import sys
import xml.etree.ElementTree as ET

MAX_MESSAGE = 220


def local(tag):
    """Strip the TRX namespace, which differs between runners and SDKs."""
    return tag.rsplit("}", 1)[-1]


def text_of(node, path):
    if node is None:
        return ""
    for child in node:
        if local(child.tag) == path:
            return (child.text or "").strip()
    return ""


def first_line(message):
    line = " ".join(message.split())
    if len(line) > MAX_MESSAGE:
        line = line[: MAX_MESSAGE - 3] + "..."
    return line


def failures(path):
    """Every failed test in one TRX file, as (name, message) pairs."""
    try:
        tree = ET.parse(path)
    except (ET.ParseError, OSError) as error:
        print("could not read %s: %s" % (path, error))
        return []

    found = []
    for result in tree.getroot().iter():
        if local(result.tag) != "UnitTestResult":
            continue
        if (result.get("outcome") or "").lower() != "failed":
            continue

        name = result.get("testName") or "(unnamed test)"
        message = ""
        for child in result:
            if local(child.tag) != "Output":
                continue
            for part in child:
                if local(part.tag) == "ErrorInfo":
                    message = text_of(part, "Message")
        found.append((name, first_line(message)))
    return found


def main(argv):
    files = argv[1:]
    if not files:
        print("no TRX file given")
        return 0

    rows = []
    for path in files:
        if not os.path.exists(path):
            print("not found: %s" % path)
            continue
        for name, message in failures(path):
            rows.append((os.path.basename(path), name, message))

    if not rows:
        print("no failed test found in %d file(s)" % len(files))
        return 0

    for _, name, message in rows:
        # The annotation is what a reader can fetch without admin rights.
        print("::error title=Test failed::%s :: %s" % (name, message))

    summary = os.environ.get("GITHUB_STEP_SUMMARY")
    if summary:
        with open(summary, "a", encoding="utf-8") as out:
            out.write("### Failed tests\n\n")
            out.write("| Test | Message |\n| --- | --- |\n")
            for _, name, message in rows:
                safe = message.replace("|", "\\|")
                out.write("| `%s` | %s |\n" % (name, safe))
            out.write("\n")

    print("%d failed test(s) named" % len(rows))
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
