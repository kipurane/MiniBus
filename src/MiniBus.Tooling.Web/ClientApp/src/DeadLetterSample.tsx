import { FormEvent, useState } from "react";
import { useLatestRequest } from "./useLatestRequest";

type DeadLetter = {
  messageId: string;
  correlationId: string | null;
  enqueuedUtc: string;
  sequenceNumber: string;
  messageIdentity: string | null;
};

type Investigation = {
  entity: string;
  topic: string | null;
  observedUtc: string;
  limit: number;
  depth: { count: number; observedUtc: string } | null;
  messages: DeadLetter[];
  groups: {
    count: number;
    reason: string;
    messageType: string | null;
    enqueuedByHourUtc: Record<string, number>;
    missingEnqueueCount: number;
    samples: {
      sequenceNumber: string;
      deliveryCount: number | null;
      traceId: string | null;
      traceLink: string | null;
    }[];
  }[];
};

function utc(value: string) {
  return value.slice(0, 19).replace("T", " ") + " UTC";
}

function FailureGroups({ report }: { report: Investigation }) {
  const { topic, entity, observedUtc, limit, depth, groups } = report;
  return <div className="failure-groups">
    <strong>{topic ? `Subscription · ${topic} / ${entity}` : `Queue · ${entity}`}</strong>
    <div>Peek · {utc(observedUtc)} · Limit {limit}</div>
    <div>DLQ depth · {depth ? `${depth.count} (inventory at ${utc(depth.observedUtc)})` : "Unknown"}</div>
    {groups.length > 0 && <h3>Failure groups</h3>}
    {groups.map(group => <details key={JSON.stringify([group.reason, group.messageType])}>
      <summary><b>{group.count}</b> {group.messageType || "Unknown contract"} · {group.reason.replace(/([a-z])([A-Z])/g, "$1 $2")}</summary>
      <h4>Enqueued by hour (UTC)</h4>
      {Object.entries(group.enqueuedByHourUtc).map(([hour, count]) =>
        <div key={hour}>{hour.slice(0, 13).replace("T", " ")}:00 · {count}</div>)}
      {group.missingEnqueueCount > 0 && <div>Unknown time · {group.missingEnqueueCount}</div>}
      <h4>Representative messages</h4>
      {group.samples.map(item => <div key={item.sequenceNumber}>
        Sequence {item.sequenceNumber} · Deliveries {item.deliveryCount ?? "unknown"} · Trace{" "}
        {item.traceLink ? <a href={item.traceLink} target="_blank" rel="noreferrer">{item.traceId}</a>
          : item.traceId ?? "unavailable"}
      </div>)}
    </details>)}
  </div>;
}

export function DeadLetterSample({ correlation, target }: { correlation: string; target?: { name: string; topic: string | null } }) {
  const [subscription, setSubscription] = useState(!!target?.topic);
  const [report, setReport] = useState<Investigation | null>(null);
  const messages = report?.messages;
  const [error, setError] = useState("");
  const [loading, setLoading] = useState(false);
  const request = useLatestRequest();

  function clear() {
    request.cancel();
    setReport(null);
    setError("");
    setLoading(false);
  }

  async function peek(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    const query = new URLSearchParams();
    new FormData(event.currentTarget).forEach((value, key) => query.set(key, String(value).trim()));
    const signal = request.start();
    setReport(null);
    setError("");
    setLoading(true);
    try {
      const response = await fetch(`/api/tooling/dead-letters?${query}&groups=true`, { signal });
      if (!response.ok) {
        const problem = response.headers.get("content-type")?.startsWith("application/problem+json")
          ? await response.json() : null;
        if (!signal.aborted) setError(problem?.detail || "Check access and server configuration.");
        return;
      }
      const result: Investigation = await response.json();
      if (!signal.aborted) setReport(result);
    } catch {
      if (!signal.aborted) setError("Could not load the sample.");
    } finally {
      if (!signal.aborted) setLoading(false);
    }
  }

  const matches = (message: DeadLetter) => correlation !== "" && message.correlationId === correlation;
  return (
    <section className="timeline peek" aria-label="Dead-letter sample">
      <h2>Dead-letter sample</h2>
      <p>Peek at one destination. This sample can miss messages and cannot confirm delivery.</p>
      <form onSubmit={peek} onChange={clear}>
        <label>Destination
          <select value={subscription ? "subscription" : "queue"}
            onChange={event => setSubscription(event.target.value === "subscription")}>
            <option value="queue">Queue</option>
            <option value="subscription">Subscription</option>
          </select>
        </label>
        {subscription ? <>
          <label>Topic<input name="topic" defaultValue={target?.topic ?? ""} required /></label>
          <label>Subscription<input name="subscription" defaultValue={target?.topic ? target.name : ""} required /></label>
        </> : <label key="queue">Queue name<input name="queue" defaultValue={target?.topic ? "" : target?.name} required /></label>}
        <label>Limit<input name="limit" type="number" min="1" max="100" defaultValue="20" required /></label>
        <button type="submit">Peek</button>
      </form>
      <div role="status">
        {loading && <p>Loading sample…</p>}
        {error && <p className="notice">Sample unavailable. {error}</p>}
        {report && messages && <>
          <p>{messages.length === 0 ? "No messages returned. Sample size: 0." : `Sample size: ${messages.length}.`}
            {correlation && (messages.some(matches)
              ? ` Highlighting matches for ${correlation}.`
              : ` No match for ${correlation} in this sample.`)}</p>
          <FailureGroups report={report} />
          {messages.map(message => (
            <article key={message.sequenceNumber} className={matches(message) ? "match" : ""}>
              {matches(message) && <strong>Correlation match</strong>}
              <strong>{message.messageId}</strong>
              {message.messageIdentity && <span>{message.messageIdentity}</span>}
              <span>Correlation ID · {message.correlationId || "Unavailable"}</span>
              <time>Enqueued · {message.enqueuedUtc.startsWith("0001-01-01") ? "Unknown" : message.enqueuedUtc}</time>
              <span>Sequence · {message.sequenceNumber}</span>
            </article>
          ))}
        </>}
      </div>
    </section>
  );
}
