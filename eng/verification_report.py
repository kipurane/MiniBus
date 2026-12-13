"""Opt-in JSON evidence for one verification command per process."""

import json
import os
import sys
import tempfile
import time
from contextlib import contextmanager
from pathlib import Path


def elapsed(start):
    return round(time.monotonic() - start, 6)


def cancelled(error):
    return isinstance(error, KeyboardInterrupt) or isinstance(error, SystemExit) and error.code in (130, 143)


class Report:
    path = None

    @contextmanager
    def run(self, command, planned=()):
        target = os.environ.get("MINIBUS_VERIFICATION_REPORT")
        if not target:
            yield
            return
        self.path = Path(target).absolute()
        start = time.monotonic()
        self.suites = {}
        self.cleanup = {"outcome": "not_required", "durationSeconds": 0}
        for name in planned:
            self.record(name, "blocked", "Earlier prerequisite or check did not complete")
        error = None
        try:
            yield
        except BaseException as exc:
            error = exc
            raise
        finally:
            outcomes = {s["outcome"] for s in self.suites.values()}
            outcome, reason = "passed", None
            if cancelled(error):
                outcome, reason = "failed", "Cancelled"
            elif "failed" in outcomes:
                outcome, reason = "failed", "Verification check failed"
            elif self.cleanup["outcome"] == "failed":
                outcome, reason = "failed", "Cleanup failed"
            elif "blocked" in outcomes:
                outcome, reason = "blocked", "Prerequisites unavailable"
            elif error:
                outcome, reason = "failed", "Command failed"
            data = dict(schemaVersion=1, command=command, outcome=outcome, reason=reason,
                        durationSeconds=elapsed(start), suites=list(self.suites.values()), cleanup=self.cleanup)
            try:
                self.write(data)
            except OSError:
                print("Could not write verification report.", file=sys.stderr)
                if error is None:
                    raise SystemExit(1) from None
            finally:
                self.path = None

    def write(self, data):
        self.path.parent.mkdir(parents=True, exist_ok=True)
        with tempfile.TemporaryDirectory(dir=self.path.parent) as directory:
            temp = Path(directory) / "report.json"
            temp.write_text(json.dumps(data, indent=2) + "\n", encoding="utf-8")
            temp.replace(self.path)

    def record(self, name, outcome, reason=None, duration=0, counts=None):
        # Only pass repository-defined labels and reasons, never exception or TRX text.
        if self.path:
            unit = "check" if counts is None else "test"
            if counts is None:
                counts = {key: int(key == outcome) for key in ("passed", "failed", "skipped")}
            self.suites[name] = dict(name=name, outcome=outcome, reason=reason,
                                     durationSeconds=duration, unit=unit, counts=counts)

    @contextmanager
    def stage(self, name, failure="failed", reason="Check failed"):
        if not self.path:
            yield
            return
        start = time.monotonic()
        try:
            yield
        except BaseException as error:
            self.record(name, failure, "Cancelled" if cancelled(error) else reason, elapsed(start))
            raise
        else:
            self.record(name, "passed", duration=elapsed(start))

    @contextmanager
    def teardown(self):
        if not self.path:
            yield
            return
        start = time.monotonic()
        try:
            yield
        except BaseException:
            self.cleanup = dict(outcome="failed", reason="Teardown incomplete", durationSeconds=elapsed(start))
            raise
        else:
            self.cleanup = dict(outcome="passed", durationSeconds=elapsed(start))


report = Report()


if __name__ == "__main__":
    # Called only if the shell entry point exits before handing off to Python.
    command = "solution" if "--solution" in sys.argv else "integration"
    with report.run("preflight" if "--preflight" in sys.argv else command):
        report.record("Runtime", "blocked", "Check runtime, Compose and required commands")
