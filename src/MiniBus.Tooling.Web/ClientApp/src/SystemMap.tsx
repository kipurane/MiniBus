import { useMemo, useRef, useState } from "react";
import { groupEndpoints, ungrouped } from "./endpointGroups";
import type { Endpoint } from "./Catalog";

export function endpointLink({ environment, endpoint }: Pick<Endpoint, "environment" | "endpoint">) {
  return "#catalog?" + new URLSearchParams({ environment, endpoint });
}

export const operations = { send: "Command", publish: "Event", schedule: "Scheduled", retry: "Retry" };
type Address = { identity: string; destination: string };
type Route = Address & { operation: keyof typeof operations; requiresSession: boolean };
export type Declaration = {
  persistence: "Disabled" | "InboxOnly" | "InboxAndOutbox";
  dispatcher: { kind: string; name: string | null } | null;
  handlers: { identity: string; handler: string }[];
  routes: Route[];
  inputs: (Address & { subscription: string | null; retry: boolean; requiresSession: boolean | null })[];
};
type Target = { endpoint: Endpoint; subscription?: string | null };
type Path = Route & { source: Endpoint; targets: Target[] };

export function paths(entries: Endpoint[]) {
  const inputs = new Map<string, Map<string, Target>>();
  const routes = new Map<string, Path>();
  const address = (entry: Endpoint, message: Address) =>
    JSON.stringify([entry.environment, message.identity, message.destination]);

  for (const endpoint of entries) {
    for (const variant of endpoint.variants) {
      for (const input of variant.inputs) {
        const key = address(endpoint, input);
        if (!inputs.has(key)) inputs.set(key, new Map());
        const subscription = input.subscription;
        inputs.get(key)!.set(JSON.stringify([endpoint.endpoint, subscription]), { endpoint, subscription });
      }
    }
  }

  for (const source of entries) {
    for (const variant of source.variants) {
      const sends = new Set(variant.routes.filter(r => r.operation === "send").map(r => address(source, r)));
      const publishes = new Set(variant.routes.filter(r => r.operation === "publish").map(r => address(source, r)));
      for (const route of variant.routes) {
        const key = address(source, route);
        const id = JSON.stringify([source.endpoint, route.operation, key]);
        // Schedules inherit a mapped command queue or event topic. A standalone
        // schedule has no entity kind in the catalog.
        const scheduled = route.operation === "schedule";
        const ambiguous = scheduled && sends.has(key) === publishes.has(key);
        const queue = ambiguous || route.operation === "send" || route.operation === "retry"
          || (scheduled && sends.has(key));
        const topic = ambiguous || route.operation === "publish" || (scheduled && publishes.has(key));
        const path = routes.get(id) ?? { ...route, source, targets: [] as Target[] };
        for (const target of inputs.get(key)?.values() ?? []) {
          if ((target.subscription ? topic : queue) && !path.targets.includes(target)) path.targets.push(target);
        }
        routes.set(id, path);
      }
    }
  }
  return [...routes.values()];
}

export function SystemMap({ entries, back }: { entries: Endpoint[]; back: () => void }) {
  const [selected, setSelected] = useState<Endpoint>();
  const [list, setList] = useState(false);
  const heading = useRef<HTMLHeadingElement>(null);
  const contexts = groupEndpoints(entries);
  const routes = useMemo(() => paths(entries), [entries]);
  const visible = routes.filter(path => !selected || path.source === selected ||
    path.targets.some(target => target.endpoint === selected));

  function node(entry: Endpoint) {
    return <button className="map-node" aria-pressed={entry === selected} onClick={() => {
      setSelected(entry);
      heading.current?.focus();
    }}>
      {entry.endpoint} <small>{entry.environment}</small>
      {entry.hasConflict && <small> · Conflicting declarations</small>}
    </button>;
  }

  function consumer(source: Endpoint, target?: Target) {
    if (!target) return <span className="catalog-conflict">No declared consumer</span>;
    return <div>
      {node(target.endpoint)}
      {target.subscription && <div>Subscription · {target.subscription}
        {source === target.endpoint && " · Self-subscription"}</div>}
    </div>;
  }

  return <div className="catalog system-map">
    <div className="catalog-controls">
      <button onClick={back}>Endpoint directory</button>
      <div role="group" aria-label="Route layout">
        <button aria-pressed={!list} onClick={() => setList(false)}>System map</button>
        <button aria-pressed={list} onClick={() => setList(true)}>Route list</button>
      </div>
    </div>
    <p>Catalog declarations only · Includes all variants and environments. No traffic or delivery data.</p>
    <div className="map-contexts">
      {[...contexts].map(([context, members]) =>
        <details key={context}>
          <summary>{context || ungrouped} ({members.length})</summary>
          {members.map((entry, index) => <div key={index}>{node(entry)}</div>)}
        </details>)}
    </div>
    <div className="catalog-controls">
      <h2 tabIndex={-1} ref={heading}>{selected ? `Routes for ${selected.endpoint} · ${selected.environment}` : "All routes"}</h2>
      {selected && <a href={endpointLink(selected)}>Endpoint page</a>}
      {selected && <button onClick={() => { setSelected(undefined); heading.current?.focus(); }}>All routes</button>}
    </div>
    {!visible.length && <p>No connected routes declared.</p>}
    <ol className={list ? "route-list" : "route-map"} aria-label="Declared routes">
      {visible.map(({ source, identity, operation, destination, targets }, index) => {
        const branches = !selected || selected === source ? targets : targets.filter(t => t.endpoint === selected);
        const subscriptions = new Set(branches.map(t => t.subscription).filter(Boolean));
        const label = subscriptions.size > 1 ? "Fan-out" : "Possible consumers";
        const summary = branches.length > 1 && <b>{label} · {branches.length} paths</b>;
        const message = <div className="map-message" data-operation={operation}>
          <b>{operations[operation]}</b> {identity}<div>via {destination}</div>
          {list && summary && <div>{summary}</div>}
        </div>;
        if (list) return (branches.length ? branches : [undefined]).map((target, branch) =>
          <li key={index + "-" + branch}>From {node(source)} {message} to {consumer(source, target)}</li>);
        return <li key={index}>
          {node(source)}
          {message}
          <div className="map-targets">
            {summary}
            {branches.length ? branches.map((target, branch) =>
              <div key={branch}>{consumer(source, target)}</div>) : consumer(source)}
          </div>
        </li>;
      })}
    </ol>
  </div>;
}
