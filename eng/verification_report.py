"""Opt-in JSON evidence for one verification command per process."""

import json
import os
import sys
import tempfile
import time
import uuid
from contextlib import contextmanager
from pathlib import Path


def elapsed(start):
    return round(time.monotonic() - start, 6)


def cancelled(error):
    return isinstance(error, KeyboardInterrupt) or isinstance(error, SystemExit) and error.code in (130, 143)


@contextmanager
def temporary_workspace(prefix):
    workspace = tempfile.TemporaryDirectory(prefix=prefix)
    try:
        yield workspace.name
    finally:
        failed = sys.exc_info()[0] is not None
        try:
            workspace.cleanup()
        except OSError:
            print("Verification workspace cleanup failed.", file=sys.stderr)
            if not failed:
                raise


def atomic_write(path, data):
    path.parent.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(dir=path.parent) as directory:
        temp = Path(directory) / "report.json"
        temp.write_text(json.dumps(data, indent=2) + "\n", encoding="utf-8")
        temp.replace(path)


class RunSummary:
    """Collect only reports written in this invocation's private directory."""

    def __init__(self, base, mode, names):
        self.base = Path(base).absolute() if base else None
        self.mode = mode
        self.start = time.monotonic()
        self.stages = {name: dict(name=name, outcome="not_started", durationSeconds=0) for name in names}
        if self.base:
            self.base.parent.mkdir(parents=True, exist_ok=True)
            self.directory = Path(tempfile.mkdtemp(prefix="run-", dir=self.base.parent))
            print("Verification reports:", self.directory, flush=True)
            self.publish("running")

    def publish(self, outcome, reason=None):
        data = dict(schemaVersion=2, runId=self.directory.name, command=self.mode,
                    outcome=outcome, reason=reason, durationSeconds=elapsed(self.start),
                    stages=list(self.stages.values()))
        atomic_write(self.directory / "summary.json", data)
        if len(self.stages) == 1:
            stage = next(iter(self.stages.values()))
            if "report" in stage:
                data = dict(stage["report"], runId=self.directory.name)
        atomic_write(self.base, data)

    @contextmanager
    def stage(self, name):
        if not self.base:
            yield None
            return
        path = self.directory / (name + ".json")
        entry = self.stages[name]
        entry["outcome"] = "running"
        self.publish("running")
        start = time.monotonic()
        try:
            yield path
        finally:
            error = sys.exc_info()[1]
            entry["durationSeconds"] = elapsed(start)
            reason = None
            if error is not None:
                reason = "Cancelled" if cancelled(error) else "Stage failed"
            try:
                data = json.loads(path.read_text(encoding="utf-8"))
                if not isinstance(data, dict) or data.get("schemaVersion") != 1:
                    raise ValueError()
                entry["report"] = data
            except (OSError, ValueError):
                reason = reason or "Stage report missing or unreadable"
            entry.update(outcome="failed" if reason else "passed", reason=reason)
            complete = all(row["outcome"] == "passed" for row in self.stages.values())
            try:
                outcome = "passed" if complete else "running"
                self.publish("failed" if reason else outcome, reason)
            except OSError:
                print("Could not publish verification summary.", file=sys.stderr)
                if error is None:
                    raise SystemExit(1) from None
            if reason and error is None:
                raise SystemExit(reason)


class Report:
    path = None

    @contextmanager
    def run(self, command, planned=(), target=None):
        if target is None:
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
            data = dict(schemaVersion=1, runId=uuid.uuid4().hex, command=command, outcome=outcome, reason=reason,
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
        atomic_write(self.path, data)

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
