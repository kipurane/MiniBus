import React, { FormEvent, useEffect, useMemo, useState } from "react";
import {
  getJson,
  InboxRecord,
  MessageTimeline,
  OutboxRecord,
  SagaRecord,
  ToolingRecord
} from "./api";
import { DeadLetterSample } from "./DeadLetterSample";
import { useLatestRequest } from "./useLatestRequest";
import { Health } from "./Health";
import "./styles.css";

type ViewName = "inbox" | "outbox" | "sagas" | "health";

const views: ViewName[] = ["inbox", "outbox", "sagas", "health"];

export type Session = {
  environment: string;
  endpoint?: string;
  role?: string;
  canPeek: boolean;
};

export function App({ session }: { session?: Session }) {
  const [view, setView] = useState<ViewName>("inbox");
  const [timelineQuery, setTimelineQuery] = useState("");
  const [correlation, setCorrelation] = useState("");
  const [timeline, setTimeline] = useState<MessageTimeline | null>(null);
  const [error, setError] = useState<string | null>(null);

  const title = useMemo(() => view.charAt(0).toUpperCase() + view.slice(1), [view]);

  const search = useLatestRequest();

  async function searchTimeline(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    const query = timelineQuery.trim();
    if (!query) {
      return;
    }

    const signal = search.start();
    setCorrelation(query);
    setTimeline(null);
    setError(null);
    try {
      const result = await getJson<MessageTimeline>(`/api/tooling/timeline/correlation/${encodeURIComponent(query)}`, signal);
      if (!signal.aborted) {
        setTimeline(result);
      }
    } catch (reason) {
      if (!signal.aborted) {
        setError(reason instanceof Error ? reason.message : "Timeline request failed.");
      }
    }
  }

  return (
    <main className="shell">
      <aside className="sidebar">
        <div className="brand">MiniBus</div>
        {session && <div className="scope">
          <strong>{session.environment}</strong>
          {session.endpoint && <span>{session.endpoint} · {session.role}</span>}
        </div>}
        <nav aria-label="Tooling views">
          {views.filter(name => !session?.endpoint || name === "inbox" || name === "outbox").map((name) => (
            <button
              className={name === view ? "active" : ""}
              key={name}
              onClick={() => setView(name)}
              type="button"
            >
              {name}
            </button>
          ))}
        </nav>
      </aside>

      <section className="workspace">
        <header className="toolbar">
          <div>
            <p className="eyebrow">Read-only operational tooling</p>
            <h1>{title}</h1>
          </div>
          {!session?.endpoint && <form className="timeline-search" onSubmit={searchTimeline}>
            <input
              aria-label="Correlation id"
              onChange={(event) => setTimelineQuery(event.target.value)}
              placeholder="Correlation id"
              value={timelineQuery}
            />
            <button type="submit">Timeline</button>
          </form>}
          {session?.role === "Administrator" && view === "outbox" &&
            <a href="/api/tooling/export/outbox" download="outbox.json">Export latest 100 · redacted JSON</a>}
        </header>

        {error && <div className="notice">{error}</div>}

        {view === "health"
          ? <Health records={(path, heading) => <RecordResults key={path} path={path} title={heading} />}
              timeline={result => <TimelineView timeline={result} />} />
          : <RecordList key={view} view={view} title={title} />}
        <div className="comparison">
          {timeline && <TimelineView timeline={timeline} />}
          {view !== "health" && session?.canPeek !== false && <DeadLetterSample key={correlation} correlation={correlation} />}
        </div>
      </section>
    </main>
  );
}

function RecordList({ view, title }: { view: ViewName; title: string }) {
  const [status, setStatus] = useState("");
  return (
    <>
      {view === "outbox" && (
        <label className="outbox-filter">
          Recovery state
          <select value={status} onChange={event => setStatus(event.target.value)}>
            <option value="">All states</option>
            {["Pending", "Claimed", "RetryScheduled", "RetryDue", "ExpiredClaim", "Quarantined", "Dispatched", "Failed"]
              .map(state => <option key={state} value={state}>{stateLabel(state)}</option>)}
          </select>
        </label>
      )}
      <RecordResults key={status} title={title} path={status ? `${view}?status=${status}` : view} />
    </>
  );
}

function stateLabel(state: string) {
  return state.replace(/([a-z])([A-Z])/g, (_, end, start) => end + " " + start.toLowerCase());
}

