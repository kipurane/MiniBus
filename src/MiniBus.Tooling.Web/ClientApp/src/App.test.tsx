import { act, cleanup, fireEvent, render, screen, within } from "@testing-library/react";
import { afterEach, beforeEach, expect, it, vi } from "vitest";
import { App } from "./App";

const requests: ((response: Response) => void)[] = [];

beforeEach(() => {
  history.replaceState(null, "", "/");
  localStorage.clear();
  vi.stubGlobal("fetch", vi.fn(() => new Promise<Response>(resolve => requests.push(resolve))));
  render(<App />);
});

afterEach(() => {
  cleanup();
  vi.useRealTimers();
  requests.length = 0;
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
});

async function respond(index: number, data: unknown, status = 200) {
  await act(async () => requests[index](Response.json(data, {
    status, headers: status >= 400 ? { "content-type": "application/problem+json" } : {}
  })));
}

function click(name: string) {
  fireEvent.click(screen.getByText(name));
}

function search(query: string) {
  fireEvent.change(screen.getByLabelText("Correlation id"), { target: { value: query } });
  fireEvent.click(screen.getByRole("button", { name: "Timeline" }));
}

function timeline(title: string) {
  return { sources: [], fragments: [{ title, kind: "sent", timestamp: "now", source: "SQL" }] };
}

function inbox(endpointName: string) {
  return { endpointName, messageId: "shared", processedUtc: "now" };
}

it("clears rows and selection before the next list loads", async () => {
  await respond(0, [inbox("Billing")]);
  click("Billing");
  expect(screen.getByText(/processedUtc/)).toBeTruthy();
  click("outbox");
  expect(screen.queryByText(/Billing/)).toBeNull();
});

it("ignores late rows and errors even after returning to inbox", async () => {
  click("outbox");
  click("inbox");
  expect(fetch).toHaveBeenNthCalledWith(2, "/api/tooling/outbox", { signal: expect.any(AbortSignal) });
  await respond(2, [inbox("Current")]);
  await respond(1, { detail: "obsolete" }, 500);
  await respond(0, [inbox("Old")]);
  expect(screen.getByText("Current")).toBeTruthy();
  expect(screen.queryByText("obsolete")).toBeNull();
});

it("keeps the newest timeline across competing and repeated searches", async () => {
  search("one");
  search("two");
  search("two");
  expect(fetch).toHaveBeenNthCalledWith(4, "/api/tooling/timeline/correlation/two", { signal: expect.any(AbortSignal) });
  await respond(3, timeline("Current"));
  await respond(2, timeline("Old"));
  await respond(1, { detail: "obsolete" }, 500);
  expect(screen.getByText("Current")).toBeTruthy();
  expect(screen.queryByText("obsolete")).toBeNull();
  search("three");
  expect(screen.queryByText("Current")).toBeNull();
});

it("keeps current errors independent and rejects late timeline success", async () => {
  await respond(0, { detail: "list failed" }, 500);
  search("one");
  search("two");
  await respond(2, { detail: "search failed" }, 500);
  await respond(1, timeline("Old"));
  expect(screen.queryByText("Old")).toBeNull();
  expect(screen.getByText("list failed")).toBeTruthy();
  click("sagas");
  expect(screen.queryByText("list failed")).toBeNull();
  expect(screen.getByText("search failed")).toBeTruthy();
  search("three");
  expect(screen.queryByText("search failed")).toBeNull();
});

it("uses distinct keys and details for one message at two endpoints", async () => {
  const errors = vi.spyOn(console, "error");
  await respond(0, [inbox("Billing"), inbox("Inventory")]);
  for (const endpoint of ["Billing", "Inventory"]) {
    click(endpoint);
    expect(screen.getByText(/processedUtc/).textContent).toContain(endpoint);
  }
  expect(errors).not.toHaveBeenCalled();
});

function change(label: string, value: string) {
  fireEvent.change(screen.getByLabelText(label), { target: { value } });
}

function investigation(messages: ReturnType<typeof letter>[]) {
  const groups = messages.length ? [{ count: messages.length, messageType: "Order", reason: "Other",
    enqueuedByHourUtc: { "2026-01-01T09:00:00Z": messages.length }, missingEnqueueCount: 0,
    samples: messages.slice(0, 3).map(({ sequenceNumber }) => ({ sequenceNumber })) }] : [];
  return { messages, entity: "billing", topic: null, limit: 20, observedUtc: "2026-01-01T10:00:00Z", groups, depth: null };
}

it("separates sampled failure hours and trace links from measured zero depth", async () => {
  change("Queue name", "billing");
  click("Peek");
  const traceId = "a".repeat(32);
  const traceLink = `https://viewer.test/${traceId}`;
  await respond(1, {
    ...investigation([letter("one", null), letter("two", null)]),
    depth: { count: 0, observedUtc: "2026-01-01T10:00:01Z" },
    groups: [{ count: 2, messageType: null, reason: "ProcessingFailed",
      enqueuedByHourUtc: { "2026-01-01T09:00:00Z": 1 }, missingEnqueueCount: 1,
      samples: [{ sequenceNumber: "9223372036854775807", deliveryCount: 4, traceId, traceLink }] }]
  });
  expect(screen.getByText(/DLQ depth · 0 .*10:00:01 UTC/)).toBeTruthy();
  const summary = screen.getByText(/Unknown contract · Processing Failed/);
  expect(summary.textContent).toBe("2 Unknown contract · Processing Failed");
  expect(screen.getByText(/Sample size: 2/)).toBeTruthy();
  fireEvent.click(summary);
  expect(screen.getByText("2026-01-01 09:00 · 1")).toBeTruthy();
  expect(screen.getByText("Unknown time · 1")).toBeTruthy();
  expect(screen.getByText(/9223372036854775807 · Deliveries 4/)).toBeTruthy();
  expect(screen.getByRole("link", { name: traceId }).getAttribute("href")).toBe(traceLink);
  change("Limit", "1");
  expect(screen.queryByText("Failure groups")).toBeNull();
});

function letter(messageId: string, correlationId: string | null) {
  return { messageId, correlationId, enqueuedUtc: "now", messageIdentity: "Order",
    sequenceNumber: messageId, body: "private" };
}

it("peeks explicitly and highlights only exact nonempty matches beside SQL history", async () => {
  search("Order1");
  await respond(1, timeline("Sent"));
  change("Queue name", "billing");
  expect(requests).toHaveLength(2);
  click("Peek");
  expect(fetch).toHaveBeenLastCalledWith("/api/tooling/dead-letters?queue=billing&limit=20&groups=true", { signal: expect.any(AbortSignal) });
  await respond(2, investigation([letter("one", "Order1"), letter("two", "order1"), letter("three", null)]));
  expect(screen.getByText("Correlation match").closest("article")?.textContent).toContain("one");
  expect(screen.getByText(/Sample size: 3/)).toBeTruthy();
  expect(screen.queryByText(/private/)).toBeNull();
  expect(screen.queryByRole("button", { name: /retry|resubmit|replay|settle|complete|abandon/i })).toBeNull();
  click("Peek");
  await respond(3, investigation([letter("other", "Order2")]));
  expect(screen.getByText(/No match for Order1 in this sample/)).toBeTruthy();
  click("Peek");
  await respond(4, { detail: "Access denied" }, 503);
  expect(screen.getByText(/Sample unavailable.*Access denied/)).toBeTruthy();
  click("Peek");
  await act(async () => requests[5](new Response("private exception", { status: 500 })));
  expect(screen.queryByText(/private/)).toBeNull();
  expect(screen.getByText("Sent")).toBeTruthy();
  click("Peek");
  await respond(6, investigation([]));
  expect(screen.getByText(/DLQ depth · Unknown/)).toBeTruthy();
  expect(screen.getByText(/No messages returned/)).toBeTruthy();
  expect(screen.queryByText(/Sample unavailable/)).toBeNull();
});

