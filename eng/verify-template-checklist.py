"""Check the generated starter's deployment table without contacting Service Bus."""
import json
from pathlib import Path
import re
import sys


def verify(project, readme):
    topology = (project / "StarterTopology.cs").read_text()
    names = dict(re.findall(r'const\s+string\s+(\w+)\s*=\s*"([^"]+)"', topology))
    trigger = (project / "StarterInputFunction.cs").read_text()
    config = (project / "MiniBusConfiguration.cs").read_text()
    settings = json.loads((project / "local.settings.json").read_text())["Values"]

    # Resolve each binding independently so changing just one reference fails.
    def binding(source, pattern):
        match = re.search(pattern + r"\s*StarterTopology\.(\w+)", source)
        if not match or match[1] not in names:
            raise ValueError(f"Cannot resolve starter binding for {pattern}")
        return names[match[1]]

    queue = binding(trigger, r"ServiceBusTrigger\s*\(")
    connection = binding(trigger, r"Connection\s*=")
    if binding(config, r"MapCommand<SubmitOrder>\s*\(") != queue:
        raise ValueError("SubmitOrder retry route differs from the trigger queue")
    if binding(config, r"configuration\s*\[") != connection or connection not in settings:
        raise ValueError("Trigger, client and local settings must agree on the connection")
    topic = binding(config, r"MapEvent<OrderSubmitted>\s*\(")

    checklist = readme.partition("## Service Bus deployment checklist")[2].split("\n## ")[0]
    rows = [[cell.strip() for cell in line.split("|")[1:-1]]
            for line in checklist.splitlines() if line.startswith("|")]
    for resource, name, access in [
        ("Connection setting", connection, "Read"),
        ("Input queue", queue, "Listen and Send"),
        ("Event topic", topic, "Send"),
    ]:
        matches = [row for row in rows if row and row[0] == resource]
        if len(matches) != 1 or matches[0][1:3] != [f"`{name}`", access]:
            raise ValueError(f"{resource} checklist mismatch: expected {name} ({access}), found {matches}")

    walkthrough = ("https://github.com/kipurane/MiniBus/blob/main/samples/"
                   "MiniBus.Samples.Billing.FunctionApp/README.md#service-bus-deployment-review")
    if f"]({walkthrough})" not in checklist:
        raise ValueError("Missing Billing and Inventory deployment walkthrough link")
    sample = Path(__file__).resolve().parents[1] / "samples/MiniBus.Samples.Billing.FunctionApp/README.md"
    if "### Service Bus deployment review" not in sample.read_text().splitlines():
        raise ValueError("Missing deployment walkthrough heading")
    if "Each downstream team owns its subscription and filters" not in checklist:
        raise ValueError("Missing downstream subscription ownership")


if __name__ == "__main__":
    root = Path(sys.argv[1])
    try:
        readme = (root / "README.md").read_text()
        verify(root, readme)

        # Leave the correct topic in the prose to catch a loose substring check.
        stale = re.sub(r"(?m)^(\| Event topic \| )`[^`]+`", r"\1`wrong-topic`", readme)
        try:
            verify(root, stale)
        except ValueError as error:
            if "Event topic checklist mismatch" not in str(error):
                raise
        else:
            raise ValueError("Verifier accepted a stale event topic")
    except ValueError as error:
        sys.exit(str(error))
    print("Generated Service Bus deployment checklist matches starter bindings.")
