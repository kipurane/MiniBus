import React, { useState } from "react";
import { MessageTimeline } from "./api";
import { useLatestRequest } from "./useLatestRequest";

type Step = {
  operation?: string;
  timestamp: string;
  endpointName: string;
  messageId: string;
  correlationId?: string;
  causationId?: string;
  processingOutcome: string;
  retryAttempt?: number;
  delayedRetryAttempt?: number;
  sqlClaimCount?: number;
  sqlStatus?: string;
};

type Showcase = {
  invoice: string;
  messageId: string;
  command: string | null;
  invoices: number;
  receipts: number;
  deadLetter: boolean;
  recovery: string | null;
  sent: boolean;
  settled: boolean;
  exportedAt: string;
};

type Report = { identifiersIncluded: boolean; events: Step[]; gaps: string[]; showcase?: Showcase };
type Search = { lookup: string; query: string; timeline: MessageTimeline };

const outcomes = new Set(["started", "completed", "retried", "delayed-retry-scheduled", "skipped-duplicate",
  "failed", "dead-lettered", "saga-invoked", "saga-completed", "handler-invoked", "outbox-committed",
  "sql-created", "sql-dispatched"]);

function id(value: unknown) {
  return typeof value === "string" && value.trim().length > 0 && value.length <= 1024;
}

function count(value: number) {
  return Number.isSafeInteger(value) && value >= 0;
}

function date(value: string) {
  if (!id(value) || !/^\d{4}-\d\d-\d\dT[0-2]\d:\d\d:\d\d(?:\.\d{1,7})?(?:Z|[+-]\d\d:\d\d)$/.test(value)
    || !Number.isFinite(Date.parse(value))) return false;
  const day = value.slice(0, 10);
  return value.slice(11, 13) < "24" && new Date(day).toISOString().startsWith(day);
}

const statuses = new Set(["Pending", "Claimed", "Dispatched", "Failed", "RetryScheduled", "RetryDue",
  "ExpiredClaim", "Quarantined"]);

function validSqlFields(e: Step) {
  if (e.processingOutcome !== "sql-created" && e.processingOutcome !== "sql-dispatched")
    return e.sqlStatus == null && e.sqlClaimCount == null;
  return e.sqlStatus && statuses.has(e.sqlStatus) && e.sqlClaimCount != null && count(e.sqlClaimCount)
    && e.retryAttempt == null && e.delayedRetryAttempt == null
    && (e.processingOutcome !== "sql-dispatched" || e.sqlStatus === "Dispatched");
}

function validShowcase(s: Showcase) {
  return id(s.invoice) && id(s.messageId) && date(s.exportedAt) && count(s.invoices) && count(s.receipts)
    && [s.deadLetter, s.sent, s.settled].every(value => typeof value === "boolean")
    && [s.command, s.recovery].every(value => value === null || id(value))
    && (!s.sent || (s.deadLetter && s.recovery && s.command)) && (!s.settled || s.sent);
}

function parse(text: string, { lookup, query }: Search) {
  const report: Report = JSON.parse(text);
  const { events, showcase, gaps } = report;
  if (report.identifiersIncluded !== true || !Array.isArray(events) || events.length > 500
    || !Array.isArray(gaps) || gaps.length > 50 || !gaps.every(id)
    || (showcase !== undefined && !validShowcase(showcase))) throw Error();

  for (const e of events) {
    if (!date(e.timestamp) || !id(e.endpointName) || !id(e.messageId)
      || !validSqlFields(e) || ![e.correlationId, e.causationId].every(value => value == null || id(value))
      || ![e.retryAttempt, e.delayedRetryAttempt].every(value => value == null || count(value)))
      throw Error();
    if (showcase) {
      if (e.endpointName !== "Inventory" || e.correlationId !== showcase.invoice || !showcase.command
        || !["reservation-failed", "reserved"].includes(e.processingOutcome)
        || !(e.messageId === showcase.command && e.causationId === showcase.messageId
          || e.messageId === showcase.recovery && e.causationId === showcase.command)) throw Error();
    } else if (!outcomes.has(e.processingOutcome)) throw Error();
  }
  const matches = lookup === "message"
    ? events.some(e => e.messageId === query) || showcase?.messageId === query
      || showcase?.command === query || showcase?.recovery === query
    : events.some(e => e.correlationId === query) || showcase?.invoice === query;
  if (!matches) throw Error();
  return report;
}