it("keeps a subscription sample usable without SQL and ignores obsolete queue responses", async () => {
  await respond(0, { detail: "SQL unavailable" }, 400);
  change("Queue name", "billing");
  click("Peek");
  click("Peek");
  change("Destination", "subscription");
  change("Topic", "domain-events");
  change("Subscription", "inventory");
  change("Limit", "1");
  click("Peek");
  expect(fetch).toHaveBeenLastCalledWith("/api/tooling/dead-letters?topic=domain-events&subscription=inventory&limit=1&groups=true", { signal: expect.any(AbortSignal) });
  await respond(3, { ...investigation([letter("current", "")]), topic: "domain-events", entity: "inventory", limit: 1 });
  expect(screen.getByText("Subscription · domain-events / inventory")).toBeTruthy();
  expect(screen.getByText("Peek · 2026-01-01 10:00:00 UTC · Limit 1")).toBeTruthy();
  expect(screen.getByText("Order · Other").textContent).toBe("1 Order · Other");
  expect(screen.getByText("2026-01-01 09:00 · 1")).toBeTruthy();
  await respond(2, investigation([letter("old", "abc")]));
  await respond(1, { detail: "obsolete" }, 503);
  expect(screen.getByText("current")).toBeTruthy();
  expect(screen.queryByText(/old|obsolete|Correlation match/)).toBeNull();
  change("Limit", "2");
  expect(screen.queryByText("current")).toBeNull();
});

it("discards successes and failures when the submitted correlation changes", async () => {
  search("first");
  change("Queue name", "billing");
  click("Peek");
  click("Peek");
  search("second");
  change("Queue name", "billing");
  click("Peek");
  await respond(5, investigation([letter("current", "second")]));
  await respond(3, { detail: "obsolete" }, 503);
  await respond(2, investigation([letter("old", "first")]));
  expect(screen.getByText("current")).toBeTruthy();
  expect(screen.getByText("Correlation match")).toBeTruthy();
  expect(screen.queryByText(/old|obsolete/)).toBeNull();
});

function signal(index: number) {
  return vi.mocked(fetch).mock.calls[index][1]!.signal!;
}

it("aborts only obsolete reads on navigation, resubmission, edits and unmount", async () => {
  search("first");
  change("Queue name", "billing");
  click("Peek");
  click("outbox");
  expect(signal(0).aborted).toBe(true);
  expect(signal(1).aborted).toBe(false);
  expect(signal(2).aborted).toBe(false);

  click("Peek");
  expect(signal(2).aborted).toBe(true);
  await respond(2, { detail: "cancelled" }, 503);
  expect(screen.queryByText(/cancelled/)).toBeNull();
  expect(screen.getByText(/Loading sample/)).toBeTruthy();
  change("Limit", "1");
  expect(signal(4).aborted).toBe(true);
  click("Peek");
  change("Queue name", "inventory");
  expect(signal(5).aborted).toBe(true);
  click("Peek");
  search("second");
  expect(signal(1).aborted).toBe(true);
  expect(signal(6).aborted).toBe(true);
  expect(signal(3).aborted).toBe(false);
  change("Queue name", "billing");
  click("Peek");
  cleanup();
  for (const index of [3, 7, 8]) expect(signal(index).aborted).toBe(true);
});

it("filters outbox recovery on the server and clears the previous claim details", async () => {
  click("outbox");
  const row = { outgoingMessageId: "invoice", endpointName: "Billing", attemptCount: 2 };
  await respond(1, [{ ...row, status: 1, statusName: "Claimed", claimAge: "00:05:00", claimExpired: null }]);
  click("invoice");
  expect(screen.getByText("Unknown")).toBeTruthy();
  expect(screen.getByText("00:05:00")).toBeTruthy();
  fireEvent.change(screen.getByLabelText("Recovery state"), { target: { value: "RetryScheduled" } });
  expect(screen.queryByText("invoice")).toBeNull();
  expect(fetch).toHaveBeenLastCalledWith("/api/tooling/outbox?status=RetryScheduled", { signal: expect.any(AbortSignal) });
  await respond(2, [{ ...row, statusName: "RetryScheduled", nextAttemptUtc: "2030-01-01T10:00:00Z",
    lastErrorSummary: "SQL_OUTBOX_DISPATCH_FAILED" }]);
  click("invoice");
  expect(screen.getByText("Retry scheduled · Billing · Attempts 2")).toBeTruthy();
  expect(screen.getByText("2030-01-01T10:00:00Z")).toBeTruthy();
  expect(screen.getByText("SQL_OUTBOX_DISPATCH_FAILED")).toBeTruthy();
});

it("marks historical processing counts and clears the warning on refresh", async () => {
  click("health");
  const observedUtc = "2026-01-02T03:04:05Z";
  const processing = { observedUtc, isStale: true, endpoints: [{ endpointName: "Billing", failures: 0, retries: null }] };
  await respond(1, { sql: null, processing });
  expect(screen.getByText(/Historical counts/)).toBeTruthy();
  expect(screen.getByText("0")).toBeTruthy();
  const sql = { observedUtc, endpoints: [], overdueSagas: 0 };
  click("Refresh");
  await respond(2, { sql, processing: null });
  expect(screen.queryByText(/Historical counts/)).toBeNull();
  expect(screen.getByText("No retained operations")).toBeTruthy();
  const observations = () => within(screen.getByRole("heading", { name: "Processing" }).closest("section")!);
  expect(observations().getByText("Unavailable")).toBeTruthy();
  expect(observations().queryByText("Billing")).toBeNull();
  click("Refresh");
  await respond(3, { sql, processing: {
    observedUtc: "2026-01-02T03:12:05Z", isStale: false,
    endpoints: [{ endpointName: "Billing", failures: 1, failedMessageId: "invoice", retries: 0 }]
  } });
  expect(screen.queryByText(/Historical counts/)).toBeNull();
  expect(screen.getByText("No retained operations")).toBeTruthy();
  expect(observations().getByText("Observed 2026-01-02 03:12:05 UTC")).toBeTruthy();
  expect(observations().getByRole("button", { name: "Billing failures (1)" })).toBeTruthy();
});

it("keeps the newest health observation and targets affected records", async () => {
  click("health");
  click("Start monitoring");
  click("Pause");
  click("Resume");
  const observedUtc = "2026-01-02T03:04:05Z";
  await respond(2, {
    sql: { observedUtc, endpoints: [{ endpointName: "A & B", retries: 2, retryMessageId: "a+b",
      quarantined: 0, backlog: 3 }], overdueSagas: 1, overdueCorrelationId: "order" },
    processing: { observedUtc, endpoints: [{ endpointName: "Billing", failures: 4, failedMessageId: "err#1", retries: null }] },
    broker: { observedUtc, entities: [{ topic: "Orders", name: "Billing", activeMessageCount: 0, deadLetterMessageCount: 3 }] }
  });
  await respond(1, {}, 500);
  expect(screen.getAllByText(/Observed 2026-01-02 03:04:05 UTC/)).toHaveLength(3);
  expect(screen.getAllByText("0")).toHaveLength(2);
  expect(screen.getByText("Unavailable")).toBeTruthy();
  click("2 ↗");
  expect(fetch).toHaveBeenLastCalledWith("/api/tooling/outbox?endpoint=A+%26+B&messageId=a%2Bb", expect.anything());
  click("← Back to snapshot");
  click("1 ↗");
  expect(fetch).toHaveBeenLastCalledWith("/api/tooling/sagas?correlationId=order&status=Active&to=2026-01-01T03%3A04%3A05Z", expect.anything());
  click("← Back to snapshot");
  click("4 ↗");
  expect(fetch).toHaveBeenLastCalledWith("/api/tooling/timeline/message/err%231", expect.anything());
  click("← Back to snapshot");
  click("3 ↗");
  click("Peek");
  expect(fetch).toHaveBeenLastCalledWith("/api/tooling/dead-letters?topic=Orders&subscription=Billing&limit=20&groups=true", expect.anything());
  click("← Back to snapshot");
  click("Pause");
  click("Refresh");
  expect(screen.queryByText("2 ↗")).toBeNull();
  await respond(7, { sql: null, processing: null, broker: null });
  expect(screen.getAllByText("Unavailable")).toHaveLength(3);
});

