import React, { FormEvent, useEffect, useMemo, useState } from "react";
import {
  getJson,
  InboxRecord,
  MessageTimeline,
  OutboxRecord,
  SagaRecord,
  ToolingRecord
} from "./api";
import { Journey } from "./Journey";
import { DeadLetterSample } from "./DeadLetterSample";
import { useLatestRequest } from "./useLatestRequest";
import { SharedCatalog } from "./SharedCatalog";
import { Catalog } from "./Catalog";
import { QuarantineRisk } from "./QuarantineRisk";
import { Health } from "./Health";
import { Searches, stateLabel, useSearchLocation, availableViews } from "./Searches";
import "./styles.css";

export type Session = {
  environment: string;
  endpoint?: string;
  role?: string;
  canPeek: boolean;
  sharedCatalog?: boolean;
  bindings?: { sqlEnvironment?: string | null; sagaOwner?: string | null; brokerEnvironment?: string | null } | null;
};

export function App({ session }: { session?: Session }) {
  const { view, filters, navigate } = useSearchLocation(session);
  const [lookup, setLookup] = useState("correlation");
  const [timelineQuery, setTimelineQuery] = useState("");
  const [submitted, setSubmitted] = useState({ lookup, query: "" });
  const correlation = submitted.lookup === "correlation" ? submitted.query : "";
  const [timeline, setTimeline] = useState<MessageTimeline | null>(null);
  const [error, setError] = useState<string | null>(null);

  const title = useMemo(() => view.charAt(0).toUpperCase() + view.slice(1), [view]);

  const search = useLatestRequest();

  async function searchTimeline(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    const query = timelineQuery;
    if (!query.trim()) {
      return;
    }

    const signal = search.start();
    setSubmitted({ lookup, query });
    setTimeline(null);
    setError(null);
    try {
      const result = await getJson<MessageTimeline>(`/api/tooling/timeline/${lookup}/${encodeURIComponent(query)}`, signal);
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
          {availableViews(session).map((name) => (
            <button
              className={name === view ? "active" : ""}
              key={name}
              onClick={() => navigate(name)}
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
          {view !== "catalog" && !session?.endpoint && <form className="timeline-search" onSubmit={searchTimeline}>
            <select aria-label="Timeline lookup" value={lookup} onChange={event => setLookup(event.target.value)}>
              <option value="correlation">Correlation</option>
              <option value="message">Message</option>
            </select>
            <input
              aria-label={lookup === "message" ? "Timeline message ID" : "Correlation id"}
              onChange={(event) => setTimelineQuery(event.target.value)}
              placeholder={lookup === "message" ? "Message ID" : "Correlation id"}
              value={timelineQuery}
            />
            <button type="submit">Timeline</button>
          </form>}
        </header>

        {view === "catalog" ? (session?.endpoint
          ? <SharedCatalog filters={filters} environment={session.environment} />
          : <Catalog filters={filters} bindings={session?.bindings} />) : <>
          {error && <div className="notice">{error}</div>}

          {view === "health"
            ? <Health records={(path, heading) => <RecordResults local={!session?.endpoint} key={path} path={path} title={heading} />}
                timeline={result => <TimelineView timeline={result} />} />
            : <>
                <Searches key={view + filters} view={view} filters={filters} navigate={navigate} session={session} />
                <RecordResults local={!session?.endpoint} key={view + "?" + filters} path={filters.size ? view + "?" + filters : view}
                  title={title} canExport={!session?.endpoint || session.role === "Administrator"} />
              </>}
          {timeline && !session?.endpoint && <Journey key={view} timeline={timeline} {...submitted} />}
          <div className="comparison">
            {timeline && <TimelineView timeline={timeline} />}
            {view !== "health" && session?.canPeek !== false && <DeadLetterSample key={correlation} correlation={correlation} />}
          </div>
        </>}
      </section>
    </main>
  );
}

function RecordResults({ path, title, canExport, local }: { local: boolean; path: string; title: string; canExport?: boolean }) {
  const [cursor, setCursor] = useState("");
  const page = cursor ? path + (path.includes("?") ? "&" : "?") + new URLSearchParams({ cursor }) : path;
  return <RecordPage local={local} key={page} page={page} title={title} canExport={canExport} first={!cursor} go={setCursor} />;
}

function RecordPage({ local, page, title, canExport, first, go }: {
  local: boolean; page: string; title: string; canExport?: boolean; first: boolean; go: (cursor: string) => void;
}) {
  const [next, setNext] = useState("");
  const [records, setRecords] = useState<ToolingRecord[]>([]);
  const [selected, setSelected] = useState<ToolingRecord | null>(null);
  const [error, setError] = useState<string | null>(null);

  useEffect(() => {
    const controller = new AbortController();
    const { signal } = controller;
    getJson<ToolingRecord[]>(`/api/tooling/${page}`, signal, headers => {
      if (!signal.aborted) setNext(headers.get("X-MiniBus-Next-Cursor") ?? "");
    })
      .then(result => { if (!signal.aborted) setRecords(result); })
      .catch((reason: Error) => { if (!signal.aborted) setError(reason.message); });
    return () => controller.abort();
  }, [page]);

  return (
    <>
      {error && <div className="notice">{error}</div>}
      <div className="search-actions">
        {!first && <button onClick={() => go("")}>First page</button>}
        {next && <><span>Results truncated</span><button onClick={() => go(next)}>Next page</button></>}
        {canExport && !error && <a href={`/api/tooling/export/${page}`} download={title + ".json"}>Export page · redacted JSON</a>}
      </div>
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
          {selected ? <RecordDetail local={local} record={selected} /> : <p>Select a record to inspect details.</p>}
        </section>
      </div>
    </>
  );
}

function RecordDetail({ local, record }: { local: boolean; record: ToolingRecord }) {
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
        {local && record.statusName === "Quarantined" && <QuarantineRisk key={record.id} record={record} />}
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
      {timeline.isTruncated && <p>Timeline truncated. Showing the latest matches.</p>}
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
      {timeline.fragments.map((fragment, index) => (
        <article key={index}>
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
    return record.id;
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
