import { useEffect, useState } from "react";
import { getJson } from "./api";
import { groupEndpoints, ungrouped } from "./endpointGroups";
import type { Session } from "./App";
import { EndpointPage } from "./EndpointPage";
import { SystemMap, endpointLink, type Declaration } from "./SystemMap";

export type Endpoint = {
  variants: Declaration[];
  environment: string;
  endpoint: string;
  replicaCount: number;
  hasConflict: boolean;
  metadata?: { context?: string; description?: string; owner?: string; tags?: string[] };
};

type Sample = Pick<Endpoint, "environment" | "endpoint"> & {
  attempts: number;
  failures: number;
  isTruncated: boolean;
};

type Activity = { startUtc: string; endUtc: string; endpoints: Sample[] };
const identity = (entry: Pick<Endpoint, "environment" | "endpoint">) => JSON.stringify([entry.environment, entry.endpoint]);

function healthOf(sample?: Sample) {
  if (!sample) return "No observation";
  if (sample.failures) return "Failures";
  if (sample.isTruncated) return "Incomplete";
  return sample.attempts ? "No failures" : "Inactive";
}

function attemptSummary(sample: Sample) {
  const count = sample.attempts === 1 ? "1 attempt" : sample.attempts + " attempts";
  return count + " · " + sample.failures + " failed" + (sample.isTruncated ? " · Truncated" : "");
}

function Filter({ label, options, value, change }: {
  label: string; options: string[]; value: string; change: (value: string) => void;
}) {
  return <label>{label}
    <select aria-label={label} value={value} onChange={event => change(event.target.value)}>
      <option value="">All {label.toLowerCase()} values</option>
      {[...new Set(options)].sort().map(option =>
        <option key={option} value={option}>{option}</option>)}
    </select>
  </label>;
}

export function Catalog({ filters, bindings }: { filters: URLSearchParams; bindings: Session["bindings"] }) {
  const [entries, setEntries] = useState<Endpoint[]>();
  const [failed, setFailed] = useState(false);
  const [map, setMap] = useState(false);
  const [flat, setFlat] = useState(false);

  const [activity, setActivity] = useState<Activity | null>();
  const [search, setSearch] = useState("");
  const [context, setContext] = useState("");
  const [tag, setTag] = useState("");
  const [health, setHealth] = useState("");

  useEffect(() => {
    const controller = new AbortController();
    const { signal } = controller;
    getJson<Endpoint[]>("/api/tooling/catalog", signal)
      .then(data => { if (!signal.aborted) setEntries(data); })
      .catch(() => { if (!signal.aborted) setFailed(true); });
    return () => controller.abort();
  }, []);

  useEffect(() => {
    if (!entries?.length) return;
    const controller = new AbortController();
    const { signal } = controller;
    getJson<Activity>("/api/tooling/catalog/activity", signal)
      .then(data => { if (!signal.aborted) setActivity(data); })
      .catch(() => { if (!signal.aborted) setActivity(null); });
    return () => controller.abort();
  }, [entries]);

  if (failed) return <p className="notice" role="alert">Catalog unavailable. Check the local catalog file setting and contents.</p>;
  if (!entries) return <p role="status">Loading catalog…</p>;
  if (!entries.length) return <p>No endpoints declared.</p>;

  const samples = new Map(activity?.endpoints.map(row => [identity(row), row]));
  if (filters.size) {
    const entry = entries.find(item => item.environment === filters.get("environment") && item.endpoint === filters.get("endpoint"));
    if (!entry || filters.size !== 2) return <p>Endpoint unavailable. <a href="#catalog">Return to catalog</a></p>;
    const sample = samples.get(identity(entry));
    const status = healthOf(sample);
    return <EndpointPage key={identity(entry)} entry={entry} entries={entries} bindings={bindings}>
      {activity ? <>
        <span className="catalog-health" data-health={status}>{status}</span>
        {sample && <> · {attemptSummary(sample)}</>}
        <p>Activity file · {activity.startUtc} to {activity.endUtc}</p>
      </> : activity === null ? "Activity unavailable" : "Loading activity…"}
    </EndpointPage>;
  }
  if (map) return <SystemMap entries={entries} back={() => setMap(false)} />;

  const rows = entries.map(entry => {
    const sample = samples.get(identity(entry));
    return { ...entry, sample, status: healthOf(sample) };
  });
  // Unicode case folding keeps substring matches independent of surrounding letters.
  const query = new RegExp(search.trim().replace(/[.*+?^${}()|[\]\\]/g, "\\$&"), "iu");
  const matches = rows.filter(row =>
    (query.test(row.endpoint) || query.test(row.metadata?.owner ?? ""))
    && (!context || (row.metadata?.context ?? ungrouped) === context)
    && (!tag || row.metadata?.tags?.includes(tag))
    && (!health || row.status === health));

  const groups = groupEndpoints(matches, flat);

  return <div className="catalog">
    <div className="filters">
      <label>Endpoint or owner
        <input type="search" maxLength={256} value={search} onChange={event => setSearch(event.target.value)} />
      </label>
      <Filter label="Context" options={entries.map(row => row.metadata?.context ?? ungrouped)} value={context} change={setContext} />
      <Filter label="Tag" options={entries.flatMap(row => row.metadata?.tags ?? [])} value={tag} change={setTag} />
      <Filter label="Health" options={["No observation", ...rows.map(row => row.status)]} value={health} change={setHealth} />
      <button onClick={() => { setSearch(""); setContext(""); setTag(""); setHealth(""); }}>Clear filters</button>
    </div>
    <div className="catalog-window">
      {activity ? <>Processing attempts · Activity file · {activity.startUtc} to {activity.endUtc}</>
        : activity === null ? "Activity unavailable" : "Loading activity…"}
    </div>
    <div className="catalog-controls">
      <button onClick={() => setMap(true)}>System map</button>
      <span role="status">{matches.length} of {entries.length} declared {entries.length === 1 ? "endpoint" : "endpoints"}</span>
      <div role="group" aria-label="Catalog layout">
        <button aria-pressed={!flat} onClick={() => setFlat(false)}>By context</button>
        <button aria-pressed={flat} onClick={() => setFlat(true)}>Flat list</button>
      </div>
    </div>
    {!matches.length && <p>No endpoints match these filters.</p>}
    {[...groups.keys()].sort((a, b) => Number(!a) - Number(!b) || a.localeCompare(b)).map(key =>
      <section key={key} aria-label={flat ? "All endpoints" : key ? "Context " + key : "Ungrouped"}>
        {!flat && <h2>{key || ungrouped}</h2>}
        <ul>
          {groups.get(key)!.map(({ environment, endpoint, metadata, replicaCount, hasConflict, sample, status }) =>
            <li key={identity({ environment, endpoint })}>
              <div>
                <strong><a href={endpointLink({ environment, endpoint })}>{endpoint}</a></strong> <span className="environment">{environment}</span>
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
              <div>
                <span className="catalog-health" data-health={status}>{activity === undefined ? "Pending" : status}</span>
                {sample && <p>{attemptSummary(sample)}</p>}
              </div>
            </li>)}
        </ul>
      </section>)}
  </div>;
}