it("opens quarantine and processing retry examples independently", async () => {
  click("health");
  const observedUtc = "2026-01-02T03:04:05.1234567+00:00";
  await respond(1, {
    sql: { observedUtc, endpoints: [{ endpointName: "Orders", retries: 0, quarantined: 1,
      quarantinedMessageId: "held", backlog: 0 }], overdueSagas: 0 },
    processing: { observedUtc, endpoints: [{ endpointName: "Orders", failures: 0, retries: 2, retryMessageId: "again" }] },
    broker: null
  });
  click("1 ↗");
  expect(fetch).toHaveBeenLastCalledWith("/api/tooling/outbox?endpoint=Orders&messageId=held", expect.anything());
  click("← Back to snapshot");
  click("2 ↗");
  await respond(3, timeline("Retry observed"));
  expect(screen.getByText("Retry observed")).toBeTruthy();
  await respond(2, {}, 500);
  expect(screen.getByText("Processing sample · again")).toBeTruthy();
});

it("labels the shared environment and hides unavailable views", () => {
  cleanup();
  history.replaceState(null, "", "/#catalog?environment=dev&endpoint=Private");
  const session = { environment: "Production", endpoint: "Billing", role: "Viewer", canPeek: false };
  const { rerender } = render(<App session={session} />);
  expect(screen.getByText("Production")).toBeTruthy();
  expect(screen.getByText("Billing · Viewer")).toBeTruthy();
  expect(screen.queryByText("health")).toBeNull();
  expect(screen.queryByText("catalog")).toBeNull();
  expect(fetch).toHaveBeenLastCalledWith("/api/tooling/inbox", { signal: expect.any(AbortSignal) });
  expect(screen.queryByText("sagas")).toBeNull();
  expect(screen.queryByText("Timeline")).toBeNull();
  expect(screen.queryByText("Peek")).toBeNull();
  click("outbox");
  expect(screen.queryByRole("link")).toBeNull();
  rerender(<App session={{ ...session, role: "Administrator", canPeek: true }} />);
  expect(screen.getByText("Peek")).toBeTruthy();
  expect(screen.getByRole("link").getAttribute("href")).toBe("/api/tooling/export/outbox");
});

it("saves and shares filtered searches and pages without saving the cursor", async () => {
  const writeText = vi.fn();
  Object.defineProperty(navigator, "clipboard", { configurable: true, value: { writeText } });
  click("outbox");
  for (const [label, value] of [["Endpoint", "A & B"], ["Message ID", "a+b "], ["Message type", "Invoice"],
    ["From (UTC)", "2026-01-01T10:00"], ["To (UTC)", "2026-01-01T11:00"]]) {
    fireEvent.change(screen.getByLabelText(label), { target: { value } });
  }
  click("Apply filters");
  const path = "outbox?from=2026-01-01T10%3A00Z&to=2026-01-01T11%3A00Z&messageId=a%2Bb+&endpoint=A+%26+B&messageType=Invoice";
  expect(fetch).toHaveBeenLastCalledWith("/api/tooling/" + path, expect.anything());
  await act(async () => requests[2](Response.json([], { headers: { "X-MiniBus-Next-Cursor": "position" } })));
  click("Next page");
  expect(fetch).toHaveBeenLastCalledWith("/api/tooling/" + path + "&cursor=position", expect.anything());
  expect(screen.getByRole("link").getAttribute("href")).toBe("/api/tooling/export/" + path + "&cursor=position");
  await respond(3, []);
  expect(screen.queryByText("Next page")).toBeNull();
  click("Save search");
  await act(async () => click("Copy link"));
  expect(writeText).toHaveBeenCalledWith(location.origin + "/#" + path);
  click("Clear");
  expect(fetch).toHaveBeenLastCalledWith("/api/tooling/outbox", expect.anything());
  fireEvent.change(screen.getByLabelText("Saved searches"), { target: { value: path } });
  expect(fetch).toHaveBeenLastCalledWith("/api/tooling/" + path, expect.anything());
  cleanup();
  render(<App />);
  expect(fetch).toHaveBeenLastCalledWith("/api/tooling/" + path, expect.anything());
  click("Remove search");
  expect(screen.queryByLabelText("Saved searches")).toBeNull();
});

it("looks up message timelines and warns about partial history", async () => {
  fireEvent.change(screen.getByLabelText("Timeline lookup"), { target: { value: "message" } });
  fireEvent.change(screen.getByLabelText("Timeline message ID"), { target: { value: "m#1 " } });
  click("Timeline");
  expect(fetch).toHaveBeenLastCalledWith("/api/tooling/timeline/message/m%231%20", expect.anything());
  await respond(1, { ...timeline("result"), isTruncated: true });
  expect(screen.getByText(/Timeline truncated/)).toBeTruthy();
});

it("groups declared endpoints and switches to the same flat snapshot", async () => {
  click("catalog");
  expect(fetch).toHaveBeenLastCalledWith("/api/tooling/catalog", { signal: expect.any(AbortSignal) });
  await respond(1, [
    { environment: "dev", endpoint: "Billing", replicaCount: 2, hasConflict: true,
      metadata: { context: "Sales", owner: "Payments", description: "Issues invoices", tags: ["critical"] } },
    { environment: "prod", endpoint: "Billing", replicaCount: 1 },
    { environment: "dev", endpoint: "Orders", replicaCount: 1, metadata: { context: "Sales" } }
  ]);
  const sales = within(screen.getByRole("region", { name: "Context Sales" }));
  for (const text of ["Billing", "Orders", "dev", "Owner · Payments", "Issues invoices", "critical", "Conflicting declarations"]) {
    expect(sales.getAllByText(text).length).toBeGreaterThan(0);
  }
  expect(within(screen.getByRole("region", { name: "Ungrouped" })).getByText("prod")).toBeTruthy();
  click("Flat list");
  expect(screen.queryByRole("heading", { name: "Sales" })).toBeNull();
  expect(screen.getAllByRole("listitem")).toHaveLength(3);
  expect(screen.getAllByText("Billing")).toHaveLength(2);
  expect(within(screen.getByRole("list")).getAllByText("Sales")).toHaveLength(2);
  expect(within(screen.getByRole("list")).getByText("Ungrouped (no context)")).toBeTruthy();
  click("By context");
  expect(screen.getByRole("heading", { name: "Sales" })).toBeTruthy();
  expect(fetch).toHaveBeenCalledTimes(3);
});

it("distinguishes an empty catalog from a failed read", async () => {
  click("catalog");
  await respond(1, []);
  expect(screen.getByText("No endpoints declared.")).toBeTruthy();
  click("inbox");
  click("catalog");
  await respond(3, {}, 503);
  expect(screen.getByRole("alert").textContent).toContain("Catalog unavailable");
});

it("distinguishes a context named Ungrouped from a missing context", async () => {
  click("catalog");
  await respond(1, [
    { environment: "dev", endpoint: "Orders", replicaCount: 1, metadata: { context: "Ungrouped" } },
    { environment: "dev", endpoint: "Billing", replicaCount: 1 }
  ]);
  expect(screen.getByRole("heading", { name: "Ungrouped" })).toBeTruthy();
  expect(screen.getByRole("heading", { name: "Ungrouped (no context)" })).toBeTruthy();
  click("Flat list");
  expect(within(screen.getByRole("list")).getByText("Ungrouped")).toBeTruthy();
  expect(within(screen.getByRole("list")).getByText("Ungrouped (no context)")).toBeTruthy();
});