function observations(report: Report, timeline: MessageTimeline) {
  const warnings = new Set(report.gaps);
  const steps = report.events.map(({ operation, ...step }): Step => step);
  const processed = new Set(steps.filter(s => !s.processingOutcome.startsWith("sql-")).map(s => s.messageId));
  for (const { details } of timeline.fragments) {
    if (details?.messageId) processed.add(details.messageId);
  }
  const operations = new Map<string, string>();
  for (const row of timeline.fragments) {
    const d = row.details;
    if (!d?.endpoint || !(d.outgoingMessageId || d.messageId)) continue;
    if (d.outgoingMessageId && d.id) {
      const prior = operations.get(d.outgoingMessageId);
      if (prior && prior !== d.id) warnings.add("Ambiguous ID · " + d.outgoingMessageId + " has multiple outbox operations.");
      operations.set(d.outgoingMessageId, d.id);
    }
    steps.push({ operation: d.outgoingMessageId ? row.title : undefined, timestamp: row.timestamp, endpointName: d.endpoint, messageId: d.outgoingMessageId || d.messageId,
      causationId: d.incomingMessageId, correlationId: d.correlationId, processingOutcome: "SQL · " + row.kind,
      sqlClaimCount: d.attemptCount ? Number(d.attemptCount) : undefined });
    if (d.status === "Dispatched" && !processed.has(d.outgoingMessageId))
      warnings.add("Consumer processing missing for " + d.outgoingMessageId);
  }
  if (timeline.isTruncated) warnings.add("SQL timeline truncated.");
  if (!timeline.fragments.length) warnings.add("No SQL timeline matches.");
  const identities = new Map<string, Map<string, string>>();
  for (const step of steps) {
    const { messageId, correlationId, endpointName, processingOutcome } = step;
    // SqlMiniBusOutboxWriter fills the required incoming column with the producer ID.
    if (step.sqlClaimCount != null && messageId === step.causationId && /^producer:[a-f0-9]{32}$/.test(messageId))
      step.causationId = undefined;
    const { causationId } = step;
    if (causationId && !processed.has(causationId)) warnings.add("Missing parent processing for " + causationId);
    if ((step.sqlClaimCount ?? 0) > 1) warnings.add("Possible replay · multiple claims do not prove multiple sends.");
    const keys = identities.get(messageId) ?? new Map<string, string>();
    identities.set(messageId, keys);
    const role = processingOutcome.startsWith("sql-") || step.sqlClaimCount != null
      ? "producer" : "consumer";
    for (const [key, value] of [["parent", causationId], ["correlation", correlationId], [role, endpointName]] as const) {
      if (!value) continue;
      if ((keys.has(key) && keys.get(key) !== value) || causationId === messageId)
        warnings.add("Ambiguous ID · " + messageId + " has conflicting links or multiple endpoints.");
      keys.set(key, value);
    }
  }
  return { warnings: [...warnings], steps: steps.sort((a, b) => Date.parse(a.timestamp) - Date.parse(b.timestamp)) };
}

export function Journey(search: Search) {
  const read = useLatestRequest();
  const [report, setReport] = useState<Report>();
  const [error, setError] = useState(false);

  async function load(file?: File) {
    const signal = read.start();
    setReport(undefined);
    setError(false);
    if (!file) return;
    try {
      if (file.size > 4 * 1024 * 1024) throw Error();
      const text = await file.text();
      if (!signal.aborted) setReport(parse(text, search));
    } catch {
      if (!signal.aborted) setError(true);
    }
  }

  return <section className="journey" aria-label="Message journey">
    <h2>Message journey</h2>
    <p>Compare {search.lookup} <code>{search.query}</code> with a trusted diagnostics or Showcase export from the same
      environment. Include IDs. Files stay in this tab.</p>
    <label className="import">{report ? "Replace report" : "Choose report"}<input type="file" accept=".json" onChange={event => {
      void load(event.target.files?.[0]);
      event.target.value = "";
    }} /></label>
    {error && <p role="alert">Choose a matching report with identifiers, up to 4 MiB and 500 events.</p>}
    {report && <>
      <button onClick={() => void load()}>Clear report</button>
      <Evidence report={report} timeline={search.timeline} />
    </>}
  </section>;
}

function Evidence({ report, timeline }: { report: Report; timeline: MessageTimeline }) {
  const { steps, warnings } = observations(report, timeline);
  const s = report.showcase;
  return <>
    {s && <div className="effects">
      <strong>Showcase · exported {s.exportedAt}</strong>
      <p>Billing · Invoices {s.invoices} · Receipt commands dispatched {s.receipts}</p>
      <p>Inventory · Confirmed reservations {report.events.filter(e => e.processingOutcome === "reserved").length}</p>
      {s.deadLetter && <p>Dead letter · {s.command} {s.recovery && <>→ Replay {s.recovery} · {s.sent
        ? "send acknowledged" : "send unconfirmed"} · {s.settled ? "original settled" : "settlement unconfirmed"}</>}</p>}
    </div>}
    <p>{s ? "Showcase" : "Diagnostics"} · {report.events.length} events plus current SQL records.
      Sources can overlap. Dispatch alone cannot confirm a business effect.
      {!s && " Processing completion leaves broker settlement unknown when the host owns settlement."}</p>
    {!!warnings.length && <ul>{warnings.map(w => <li key={w}>{w}</li>)}</ul>}
    <ol>{steps.map((step, index) => <li key={index}>
      <time>{step.timestamp}</time>
      <div><strong>{step.endpointName} · {step.processingOutcome}</strong>
        {step.retryAttempt != null && <> · retry {step.retryAttempt}</>}
        {step.delayedRetryAttempt != null && <> · delayed retry {step.delayedRetryAttempt}</>}
        {step.sqlClaimCount != null && <> · Claims {step.sqlClaimCount} {step.sqlStatus}</>}
        {step.operation && <div>{step.operation}</div>}
        <div>{step.causationId && <><code>{step.causationId}</code> → </>}<code>{step.messageId}</code></div>
      </div>
    </li>)}</ol>
  </>;
}
