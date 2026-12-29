"""Compare a reviewed deployment stack snapshot before asking Azure to remove it."""

import argparse
import json
from pathlib import Path
import subprocess


def cleanup(subscription, group, snapshot):
    root = f"/subscriptions/{subscription}/resourceGroups/{group}/providers/".lower()
    stack = root + "microsoft.resources/deploymentstacks/minibus"

    def inventory(record):
        ids = {item["id"].lower() for item in record["resources"]}
        if (record["id"].lower() != stack or not ids or
                any(not item.startswith(root) for item in ids)):
            raise ValueError("Expected a nonempty MiniBus stack confined to the selected group")
        return ids

    expected = inventory(snapshot)
    print("Review all managed parents, their children and stored data.")
    if input(f"Type {group} only if all are exclusively owned by this deployment: ") != group:
        raise ValueError("Exclusive ownership was not confirmed")
    target = ["--subscription", subscription, "--resource-group", group, "--name", "minibus"]
    live = subprocess.check_output(["az", "stack", "group", "show", *target, "-o", "json"])
    if inventory(json.loads(live)) != expected:
        raise ValueError("Managed resources changed. Review ownership before removal.")
    subprocess.run(["az", "stack", "group", "delete", *target,
                    "--action-on-unmanage", "deleteResources"], check=True)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("subscription")
    parser.add_argument("group")
    parser.add_argument("snapshot", type=Path)
    args = parser.parse_args()
    cleanup(args.subscription, args.group, json.loads(args.snapshot.read_text()))