it("separates duplicate evidence and drops stale quarantine previews", async () => {
  click("outbox");
  const row = { statusName: "Quarantined", endpointName: "Billing", attemptCount: 2 };
  await respond(1, ["one", "two", "three"].map(id => ({ ...row, id, outgoingMessageId: "out-" + id })));
  click("out-one");
  expect(fetch).toHaveBeenLastCalledWith("/api/tooling/quarantine-risk?operationId=one", expect.anything());
  click("out-two");
  await respond(3, { outgoingMessageId: "out-two", checkedUtc: "now",
    acceptance: { source: "Broker trace", atUtc: "10:00" },
    receivers: [{ endpoint: "Inventory", processedUtc: "10:01", effect: null },
      { endpoint: "Payments", processedUtc: null, effect: { source: "Ledger", atUtc: "10:02" } }] });
  const inventory = screen.getByText("Inventory");
  expect(screen.getByText("10:01")).toBeTruthy();
  expect(screen.getByText("10:02")).toBeTruthy();
  await respond(2, { outgoingMessageId: "out-one", receivers: [] });
  expect(screen.getByText("Inventory")).toBe(inventory);
  expect(screen.getByText(/Broker trace/)).toBeTruthy();
  expect(screen.getByText(/SQL inbox/)).toBeTruthy();
  expect(screen.getByText(/Ledger/)).toBeTruthy();
  expect(screen.getAllByText("Unknown")).toHaveLength(2);
  click("out-three");
  expect(screen.queryByText("Inventory")).toBeNull();
  await respond(4, { outgoingMessageId: "out-three", receivers: [] });
  expect(screen.getByText(/Receivers unknown/)).toBeTruthy();
  expect(screen.getByText(/Replay can repeat/)).toBeTruthy();
  click("out-one");
  await respond(5, {}, 404);
  expect(screen.getByText(/still quarantined/)).toBeTruthy();
});

it("filters the same directory across layouts and scopes activity to exact pairs", async () => {
  click("catalog");
  const metadata = { context: "Sales", owner: "Payments", tags: ["critical", "orders"] };
  const entry = { environment: "dev", endpoint: "Billing", replicaCount: 1, metadata };
  await respond(1, [entry, { ...entry, environment: "prod" }, { ...entry, endpoint: "billing" },
    { ...entry, endpoint: "Inventory", metadata: undefined }, { ...entry, endpoint: "Shipping" },
    { ...entry, endpoint: "Ledger", metadata: { ...metadata, context: "Finance" } },
    { ...entry, endpoint: "Refunds", metadata: { ...metadata, tags: ["critical"] } }]);
  expect(fetch).toHaveBeenLastCalledWith("/api/tooling/catalog/activity", { signal: expect.any(AbortSignal) });
  expect(screen.getAllByRole("listitem")).toHaveLength(7);
  const sample = { environment: "dev", endpoint: "Billing", attempts: 4, failures: 1, isTruncated: false };
  await respond(2, { startUtc: "2026-02-01T04:00:00Z", endUtc: "2026-02-01T05:00:00Z", endpoints: [
    sample, { ...sample, environment: "prod", attempts: 0, failures: 0 },
    { ...sample, endpoint: "Inventory", attempts: 0, failures: 0, isTruncated: true },
    { ...sample, endpoint: "Shipping", failures: 0 }, { ...sample, endpoint: "Other" }
  ] });
  expect(screen.getByText(/Activity file.*04:00.*05:00/)).toBeTruthy();
  const change = (label: string, value: string) => fireEvent.change(screen.getByLabelText(label), { target: { value } });
  const result = () => screen.getByRole("listitem").textContent;
  change("Endpoint or owner", " PAYm ");
  expect(screen.getAllByRole("listitem")).toHaveLength(6);
  change("Context", "Sales");
  expect(screen.getAllByRole("listitem")).toHaveLength(5);
  expect(screen.queryByText("Ledger")).toBeNull();
  change("Tag", "orders");
  expect(screen.getAllByRole("listitem")).toHaveLength(4);
  expect(screen.queryByText("Refunds")).toBeNull();
  change("Health", "Failures");
  expect(result()).toContain("4 attempts · 1 failed");
  click("Flat list");
  for (const [label, value] of [["Endpoint or owner", " PAYm "], ["Context", "Sales"], ["Tag", "orders"], ["Health", "Failures"]]) {
    expect(screen.getByLabelText(label)).toHaveProperty("value", value);
  }
  expect(result()).toContain("dev");
  change("Health", "Inactive");
  expect(result()).toContain("prod");
  expect(result()).toContain("0 attempts");
  change("Health", "No observation");
  expect(result()).toContain("billing");
  expect(result()).not.toContain("attempts");
  change("Health", "No failures");
  expect(result()).toContain("Shipping");
  change("Endpoint or owner", "bill");
  expect(screen.getByText("No endpoints match these filters.")).toBeTruthy();
  click("Clear filters");
  expect(screen.getAllByRole("listitem")).toHaveLength(7);
  change("Context", "Ungrouped (no context)");
  expect(result()).toContain("Incomplete");
  expect(result()).toContain("Truncated");
  change("Tag", "critical");
  expect(screen.queryAllByRole("listitem")).toHaveLength(0);
  click("Clear filters");
  change("Endpoint or owner", "ILL");
  expect(screen.getAllByRole("listitem")).toHaveLength(3);
  expect(fetch).toHaveBeenCalledTimes(3);
});

it.each([404, 503])("keeps declarations searchable when activity returns %i", async status => {
  click("catalog");
  await respond(1, [{ environment: "dev", endpoint: "Billing", replicaCount: 1 }]);
  await respond(2, { detail: "private" }, status);
  expect(screen.getByText("Activity unavailable")).toBeTruthy();
  fireEvent.change(screen.getByLabelText("Endpoint or owner"), { target: { value: "unknown" } });
  expect(screen.queryByRole("listitem")).toBeNull();
  fireEvent.change(screen.getByLabelText("Endpoint or owner"), { target: { value: "bill" } });
  expect(screen.getByRole("listitem").textContent).toContain("No observation");
  expect(screen.queryByText(/private|Inactive/)).toBeNull();
});

it("matches literal Unicode substrings in owner and endpoint names", async () => {
  click("catalog");
  await respond(1, [
    { environment: "dev", endpoint: "Orders", replicaCount: 1, metadata: { owner: "ΑΠΟΣΤΟΛΕΣ" } },
    { environment: "dev", endpoint: "ΟΣΑ+1", replicaCount: 1 }
  ]);
  const search = (value: string) => fireEvent.change(screen.getByLabelText("Endpoint or owner"), { target: { value } });
  search("ΑΠΟΣ");
  expect(screen.getByRole("listitem").textContent).toContain("Orders");
  search("ος");
  expect(screen.getAllByRole("listitem")).toHaveLength(2);
  search("α+1");
  expect(screen.getByRole("listitem").textContent).toContain("ΟΣΑ+1");
  search(".*");
  expect(screen.queryByRole("listitem")).toBeNull();
});

it("keeps search and the unknown filter usable as pending activity arrives", async () => {
  click("catalog");
  await respond(1, ["Billing", "Orders"].map(endpoint => ({ environment: "dev", endpoint, replicaCount: 1 })));
  expect(screen.getAllByText("Pending")).toHaveLength(2);
  expect(screen.queryByText("Inactive")).toBeNull();
  fireEvent.change(screen.getByLabelText("Endpoint or owner"), { target: { value: "bill" } });
  expect(screen.getByRole("listitem").textContent).toContain("Billing");
  const health = screen.getByLabelText("Health");
  expect(within(health).getByRole("option", { name: "No observation" })).toBeTruthy();
  fireEvent.change(health, { target: { value: "No observation" } });
  expect(screen.getByRole("listitem").textContent).toContain("Pending");
  await respond(2, { startUtc: "2026-02-01T04:00:00Z", endUtc: "2026-02-01T05:00:00Z",
    endpoints: ["Billing", "Orders"].map(endpoint => ({ environment: "dev", endpoint, attempts: 0, failures: 0, isTruncated: false })) });
  expect(health).toHaveProperty("value", "No observation");
  expect(screen.getByText("No endpoints match these filters.")).toBeTruthy();
  click("Clear filters");
  expect(screen.getAllByRole("listitem")).toHaveLength(2);
});