function RecordResults({ path, title }: { path: string; title: string }) {
  const [records, setRecords] = useState<ToolingRecord[]>([]);
  const [selected, setSelected] = useState<ToolingRecord | null>(null);
  const [error, setError] = useState<string | null>(null);

  useEffect(() => {
    const controller = new AbortController();
    const { signal } = controller;
    getJson<ToolingRecord[]>(`/api/tooling/${path}`, signal)
      .then(result => { if (!signal.aborted) setRecords(result); })
      .catch((reason: Error) => { if (!signal.aborted) setError(reason.message); });
    return () => controller.abort();
  }, [path]);

  return (
    <>
      {error && <div className="notice">{error}</div>}
      <div className="content">
        <section className="list" aria-label={`${title} records`}>
          {records.map((record, index) => (
            <button aria-pressed={selected === record} key={recordKey(record, index)} onClick={() => setSelected(record)} type="button">
              <strong>{recordTitle(record)}</strong>
              <span>{recordSubtitle(record)}</span>
            </button>
          ))}
        </section>

        <section className="detail">
          {selected ? <RecordDetail record={selected} /> : <p>Select a record to inspect details.</p>}
        </section>
      </div>
    </>
  );
}

function RecordDetail({ record }: { record: ToolingRecord }) {
  if (isOutbox(record)) {
    return (
      <>
        <h2>{stateLabel(record.statusName)}</h2>
        <dl className="recovery">
          <dt>Endpoint</dt><dd>{record.endpointName}</dd>
          <dt>Attempts</dt><dd>{record.attemptCount}</dd>
          <dt>Next retry</dt><dd>{record.nextAttemptUtc ?? "—"}</dd>
          <dt>Quarantined</dt><dd>{record.quarantinedUtc ?? "—"}</dd>
          <dt>Claim age</dt><dd>{record.claimAge ?? "—"}</dd>
          <dt>Claim expired</dt><dd>{record.claimAge == null ? "—" : record.claimExpired == null ? "Unknown" : record.claimExpired ? "Yes" : "No"}</dd>
          <dt>Failure</dt><dd>{record.lastErrorSummary ?? "—"}</dd>
        </dl>
        <details><summary>Full record</summary><pre>{JSON.stringify(record, null, 2)}</pre></details>
      </>
    );
  }
  return <pre>{JSON.stringify(record, null, 2)}</pre>;
}

function TimelineView({ timeline }: { timeline: MessageTimeline }) {
  return (
    <section className="timeline">
      <h2>Timeline</h2>
      <div className="source-row">
        {timeline.sources.map((source) => (
          <span
            className={source.isAvailable ? "source available" : "source unavailable"}
            key={source.source}
            title={source.reason ?? undefined}
          >
            {source.source}
          </span>
        ))}
      </div>
      {timeline.fragments.map((fragment) => (
        <article key={`${fragment.source}-${fragment.timestamp}-${fragment.title}`}>
          <time>{fragment.timestamp}</time>
          <strong>{fragment.title}</strong>
          <span>{fragment.kind}</span>
        </article>
      ))}
    </section>
  );
}

function recordKey(record: ToolingRecord, index: number): string {
  if (isInbox(record)) {
    return JSON.stringify([record.endpointName, record.messageId]);
  }

  if (isOutbox(record)) {
    return record.outgoingMessageId;
  }

  return `${record.correlationId}-${index}`;
}

function recordTitle(record: ToolingRecord): string {
  if (isInbox(record)) {
    return record.messageId;
  }

  if (isOutbox(record)) {
    return record.outgoingMessageId;
  }

  return record.correlationId;
}

function recordSubtitle(record: ToolingRecord): string {
  if (isInbox(record)) {
    return record.endpointName;
  }

  if (isOutbox(record)) {
    const expiry = record.claimAge != null && record.claimExpired == null ? " · expiry unknown" : "";
    return `${stateLabel(record.statusName)} · ${record.endpointName} · Attempts ${record.attemptCount}${expiry}`;
  }

  return `${record.status} · ${record.dataType}`;
}

function isInbox(record: ToolingRecord): record is InboxRecord {
  return "processedUtc" in record;
}

function isOutbox(record: ToolingRecord): record is OutboxRecord {
  return "outgoingMessageId" in record;
}
