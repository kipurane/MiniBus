import { ReactNode, useEffect, useRef, useState } from "react";
import { getJson, MessageTimeline } from "./api";
import { DeadLetterSample } from "./DeadLetterSample";

type Dispatch = {
  endpointName: string; backlog: number; lastDispatchUtc: string | null;
  backlogMessageId: string | null; oldestEligibleSeconds: number | null;
  expiredClaims: number | null; expiredMessageId: string | null; intervalDispatches: number | null;
  retries: number; retryMessageId: string | null; quarantined: number; quarantinedMessageId: string | null;
};
type Entity = {
  name: string; topic: string | null; activeMessageCount: number | null; deadLetterMessageCount: number | null;
};
type Processing = {
  endpointName: string; failures: number | null; failedMessageId: string | null;
  retries: number | null; retryMessageId: string | null;
};
type Snapshot = {
  sql: { observedUtc: string; intervalSeconds: number | null; endpoints: Dispatch[]; overdueSagas: number; overdueCorrelationId: string | null } | null;
  broker: { observedUtc: string; isTruncated?: boolean; entities: Entity[] } | null;
  processing: { observedUtc: string; isStale: boolean; endpoints: Processing[] } | null;
};

function age(row: Dispatch) {
  const seconds = row.oldestEligibleSeconds;
  if (seconds == null) return row.expiredClaims == null ? "Unknown" : "None";
  if (seconds < 60) return Math.floor(seconds) + " s";
  if (seconds < 3600) return Math.floor(seconds / 60) + " min";
  return Math.floor(seconds / 3600) + " h " + Math.floor(seconds % 3600 / 60) + " min";
}

function Progress({ row, seconds }: { row: Dispatch; seconds: number | null }) {
  const count = row.intervalDispatches;
  if (count == null || !seconds) return <span className="missing">Rate unknown</span>;
  const rate = count * 60 / seconds;
  return <>
    {count === 0 && row.oldestEligibleSeconds != null && row.oldestEligibleSeconds >= seconds
      ? <strong className="no-progress">No progress</strong> : count + " sent"}
    <br />{Number(rate.toFixed(2))}/min
  </>;
}

function stamp(value: string) {
  return new Date(value).toISOString().slice(0, 19).replace("T", " ") + " UTC";
}

// SQL emits UTC with up to seven fractional digits. Keep that precision at the cutoff.
function overdueCutoff(observed: string) {
  const priorDay = new Date(Date.parse(observed) - 86_400_000).toISOString().slice(0, 10);
  return priorDay + observed.slice(10);
}

function Source({ title, time, children }: { title: string; time?: string; children: ReactNode }) {
  return <section>
    <header><h2>{title}</h2>{time && <time dateTime={time}>Observed {stamp(time)}</time>}</header>
    {time ? children : <p className="missing">Unavailable</p>}
  </section>;
}

type Views = {
  records: (path: string, title: string) => ReactNode;
  timeline: (result: MessageTimeline) => ReactNode;
};