it("shows precise UTC bounds and retains failed truncated samples under Failures", async () => {
  click("catalog");
  await respond(1, [{ environment: "dev", endpoint: "Billing", replicaCount: 1 }]);
  await respond(2, { startUtc: "2026-02-01T04:00:00.0010001Z", endUtc: "2026-02-01T04:00:00.0019999Z",
    endpoints: [{ environment: "dev", endpoint: "Billing", attempts: 3, failures: 2, isTruncated: true }] });
  fireEvent.change(screen.getByLabelText("Health"), { target: { value: "Failures" } });
  const result = within(screen.getByRole("listitem"));
  expect(result.getByText("Failures")).toBeTruthy();
  expect(result.getByText("3 attempts · 2 failed · Truncated")).toBeTruthy();
  expect(screen.getByText(/2026-02-01T04:00:00\.0010001Z to 2026-02-01T04:00:00\.0019999Z/)).toBeTruthy();
});

it("traces exact catalog paths and follows subscriptions in both layouts without activity", async () => {
  click("catalog");
  const event = { identity: "paid", destination: "events" };
  const command = { identity: "ship", destination: "orders" };
  const variant = {
    inputs: [{ ...event, subscription: "ledger" }],
    routes: [
      { ...event, operation: "publish" }, { ...event, operation: "schedule" },
      { ...command, operation: "send" }, { ...command, operation: "schedule" }
    ]
  };
  await respond(1, [
    { environment: "dev", endpoint: "Billing", metadata: { context: "Sales" }, hasConflict: true,
      variants: [variant, { ...variant, routes: [{ ...event, operation: "publish" }, { ...event, operation: "send" }] }] },
    { environment: "dev", endpoint: "Shipping", variants: [
      { inputs: [command, { ...event, subscription: "receipts" }], routes: [] }] },
    { environment: "Dev", endpoint: "Shipping", variants: [{ inputs: [event, command], routes: [] }] },
    { environment: "dev", endpoint: "Other", variants: [{ routes: [], inputs: [
      { ...event, destination: "Events" }, { ...event, identity: "Paid" }, { ...command, subscription: "wrong" }
    ] }] }
  ]);
  fireEvent.change(screen.getByLabelText("Endpoint or owner"), { target: { value: "Other" } });
  click("System map");
  const routes = within(screen.getByRole("list", { name: "Declared routes" }));
  const rows = () => routes.getAllByRole("listitem").map(row => row.textContent);
  expect(rows()).toHaveLength(5);
  for (const index of [0, 1]) {
    expect(rows()[index]).toMatch(/Billing.*Conflicting declarations.*paid.*events.*Fan-out · 2.*ledger · Self-subscription.*Shipping.*receipts/);
  }
  expect(rows()[2]).toMatch(/Billing.*Command.*ship.*orders.*Shipping dev/);
  expect(rows()[3]).toMatch(/Billing.*Scheduled.*ship.*Shipping dev/);
  expect(rows()[4]).toMatch(/Command.*paid.*No declared consumer/);
  expect(rows().join("")).not.toMatch(/Other|Shipping Dev|wrong/);
  click("Sales (1)");
  fireEvent.click(within(screen.getByText("Sales (1)").parentElement!).getByRole("button"));
  expect(screen.getByRole("heading", { name: "Routes for Billing · dev" })).toBe(document.activeElement);
  expect(rows()).toHaveLength(5);
  click("Route list");
  expect(rows()).toHaveLength(7);
  expect(rows()[0]).toMatch(/From Billing.*Event.*paid.*to Billing.*Self-subscription/);
  expect(rows()[1]).toMatch(/Event.*paid.*to Shipping.*receipts/);
  expect(rows()[6]).toContain("No declared consumer");
  fireEvent.click(routes.getAllByRole("button", { name: "Shipping dev" })[0]);
  expect(screen.getByText("Routes for Shipping · dev")).toBe(document.activeElement);
  expect(rows()).toHaveLength(4);
  click("System map");
  expect(rows()).toHaveLength(4);
  expect(rows().join("")).not.toContain("ledger");
  click("Ungrouped (no context) (3)");
  fireEvent.click(screen.getByRole("button", { name: "Shipping Dev" }));
  expect(screen.getByText("Routes for Shipping · Dev")).toBeTruthy();
  expect(screen.getByText("No connected routes declared.")).toBeTruthy();
  click("All routes");
  expect(rows()).toHaveLength(5);
  click("Endpoint directory");
  expect(screen.getByText("1 of 4 declared endpoints")).toBeTruthy();
});

it("shows standalone scheduled paths and limits retries to queues", async () => {
  click("catalog");
  const reminder = { identity: "reminder", destination: "alerts" };
  await respond(1, [
    { environment: "local", endpoint: "Clock", variants: [{ inputs: [], routes: [
      { ...reminder, operation: "schedule" }, { ...reminder, operation: "retry" }
    ] }] },
    { environment: "local", endpoint: "Notifier", variants: [{ routes: [],
      inputs: [reminder, { ...reminder, subscription: "mobile" }] }] }
  ]);
  await respond(2, {}, 503);
  click("System map");
  const [schedule, retry] = screen.getAllByRole("listitem");
  expect(schedule.textContent).toMatch(/Scheduled.*Possible consumers · 2.*Notifier.*Notifier.*mobile/);
  expect(retry.textContent).toMatch(/Retry.*Notifier/);
  expect(retry.textContent).not.toContain("mobile");
});

it("keeps a scheduled publication off a same-address queue and distinguishes competing consumers", async () => {
  click("catalog");
  const event = { identity: "created", destination: "updates" };
  const command = { identity: "notify", destination: "notifications" };
  await respond(1, [
    { environment: "dev", endpoint: "Publisher", variants: [{ inputs: [], routes: [
      { ...event, operation: "publish" }, { ...event, operation: "schedule" }, { ...command, operation: "send" }
    ] }] },
    { environment: "dev", endpoint: "Subscriber", variants: [{ routes: [],
      inputs: [{ ...event, subscription: "feed" }, command] }] },
    { environment: "dev", endpoint: "QueueWorker", variants: [{ routes: [], inputs: [event, command] }] }
  ]);
  click("System map");
  const [published, scheduled, sent] = screen.getAllByRole("listitem");
  for (const row of [published, scheduled]) {
    expect(row.textContent).toContain("Subscription · feed");
    expect(row.textContent).not.toContain("QueueWorker");
  }
  expect(sent.textContent).toMatch(/Possible consumers · 2.*Subscriber.*QueueWorker/);
  expect(sent.textContent).not.toContain("Fan-out");
});

const bindings = { sqlEnvironment: "dev", brokerEnvironment: "dev", sagaOwner: "Billing+1" };
const input = { identity: "Order", destination: "orders", subscription: null, requiresSession: true };
const billing = {
  persistence: "InboxAndOutbox", dispatcher: { kind: "external", name: "Timer" },
  inputs: [input], handlers: [{ identity: "Order", handler: "IssueInvoice" }],
  routes: [{ operation: "publish", identity: "Issued", destination: "events", requiresSession: false }]
};
const direct = { persistence: "Disabled", inputs: [{ identity: "Issued", destination: "events", subscription: "reserve" }],
  handlers: [], routes: [] };
const producer = { persistence: "Disabled", inputs: [], handlers: [],
  routes: [{ operation: "send", identity: "Order", destination: "orders" }] };
function declared(endpoint: string, variant: unknown, environment = "dev") {
  return { environment, endpoint, variants: [variant], replicaCount: 1, hasConflict: false };
}
const catalog = [declared("Shop", producer), declared("Billing+1", billing), declared("Inventory", direct),
  declared("Billing+1", billing, "Dev")];

async function openPage(endpoint: string, entries = catalog, environment = "dev") {
  cleanup();
  history.replaceState(null, "", "/#catalog?" + new URLSearchParams({ environment, endpoint }));
  render(<App session={{ environment: "Local", canPeek: true, bindings }} />);
  await respond(1, entries);
}

function follow(name: string) {
  const link = screen.getByRole("link", { name });
  act(() => {
    history.pushState(null, "", link.getAttribute("href")!);
    window.dispatchEvent(new HashChangeEvent("hashchange"));
  });
}

