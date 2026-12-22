import { FormEvent, useState } from "react";
import { useLatestRequest } from "./useLatestRequest";

type DeadLetter = {
  messageId: string;
  correlationId: string | null;
  enqueuedUtc: string;
  sequenceNumber: string;
  messageIdentity: string | null;
};

export function DeadLetterSample({ correlation, target }: { correlation: string; target?: { name: string; topic: string | null } }) {
  const [subscription, setSubscription] = useState(!!target?.topic);
  const [messages, setMessages] = useState<DeadLetter[] | null>(null);
  const [error, setError] = useState("");
  const [loading, setLoading] = useState(false);
  const request = useLatestRequest();

  function clear() {
    request.cancel();
    setMessages(null);
    setError("");
    setLoading(false);
  }

  async function peek(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    const query = new URLSearchParams();
    new FormData(event.currentTarget).forEach((value, key) => query.set(key, String(value).trim()));
    const signal = request.start();
    setMessages(null);
    setError("");
    setLoading(true);
    try {
      const response = await fetch(`/api/tooling/dead-letters?${query}`, { signal });
      if (!response.ok) {
        const problem = response.headers.get("content-type")?.startsWith("application/problem+json")
          ? await response.json() : null;
        if (!signal.aborted) setError(problem?.detail || "Check access and server configuration.");
        return;
      }
      const result: DeadLetter[] = await response.json();
      if (!signal.aborted) setMessages(result);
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
        {messages && <>
          <p>{messages.length === 0 ? "No messages returned." : `Sample size: ${messages.length}.`}
            {correlation && (messages.some(matches)
              ? ` Highlighting matches for ${correlation}.`
              : ` No match for ${correlation} in this sample.`)}</p>
          {messages.map(message => (
            <article key={message.sequenceNumber} className={matches(message) ? "match" : ""}>
              {matches(message) && <strong>Correlation match</strong>}
              <strong>{message.messageId}</strong>
              {message.messageIdentity && <span>{message.messageIdentity}</span>}
              <span>Correlation ID · {message.correlationId || "Unavailable"}</span>
              <time>Enqueued · {message.enqueuedUtc}</time>
              <span>Sequence · {message.sequenceNumber}</span>
            </article>
          ))}
        </>}
      </div>
    </section>
  );
}