export function Health({ records, timeline }: Views) {
  const [mode, setMode] = useState<"manual" | "live" | "paused">("manual");
  const [delay, setDelay] = useState(30);
  const [reading, setReading] = useState(true);
  const [snapshot, setSnapshot] = useState<Snapshot | null>(null);
  const previousSql = useRef<string | undefined>(undefined);
  const [detail, setDetail] = useState<ReactNode>(null);

  useEffect(() => {
    if (!reading) return;
    const controller = new AbortController();
    const { signal } = controller;
    const since = previousSql.current;
    const query = since ? "?" + new URLSearchParams({ since }) : "";
    getJson<Snapshot>("/api/tooling/health" + query, signal)
      .then(data => {
        if (signal.aborted) return;
        previousSql.current = data.sql?.observedUtc;
        setSnapshot(data);
      })
      .catch(() => {
        if (signal.aborted) return;
        previousSql.current = undefined;
        setSnapshot(null);
      })
      .finally(() => { if (!signal.aborted) setReading(false); });
    return () => controller.abort();
  }, [reading]);

  useEffect(() => {
    if (mode !== "live" || reading || detail) return;
    const timer = window.setTimeout(() => setReading(true), delay * 1000);
    return () => window.clearTimeout(timer);
  }, [mode, reading, delay, detail]);

  function toggleMonitoring() {
    const start = mode !== "live";
    setMode(start ? "live" : "paused");
    setReading(start);
  }

  function warning(count: number | null, label: string, open: () => ReactNode) {
    if (count == null) return <span className="missing">Unavailable</span>;
    if (count === 0) return 0;
    return <button aria-label={label + " (" + count + ")"} onClick={() => { setReading(false); setDetail(open()); }}>{count} ↗</button>;
  }

  function outbox(endpoint: string, label: string, count: number | null, id: string | null) {
    if (count == null) return "Unknown";
    if (!id) return count;
    return warning(count, endpoint + " " + label, () => <>
      <h2>Outgoing message · {id}</h2>
      {records("outbox?" + new URLSearchParams({ endpoint, messageId: id }), "Outbox")}
    </>);
  }

  if (detail) return <div className="health">
    <button onClick={() => setDetail(null)}>← Back to snapshot</button>{detail}
  </div>;

  const { sql, broker, processing } = snapshot ?? {};
  return <div className="health">
    <header>
      <span>Choose a highlighted count to inspect an example or peek at dead letters.</span>
      <div className="health-controls">
        <label>Refresh interval{" "}
          <select value={delay} onChange={event => setDelay(Number(event.target.value))}>
            {[10, 30, 60].map(seconds => <option key={seconds} value={seconds}>{seconds} s</option>)}
          </select>
        </label>
        <button onClick={toggleMonitoring}>
          {mode === "live" ? "Pause" : mode === "paused" ? "Resume" : "Start monitoring"}
        </button>
        <button disabled={reading} onClick={() => { if (mode !== "live") setSnapshot(null); setReading(true); }}>Refresh</button>
      </div>
    </header>
    {mode !== "manual" && <span role="status" className="monitor-status" data-live={mode === "live"}>
      {mode === "paused" ? "Monitoring paused" : reading ? "Refreshing…" : "Monitoring active"}
    </span>}
    {!snapshot ? <p role="status">{reading ? "Loading snapshot…" : "Health snapshot unavailable."}</p> : <>
      <Source title="SQL dispatch" time={sql?.observedUtc}>
        {sql && <>
          {sql.endpoints.length ? <>
            <p>{sql.intervalSeconds
              ? "Retained dispatches over " + Number(sql.intervalSeconds.toFixed(1)) + " s"
              : "Refresh after 1–300 seconds to measure dispatch rate."}</p>
            <table>
              <thead><tr><th>Endpoint</th><th>Backlog</th><th>Oldest eligible</th><th>Progress</th><th>Last dispatch</th><th>Expired claims</th><th>Retries</th><th>Quarantined</th></tr></thead>
              <tbody>{sql.endpoints.map(row => <tr key={row.endpointName}>
                <th>{row.endpointName}</th>
                <td>{outbox(row.endpointName, "backlog", row.backlog, row.backlogMessageId)}</td>
                <td>{age(row)}</td>
                <td><Progress row={row} seconds={sql.intervalSeconds} /></td>
                <td>{row.lastDispatchUtc ? stamp(row.lastDispatchUtc) : "None retained"}</td>
                <td>{outbox(row.endpointName, "expired claims", row.expiredClaims, row.expiredMessageId)}</td>
                <td>{outbox(row.endpointName, "dispatch retries", row.retries, row.retryMessageId)}</td>
                <td>{outbox(row.endpointName, "quarantined", row.quarantined, row.quarantinedMessageId)}</td>
              </tr>)}</tbody>
            </table>
            {sql.endpoints.some(row => row.expiredClaims == null) &&
              <p>Claim expiry and eligible age need a matching SQL claim lease for claimed work.</p>}
          </> : <p>No retained operations</p>}
          <p>Overdue sagas · active and idle for at least 24 hours across this schema {" "}
            {warning(sql.overdueSagas, "Overdue sagas", () => <>
              <h2>Saga correlation · {sql.overdueCorrelationId}</h2>
              {records("sagas?" + new URLSearchParams({
                correlationId: sql.overdueCorrelationId!, status: "Active", to: overdueCutoff(sql.observedUtc)
              }), "Saga")}
            </>)}
          </p>
        </>}
      </Source>
      <Source title="Service Bus" time={broker?.observedUtc}>
        {broker?.isTruncated && <p role="status">Broker inventory truncated.</p>}
        {broker && (broker.entities.length ? <table>
          <thead><tr><th>Queue or topic / subscription</th><th>Active</th><th>Dead letters</th></tr></thead>
          <tbody>{broker.entities.map(row => <tr key={JSON.stringify([row.topic, row.name])}>
            <th>{row.topic && row.topic + " / "}{row.name}</th><td>{row.activeMessageCount ?? "Unavailable"}</td>
            <td>{warning(row.deadLetterMessageCount, [row.topic, row.name, "dead letters"].filter(Boolean).join(" "),
              () => <DeadLetterSample correlation="" target={row} />)}</td>
          </tr>)}</tbody>
        </table> : <p>No queues or subscriptions</p>)}
      </Source>
      <Source title="Processing" time={processing?.observedUtc}>
        {processing?.isStale && <p role="status"><strong>Historical counts.</strong>{" "}
          The export was over five minutes old at refresh. Check the telemetry exporter.</p>}
        {processing && (processing.endpoints.length ? <table>
          <thead><tr><th>Endpoint</th><th>Failures</th><th>Retries</th></tr></thead>
          <tbody>{processing.endpoints.map(row => <tr key={row.endpointName}>
            <th>{row.endpointName}</th>
            <td>{warning(row.failures, row.endpointName + " failures",
              () => <Message id={row.failedMessageId!} timeline={timeline} />)}</td>
            <td>{warning(row.retries, row.endpointName + " processing retries",
              () => <Message id={row.retryMessageId!} timeline={timeline} />)}</td>
          </tr>)}</tbody>
        </table> : <p>No processing observations</p>)}
      </Source>
    </>}
  </div>;
}

function Message({ id, timeline }: { id: string; timeline: Views["timeline"] }) {
  const [result, setResult] = useState<MessageTimeline | null>(null);
  const [failed, setFailed] = useState(false);
  useEffect(() => {
    const controller = new AbortController();
    const { signal } = controller;
    getJson<MessageTimeline>("/api/tooling/timeline/message/" + encodeURIComponent(id), signal)
      .then(data => { if (!signal.aborted) setResult(data); })
      .catch(() => { if (!signal.aborted) setFailed(true); });
    return () => controller.abort();
  }, [id]);
  return <><h2>Processing sample · {id}</h2>
    {failed ? "Timeline unavailable" : result ? timeline(result) : "Loading timeline…"}
  </>;
}
