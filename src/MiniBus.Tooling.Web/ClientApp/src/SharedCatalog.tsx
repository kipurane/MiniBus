import { useEffect, useState } from "react";
import { getJson } from "./api";
import { endpointLink, operations } from "./SystemMap";

type Graph = {
  environment: string;
  endpoints: string[];
  edges: { source: string; target: string; operation: keyof typeof operations }[];
};

export function SharedCatalog({ filters, environment }: { filters: URLSearchParams; environment: string }) {
  const [graph, setGraph] = useState<Graph | null>();
  const [search, setSearch] = useState("");
  useEffect(() => {
    const controller = new AbortController();
    const { signal } = controller;
    getJson<Graph>("/api/tooling/catalog", signal)
      .then(data => { if (!signal.aborted) setGraph(data); })
      .catch(() => { if (!signal.aborted) setGraph(null); });
    return () => controller.abort();
  }, []);

  if (graph === undefined) return <p role="status">Loading catalog…</p>;
  if (!graph || graph.environment !== environment || !graph.endpoints) return <p role="alert">Catalog unavailable.</p>;

  const link = (endpoint: string) => <a href={endpointLink({ environment, endpoint })}>{endpoint}</a>;
  const selected = filters.get("endpoint");
  if (filters.size && (filters.size !== 2 || filters.get("environment") !== environment
      || !selected || !graph.endpoints.includes(selected))) {
    return <p>Endpoint unavailable. <a href="#catalog">Return to catalog</a></p>;
  }
  const matches = graph.endpoints.filter(name => name.toLowerCase().includes(search.trim().toLowerCase()));
  const routes = graph.edges.filter(edge => selected
    ? edge.source === selected || edge.target === selected
    : matches.includes(edge.source) && matches.includes(edge.target));

  return <article className="catalog">
    {selected ? <>
      <a href="#catalog">Back to catalog</a>
      <h2>{selected} <span className="environment">{environment}</span></h2>
    </> : <>
      <div className="filters">
        <label>Endpoint name<input type="search" value={search} onChange={event => setSearch(event.target.value)} /></label>
      </div>
      <div role="status">{matches.length} of {graph.endpoints.length} authorized endpoints</div>
      <div className="endpoint-actions shared-endpoints">{matches.map(name => <strong key={name}>{link(name)}</strong>)}</div>
    </>}
    <h2>Declared connections</h2>
    <p>Only connections between authorized endpoints are shown. Record access stays with the endpoint in the sidebar.</p>
    {routes.length ? <ul>{routes.map(({ source, target, operation }, index) =>
      <li key={index}>{link(source)}<span>→ {operations[operation]}</span>{link(target)}</li>)}</ul>
      : <p>No matching connections.</p>}
  </article>;
}