it("links exact catalog identities from directory and map and follows dependencies without telemetry", async () => {
  click("catalog");
  await respond(1, catalog);
  const href = "#catalog?environment=dev&endpoint=Billing%2B1";
  expect(screen.getAllByRole("link", { name: "Billing+1" })[0].getAttribute("href")).toBe(href);
  click("System map");
  fireEvent.click(screen.getAllByRole("button", { name: "Billing+1 dev", hidden: true })[0]);
  expect(screen.getByText("Endpoint page").getAttribute("href")).toBe(href);
  follow("Endpoint page");
  await respond(2, {}, 503);
  for (const text of ["Activity unavailable", "Order → IssueInvoice", "external Timer", "InboxAndOutbox",
    "Order via orders · Session required", "Shop", "Inventory"]) expect(screen.getByText(text)).toBeTruthy();
  expect(screen.getByText(/No uniquely owned/)).toBeTruthy();
  follow("Inventory");
  expect(screen.getByText("Disabled")).toBeTruthy();
  expect(screen.queryByText("external Timer")).toBeNull();
});

it.each([["Inbox", "inbox?endpoint=Billing%2B1"], ["Outbox", "outbox?endpoint=Billing%2B1"],
  ["Active sagas", "sagas?status=Active"]])("opens the owned %s search after direct load", async (label, query) => {
  await openPage("Billing+1");
  await respond(2, { startUtc: "start", endUtc: "end", endpoints: [
    { environment: "Dev", endpoint: "Billing+1", attempts: 99, failures: 0 },
    { environment: "dev", endpoint: "Billing+1", attempts: 12, failures: 3, isTruncated: true }
  ] });
  expect(screen.getByText(/12 attempts · 3 failed · Truncated/)).toBeTruthy();
  expect(screen.getByText("Activity file · start to end")).toBeTruthy();
  follow(label);
  expect(fetch).toHaveBeenLastCalledWith("/api/tooling/" + query, expect.anything());
});

it("limits inbox-only records to the inbox and a unique queue", async () => {
  await openPage("Orders", [declared("Orders", { ...billing, persistence: "InboxOnly", dispatcher: null })]);
  expect(screen.getByText("Inbox")).toBeTruthy();
  expect(screen.queryByText("Outbox")).toBeNull();
  expect(screen.queryByText("Active sagas")).toBeNull();
  click("Dead letters · orders");
  click("Peek");
  expect(fetch).toHaveBeenLastCalledWith("/api/tooling/dead-letters?queue=orders&limit=20&groups=true", expect.anything());
});

it("opens only the direct consumer subscription and waits for Peek", async () => {
  await openPage("Inventory");
  expect(screen.queryByText("Inbox")).toBeNull();
  expect(screen.queryByText("Outbox")).toBeNull();
  click("Dead letters · events / reserve");
  expect(fetch).toHaveBeenCalledTimes(3);
  click("Peek");
  expect(fetch).toHaveBeenLastCalledWith("/api/tooling/dead-letters?topic=events&subscription=reserve&limit=20&groups=true", expect.anything());
});

it.each([["Shop", "dev"], ["Billing+1", "Dev"], ["Inventory", "dev"]])("withholds unowned records for %s", async (name, env) => {
  await openPage(name, [...catalog, declared("Other", { ...direct,
    inputs: [{ identity: "Other", destination: "EVENTS", subscription: "Reserve" }] })], env);
  expect(screen.getByText(/No uniquely owned/)).toBeTruthy();
});

it("withholds links on conflict and rejects an unknown pair", async () => {
  await openPage("Billing+1", [{ ...catalog[1], variants: [billing, direct], hasConflict: true }]);
  expect(screen.getByText(/Conflicting declarations/)).toBeTruthy();
  expect(screen.getByText("Declared settings · Variant 2")).toBeTruthy();
  expect(screen.queryByText("Inbox")).toBeNull();
  expect(screen.queryByText(/Dead letters/)).toBeNull();
  act(() => {
    history.pushState(null, "", "#catalog?environment=dev&endpoint=billing%2B1");
    window.dispatchEvent(new HashChangeEvent("hashchange"));
  });
  expect(screen.getByText(/Endpoint unavailable/)).toBeTruthy();
  expect(screen.queryByText("InboxAndOutbox")).toBeNull();
});

it("shows one attempt without record shortcuts on an unbound durable page", async () => {
  cleanup();
  history.replaceState(null, "", "/#catalog?environment=dev&endpoint=Billing%2B1");
  render(<App session={{ environment: "Local", canPeek: true }} />);
  await respond(1, catalog);
  await respond(2, { startUtc: "start", endUtc: "end", endpoints: [
    { environment: "dev", endpoint: "Billing+1", attempts: 1, failures: 0, isTruncated: false }
  ] });
  expect(screen.getByText(/1 attempt · 0 failed/)).toBeTruthy();
  expect(screen.getByText(/No uniquely owned/)).toBeTruthy();
  for (const label of ["Inbox", "Outbox", "Active sagas", /Dead letters/]) expect(screen.queryByText(label)).toBeNull();
});

it("searches only the shared graph and treats hidden and unknown bookmarks alike", async () => {
  cleanup();
  requests.length = 0;
  history.replaceState(null, "", "/#catalog");
  render(<App session={{ environment: "Prod", endpoint: "Billing", role: "Viewer", canPeek: false, sharedCatalog: true }} />);
  expect(screen.getByRole("button", { name: "catalog" })).toBeTruthy();
  expect(fetch).toHaveBeenLastCalledWith("/api/tooling/catalog", { signal: expect.any(AbortSignal) });
  await respond(0, {
    environment: "Prod", endpoints: ["Billing", "Stock & Supply"],
    edges: [{ source: "Billing", target: "Stock & Supply", operation: "publish" }]
  });
  expect(screen.getByText("2 of 2 authorized endpoints")).toBeTruthy();
  expect(screen.getByText("→ Event")).toBeTruthy();
  const href = screen.getAllByRole("link", { name: "Stock & Supply" })[0].getAttribute("href");
  expect(href).toBe("#catalog?environment=Prod&endpoint=Stock+%26+Supply");
  fireEvent.change(screen.getByRole("searchbox"), { target: { value: "Secret" } });
  expect(screen.getByText("0 of 2 authorized endpoints")).toBeTruthy();
  expect(screen.queryByRole("link")).toBeNull();

  function visit(hash: string) {
    history.replaceState(null, "", "/" + hash);
    fireEvent(window, new HashChangeEvent("hashchange"));
  }
  visit(href!);
  expect(screen.getByRole("heading", { name: "Stock & Supply Prod" })).toBeTruthy();
  expect(screen.getByRole("link", { name: "Billing" })).toBeTruthy();
  for (const pair of ["Prod&endpoint=Secret", "Prod&endpoint=Unknown", "Dev&endpoint=Billing"]) {
    visit("#catalog?environment=" + pair);
    expect(screen.getByText(/Endpoint unavailable/)).toBeTruthy();
    expect(screen.queryByText("→ Event")).toBeNull();
  }
  expect(requests).toHaveLength(1);
});

async function advance(ms: number) {
  await act(async () => { await vi.advanceTimersByTimeAsync(ms); });
}

it("serializes health reads, resets the delay and discards cancelled snapshots", async () => {
  vi.useFakeTimers();
  click("health");
  const interval = screen.getByLabelText("Refresh interval") as HTMLSelectElement;
  expect([...interval.options].map(option => option.value)).toEqual(["10", "30", "60"]);
  expect(interval.value).toBe("30");
  await respond(1, {});
  await advance(90000);
  expect(requests).toHaveLength(2);
  click("Start monitoring");
  click("Refresh");
  await advance(90000);
  expect(requests).toHaveLength(3);
  const processing = { observedUtc: "2026-01-02T03:04:05Z", endpoints: [] };
  await respond(2, { processing });
  await advance(29000);
  fireEvent.change(interval, { target: { value: "60" } });
  await advance(59999);
  expect(requests).toHaveLength(3);
  await advance(1);
  expect(requests).toHaveLength(4);
  click("Pause");
  expect(vi.mocked(fetch).mock.calls[3][1]?.signal?.aborted).toBe(true);
  await advance(90000);
  expect(requests).toHaveLength(4);
  expect(screen.getByText("No processing observations")).toBeTruthy();
  click("Resume");
  await respond(4, { processing: { ...processing, endpoints: [{ endpointName: "Recent", failures: 0 }] } });
  await respond(3, {});
  expect(screen.getByText("Recent")).toBeTruthy();
  click("Pause");
  await advance(90000);
  expect(requests).toHaveLength(5);
  click("Resume");
  click("inbox");
  expect(vi.mocked(fetch).mock.calls[5][1]?.signal?.aborted).toBe(true);
  await advance(90000);
  expect(requests).toHaveLength(7);
});

