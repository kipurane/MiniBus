import { useEffect, useState } from "react";
import { getJson } from "./api";

type Endpoint = {
  environment: string;
  endpoint: string;
  replicaCount: number;
  hasConflict: boolean;
  metadata?: { context?: string; description?: string; owner?: string; tags?: string[] };
};

const ungrouped = "Ungrouped (no context)";

export function Catalog() {
  const [entries, setEntries] = useState<Endpoint[]>();
  const [failed, setFailed] = useState(false);
  const [flat, setFlat] = useState(false);

  useEffect(() => {
    const controller = new AbortController();
    const { signal } = controller;
    getJson<Endpoint[]>("/api/tooling/catalog", signal)
      .then(data => { if (!signal.aborted) setEntries(data); })
      .catch(() => { if (!signal.aborted) setFailed(true); });
    return () => controller.abort();
  }, []);

  if (failed) return <p className="notice" role="alert">Catalog unavailable. Check the local catalog file setting and contents.</p>;
  if (!entries) return <p role="status">Loading catalog…</p>;
  if (!entries.length) return <p>No endpoints declared.</p>;

  const groups = new Map<string, Endpoint[]>();
  for (const entry of entries) {
    const key = flat ? "" : entry.metadata?.context ?? "";
    if (!groups.has(key)) groups.set(key, []);
    groups.get(key)!.push(entry);
  }

  return <div className="catalog">
    <div className="catalog-controls">
      <span>{entries.length} declared {entries.length === 1 ? "endpoint" : "endpoints"}</span>
      <div role="group" aria-label="Catalog layout">
        <button aria-pressed={!flat} onClick={() => setFlat(false)}>By context</button>
        <button aria-pressed={flat} onClick={() => setFlat(true)}>Flat list</button>
      </div>
    </div>
    {[...groups.keys()].sort((a, b) => Number(!a) - Number(!b) || a.localeCompare(b)).map(key =>
      <section key={key} aria-label={flat ? "All endpoints" : key ? "Context " + key : "Ungrouped"}>
        {!flat && <h2>{key || ungrouped}</h2>}
        <ul>
          {groups.get(key)!.map(({ environment, endpoint, metadata, replicaCount, hasConflict }) =>
            <li key={JSON.stringify([environment, endpoint])}>
              <div>
                <strong>{endpoint}</strong> <span className="environment">{environment}</span>
                {metadata?.description && <p>{metadata.description}</p>}
                {metadata?.tags?.map((tag, index) => <span className="catalog-tag" key={index}>{tag}</span>)}
              </div>
              <div>
                {flat && <div>{metadata?.context ?? ungrouped}</div>}
                {metadata?.owner && <div>Owner · {metadata.owner}</div>}
              </div>
              <div>
                {replicaCount} {replicaCount === 1 ? "replica" : "replicas"}
                {hasConflict && <div className="catalog-conflict">Conflicting declarations</div>}
              </div>
            </li>)}
        </ul>
      </section>)}
  </div>;
}
