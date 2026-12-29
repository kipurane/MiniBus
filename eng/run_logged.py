"""Run a repository check, save its output and print a tail with the original exit status."""

import argparse
from collections import deque
import os
from pathlib import Path
import sys

from verification_process import contain_windows_tree
from verify import run_stage


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("log", type=Path, help="New local log file")
    parser.add_argument("command", nargs=argparse.REMAINDER)
    args = parser.parse_args()
    if not args.command:
        parser.error("Provide a command and its arguments")
    contain_windows_tree()
    with open(args.log, "x+b", opener=lambda path, flags: os.open(path, flags, 0o600)) as log:
        try:
            run_stage(args.command, os.environ.copy(), log=log)
        finally:
            # Printing a summary must never mask a failed verification.
            try:
                log.seek(0)
                sys.stdout.buffer.writelines(deque(log, maxlen=20))
                sys.stdout.buffer.flush()
            except OSError as error:
                print(f"Could not display log tail: {error}", file=sys.stderr)


if __name__ == "__main__":
    try:
        main()
    except OSError as error:
        sys.exit(f"Could not run logged check: {error}")
    except KeyboardInterrupt:
        sys.exit(130)