it("tracks a stalled processing export independently of SQL and retries failed snapshots", async () => {
  vi.useFakeTimers();
  click("health");
  fireEvent.change(screen.getByLabelText("Refresh interval"), { target: { value: "10" } });
  click("Start monitoring");
  const observedUtc = "2026-01-02T03:04:05Z";
  const fresh = "2026-01-02T03:12:05Z";
  const sql = { observedUtc, endpoints: [], overdueSagas: 0 };
  const processing = { observedUtc, isStale: false, endpoints: [{ endpointName: "Billing", failures: 0, retries: null }] };
  await respond(1, { sql, processing });
  await advance(10000);
  await respond(2, { sql: { ...sql, observedUtc: fresh }, processing: { ...processing, isStale: true } });
  expect(screen.getByText(/Historical counts/)).toBeTruthy();
  expect(screen.getByText("Observed 2026-01-02 03:04:05 UTC")).toBeTruthy();
  expect(screen.getByText("Observed 2026-01-02 03:12:05 UTC")).toBeTruthy();
  await advance(10000);
  await respond(3, { sql: null, processing: { ...processing, observedUtc: fresh } });
  expect(screen.queryByText(/Historical counts/)).toBeNull();
  expect(screen.getByText("0")).toBeTruthy();
  expect(within(screen.getByText("SQL dispatch").closest("section")!).getByText("Unavailable")).toBeTruthy();
  await advance(10000);
  await respond(4, {}, 503);
  expect(screen.getByText("Health snapshot unavailable.")).toBeTruthy();
  expect(screen.queryByText("Billing")).toBeNull();
  await advance(10000);
  await respond(5, { sql: { ...sql, observedUtc: fresh }, processing: { ...processing, observedUtc: fresh } });
  expect(screen.getByText("No retained operations")).toBeTruthy();
  expect(screen.getAllByText("Observed 2026-01-02 03:12:05 UTC")).toHaveLength(2);
});

it("retains live results on manual refresh cancellation and suspends reads in details", async () => {
  vi.useFakeTimers();
  click("health");
  click("Start monitoring");
  await respond(1, { processing: { observedUtc: "2026-01-02T03:04:05Z",
    endpoints: [{ endpointName: "Billing", failures: 2, failedMessageId: "invoice" }] } });
  click("Refresh");
  click("Pause");
  await respond(2, {});
  expect(screen.getByText("2 ↗")).toBeTruthy();
  click("Resume");
  click("2 ↗");
  expect(vi.mocked(fetch).mock.calls[3][1]?.signal?.aborted).toBe(true);
  await respond(3, {});
  await advance(90000);
  expect(requests).toHaveLength(5);
  click("← Back to snapshot");
  expect(screen.getByText("2 ↗")).toBeTruthy();
  await advance(29999);
  expect(requests).toHaveLength(5);
  await advance(1);
  expect(requests).toHaveLength(6);
  expect(fetch).toHaveBeenLastCalledWith("/api/tooling/health", expect.anything());
});

const parent = { endpointName: "Billing", messageId: "root", correlationId: "flow", timestamp: "2026-04-04T10:00:00Z",
  processingOutcome: "completed" };
const child = { ...parent, endpointName: "Stock", messageId: "reserve", causationId: "root",
  timestamp: "2026-04-04T10:01:00Z", processingOutcome: "retried", retryAttempt: 1, delayedRetryAttempt: 2 };
const report = { identifiersIncluded: true, gaps: ["Trace context missing."], events: [child, parent,
  { ...child, processingOutcome: "dead-lettered" }, { ...child, messageId: "receipt", endpointName: "Mail" }] };

async function attach(data: unknown, size = 200, text = async () => JSON.stringify(data)) {
  await act(async () => fireEvent.change(screen.getByLabelText(/Choose report|Replace report/), { target: { files: [{ size, text }] } }));
}

it("joins submitted correlation to SQL branches and diagnostic outcomes without uploading", async () => {
  search("flow");
  await respond(1, { sources: [], isTruncated: true, fragments: [{ title: "Send", source: "Outbox", kind: "Dispatched",
    timestamp: "2026-04-04T10:00:30Z", details: { endpoint: "Billing", outgoingMessageId: "reserve",
      incomingMessageId: "root", attemptCount: "2" } }] });
  fireEvent.change(screen.getByLabelText("Correlation id"), { target: { value: "edited" } });
  await attach(report);
  const journey = within(screen.getByRole("region", { name: "Message journey" }));
  expect(journey.getByText(/Possible replay/)).toBeTruthy();
  expect(journey.getByText("SQL timeline truncated.")).toBeTruthy();
  expect(journey.getByText("Trace context missing.")).toBeTruthy();
  expect(journey.queryByText(/Ambiguous ID/)).toBeNull();
  expect(journey.getByText("Stock · retried").parentElement?.textContent).toContain("retry 1 · delayed retry 2");
  expect(journey.getByText("Mail · retried").parentElement?.textContent).toContain("root → receipt");
  expect(journey.getAllByRole("strong").map(s => s.textContent)).toEqual([
    "Billing · completed", "Billing · SQL · Dispatched", "Stock · retried", "Stock · dead-lettered", "Mail · retried"]);
  expect(journey.getByText(/broker settlement unknown/)).toBeTruthy();
  expect(fetch).toHaveBeenCalledTimes(2);
  for (const correlationId of ["Flow", "flow "]) {
    await attach({ ...report, events: report.events.map(e => ({ ...e, correlationId })) });
    expect(screen.getByRole("alert")).toBeTruthy();
    expect(screen.queryByText("Stock · retried")).toBeNull();
    await attach(report);
    expect(screen.getByText("Stock · retried")).toBeTruthy();
  }
  search("other");
  expect(screen.queryByText("Stock · retried")).toBeNull();
});

it("flags conflicting message links and missing parents and rejects invalid replacements", async () => {
  fireEvent.change(screen.getByLabelText("Timeline lookup"), { target: { value: "message" } });
  fireEvent.change(screen.getByLabelText("Timeline message ID"), { target: { value: "reserve" } });
  click("Timeline");
  await respond(1, { sources: [], fragments: [] });
  const conflicts = { ...report, events: [child, { ...child, causationId: "unknown" }] };
  await attach(conflicts);
  expect(screen.getByText(/Ambiguous ID · reserve/)).toBeTruthy();
  expect(screen.getByText("Missing parent processing for unknown")).toBeTruthy();
  for (const bad of [null, { ...report, identifiersIncluded: false }, { ...report, events: [parent] },
    { ...report, events: [{ ...child, messageId: "Reserve" }] }, { ...report, events: Array(501).fill(child) },
    { ...report, events: [{ ...child, retryAttempt: -1 }] }]) {
    await attach(bad);
    expect(screen.getByRole("alert")).toBeTruthy();
    expect(screen.queryByText(/Ambiguous ID/)).toBeNull();
  }
  const read = vi.fn();
  await attach(null, 4194305, read);
  expect(read).not.toHaveBeenCalled();
  let resolve!: (text: string) => void;
  await attach(null, 200, () => new Promise(done => { resolve = done; }));
  await attach(report);
  expect(screen.getByText("Stock · retried")).toBeTruthy();
  await act(async () => resolve("invalid"));
  expect(screen.getByText("Stock · retried")).toBeTruthy();
  expect(screen.queryByRole("alert")).toBeNull();
  click("Clear report");
  expect(screen.queryByText("Stock · retried")).toBeNull();
});

it("keeps local journey files out of shared sessions", () => {
  cleanup();
  render(<App session={{ environment: "Test", endpoint: "Billing", role: "Administrator", canPeek: false }} />);
  expect(screen.queryByLabelText("Timeline lookup")).toBeNull();
  expect(screen.queryByLabelText(/Choose report|Replace report/)).toBeNull();
});

