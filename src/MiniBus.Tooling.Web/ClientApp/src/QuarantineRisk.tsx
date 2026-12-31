import { useEffect, useState } from "react";
import { getJson, type OutboxRecord } from "./api";

type Observation = { source: string; atUtc: string };
type Preview = {
  checkedUtc: string;
  outgoingMessageId: string;
  acceptance: Observation | null;
  receivers: { endpoint: string; processedUtc: string | null; effect: Observation | null }[];
};

function evidence(item: Observation | null) {
  return item ? <>Confirmed · {item.source} · <time>{item.atUtc}</time></> : "Unknown";
}

export function QuarantineRisk({ record }: { record: OutboxRecord }) {
  const [preview, setPreview] = useState<Preview | null>();
  useEffect(() => {
    const controller = new AbortController();
    const { signal } = controller;
    getJson<Preview>(`/api/tooling/quarantine-risk?operationId=${encodeURIComponent(record.id)}`, signal)
      .then(data => {
        if (!signal.aborted) setPreview(data.outgoingMessageId === record.outgoingMessageId ? data : null);
      })
      .catch(() => { if (!signal.aborted) setPreview(null); });
    return () => controller.abort();
  }, [record]);

  return <section className="risk" aria-live="polite">
    <h3>Duplicate risk</h3>
    <p>Replay can repeat a business effect. Missing evidence cannot rule out delivery.
      Check each receiver’s ledger and idempotency window before recovery.</p>
    {preview === undefined ? "Checking evidence…" : preview === null
      ? "Unknown. Refresh the outbox and verify the operation is still quarantined."
      : <>
        <small>Outgoing ID · {preview.outgoingMessageId} · Checked {preview.checkedUtc}</small>
        <dl className="recovery">
          <dt>Broker acceptance</dt><dd>{evidence(preview.acceptance)}</dd>
        </dl>
        {preview.receivers.length === 0
          ? "Receivers unknown. Processing and business effects are unknown."
          : <small>Only configured receivers are shown. Inbox history may have expired.</small>}
        {preview.receivers.map(receiver => <div key={receiver.endpoint}>
          <h4>{receiver.endpoint}</h4>
          <dl className="recovery">
            <dt>Committed processing</dt>
            <dd>{receiver.processedUtc ? <>Confirmed · SQL inbox · <time>{receiver.processedUtc}</time></> : "Unknown"}</dd>
            <dt>Business effect</dt><dd>{evidence(receiver.effect)}</dd>
          </dl>
        </div>)}
      </>}
  </section>;
}