it("distinguishes overlapping SQL evidence from reused outgoing IDs", async () => {
  const operation = (id: string) => ({ title: "Send", source: "Outbox", kind: "Dispatched", timestamp: child.timestamp,
    details: { id, endpoint: "Billing", incomingMessageId: "root", outgoingMessageId: "reserve", attemptCount: "1" } });
  const sql = { ...parent, messageId: "reserve", causationId: "root", processingOutcome: "sql-dispatched",
    sqlClaimCount: 1, sqlStatus: "Dispatched" };
  search("flow");
  await respond(1, { sources: [], fragments: [operation("one")] });
  await attach({ ...report, events: [...report.events, sql] });
  expect(screen.getByText("Billing · sql-dispatched")).toBeTruthy();
  expect(screen.queryByText(/Ambiguous ID/)).toBeNull();
  search("flow");
  await respond(2, { sources: [], fragments: [operation("one"), operation("two")] });
  await attach(report);
  expect(screen.getByText(/reserve has multiple outbox operations/)).toBeTruthy();
});

it("clears the previous journey for malformed timestamps and incompatible SQL properties", async () => {
  search("flow");
  await respond(1, { sources: [], fragments: [] });
  for (const fields of [{ timestamp: "1" }, { timestamp: "2026-02-31T12:00:00Z" },
    { sqlClaimCount: 2, sqlStatus: "Dispatched" }, { processingOutcome: "sql-created", sqlStatus: "invented", sqlClaimCount: 2 }]) {
    await attach(report);
    expect(screen.getByText("Stock · retried")).toBeTruthy();
    await attach({ ...report, events: [{ ...parent, ...fields }] });
    expect(screen.getByRole("alert")).toBeTruthy();
    expect(screen.queryByText("Stock · retried")).toBeNull();
    expect(screen.queryByText(/Possible replay/)).toBeNull();
  }
});

it("treats a SQL producer marker as a root while flagging other self references", async () => {
  const marker = "producer:00112233445566778899001122334455";
  const operation = (id: string) => ({ title: "Send", source: "Outbox", kind: "Dispatched", timestamp: child.timestamp,
    details: { endpoint: "Showcase", incomingMessageId: id, outgoingMessageId: id, attemptCount: "1" } });
  search("flow");
  await respond(1, { sources: [], fragments: [operation(marker), operation("other")] });
  await attach({ ...report, events: [{ ...parent, endpointName: "Showcase", messageId: marker, causationId: marker,
    processingOutcome: "sql-dispatched", sqlClaimCount: 1, sqlStatus: "Dispatched" }] });
  expect(screen.getByText(/Ambiguous ID · other/)).toBeTruthy();
  expect(screen.queryByText(/Ambiguous ID · producer/)).toBeNull();
  expect(screen.queryByText(/Missing parent processing for producer/)).toBeNull();
  expect(screen.getAllByText(marker)).toHaveLength(2);
});

it("clears imported and pending journey files on view changes while retaining the SQL timeline", async () => {
  search("flow");
  await respond(1, timeline("SQL evidence"));
  await attach(report);
  expect(screen.getByText("Stock · retried")).toBeTruthy();
  click("outbox");
  expect(screen.queryByText("Stock · retried")).toBeNull();
  expect(screen.getByText("SQL evidence")).toBeTruthy();

  let finish!: (text: string) => void;
  await attach(null, 200, () => new Promise(resolve => { finish = resolve; }));
  click("sagas");
  await act(async () => finish(JSON.stringify(report)));
  expect(screen.queryByText("Stock · retried")).toBeNull();
  expect(screen.getByLabelText("Choose report")).toBeTruthy();
  click("inbox");
  expect(screen.queryByText("Stock · retried")).toBeNull();
});

it.each(["reserve", "replay"])("matches Showcase %s before Inventory records the attempt", async messageId => {
  fireEvent.change(screen.getByLabelText("Timeline lookup"), { target: { value: "message" } });
  fireEvent.change(screen.getByLabelText("Timeline message ID"), { target: { value: messageId } });
  click("Timeline");
  await respond(1, { sources: [], fragments: [] });
  const replay = messageId === "replay";
  const showcase = { invoice: "flow", messageId: "root", command: "reserve", recovery: replay ? "replay" : null,
    deadLetter: replay, sent: replay, settled: replay, invoices: 1, receipts: 1, exportedAt: child.timestamp };
  const events = replay ? [{ ...child, endpointName: "Inventory", processingOutcome: "reservation-failed" }] : [];
  const snapshot = { identifiersIncluded: true, showcase, events, gaps: [] };
  await attach(snapshot);
  expect(screen.getByText("Inventory · Confirmed reservations 0")).toBeTruthy();
  if (replay) expect(screen.getByText(/Replay replay · send acknowledged · original settled/)).toBeTruthy();

  const field = replay ? "recovery" : "command";
  await attach({ ...snapshot, showcase: { ...showcase, [field]: messageId + " " } });
  expect(screen.getByRole("alert")).toBeTruthy();
  expect(screen.queryByText(/Confirmed reservations/)).toBeNull();
});

it("measures retained dispatches across refreshes and resets after missing SQL", async () => {
  click("health");
  const observedUtc = "2026-01-02T03:04:05.1234567+00:00";
  const row = { endpointName: "A & B", backlog: 4, backlogMessageId: "pending", expiredClaims: 1,
    expiredMessageId: "expired+", oldestEligibleSeconds: 120, retries: 0, quarantined: 0 };
  const sql = { observedUtc, endpoints: [row], overdueSagas: 0 };
  await respond(1, { sql });
  expect(screen.getByText("Rate unknown")).toBeTruthy();
  expect(screen.getByText("2 min")).toBeTruthy();
  for (const [label, id] of [["backlog (4)", "pending"], ["expired claims (1)", "expired%2B"]]) {
    fireEvent.click(screen.getByLabelText("A & B " + label));
    expect(fetch).toHaveBeenLastCalledWith("/api/tooling/outbox?endpoint=A+%26+B&messageId=" + id, expect.anything());
    click("← Back to snapshot");
  }
  click("Refresh");
  expect(fetch).toHaveBeenLastCalledWith("/api/tooling/health?since=" + encodeURIComponent(observedUtc), expect.anything());
  const second = "2026-01-02T03:04:35.3234567+00:00";
  await respond(4, { sql: { ...sql, observedUtc: second, intervalSeconds: 30.2, endpoints: [
    { ...row, oldestEligibleSeconds: 30.3, intervalDispatches: 0 },
    { ...row, endpointName: "Recent", oldestEligibleSeconds: 30.1, intervalDispatches: 0 }
  ] } });
  expect(screen.getByText("No progress")).toBeTruthy();
  expect(screen.getByText("0/min")).toBeTruthy();
  expect(screen.getByText(/0 sent.*0\/min/)).toBeTruthy();
  click("Refresh");
  expect(fetch).toHaveBeenLastCalledWith("/api/tooling/health?since=" + encodeURIComponent(second), expect.anything());
  await respond(5, { sql: { ...sql, observedUtc: "2026-01-02T03:05:05.3234567Z", intervalSeconds: 30, endpoints: [{ ...row, backlog: 0,
    expiredClaims: 0, oldestEligibleSeconds: null, intervalDispatches: 3, quarantined: 1, quarantinedMessageId: "held" }] } });
  expect(screen.getByText(/3 sent.*6\/min/)).toBeTruthy();
  expect(screen.getByText("None")).toBeTruthy();
  expect(screen.queryByText("No progress")).toBeNull();
  click("Refresh");
  await respond(6, { sql: null });
  click("Refresh");
  expect(fetch).toHaveBeenLastCalledWith("/api/tooling/health", expect.anything());
  await respond(7, { sql: { ...sql, endpoints: [{ ...row, expiredClaims: null, oldestEligibleSeconds: null }] } });
  expect(screen.getAllByText("Unknown")).toHaveLength(2);
  expect(screen.getByText("Rate unknown")).toBeTruthy();
});
