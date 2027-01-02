import { useState, type ReactNode } from "react";
import type { Session } from "./App";
import type { Endpoint } from "./Catalog";
import { DeadLetterSample } from "./DeadLetterSample";
import { endpointLink, operations, paths, type Declaration } from "./SystemMap";

type Props = { entry: Endpoint; entries: Endpoint[]; bindings: Session["bindings"] };
type Input = Declaration["inputs"][number];

function session(value: boolean | null) {
  return value == null ? "Session unknown" : value ? "Session required" : "No session required";
}

function address(input: Input) {
  return input.subscription ? input.destination + " / " + input.subscription : input.destination;
}

function ownedInputs(entry: Endpoint, entries: Endpoint[]) {
  const key = (input: Input) => JSON.stringify([input.destination, input.subscription]).toLowerCase();
  const others = new Set(entries.filter(other => other !== entry && other.environment === entry.environment)
    .flatMap(other => other.variants.flatMap(variant => variant.inputs.map(key))));
  return [...new Map(entry.variants[0].inputs.filter(input => !others.has(key(input)))
    .map(input => [key(input), input])).values()];
}

function Records({ entry, entries, bindings }: Props) {
  const [target, setTarget] = useState<Input>();
  const { endpoint, environment } = entry;
  const { persistence } = entry.variants[0];
  const sql = bindings?.sqlEnvironment === environment && persistence !== "Disabled";
  const inputs = bindings?.brokerEnvironment === environment ? ownedInputs(entry, entries) : [];
  const query = new URLSearchParams({ endpoint });
  if (!sql && !inputs.length) return <p>No uniquely owned records linked for this deployment.</p>;
  return <>
    <div className="endpoint-actions">
      {sql && <a href={"#inbox?" + query}>Inbox</a>}
      {sql && persistence === "InboxAndOutbox" && <a href={"#outbox?" + query}>Outbox</a>}
      {sql && bindings.sagaOwner === endpoint && <a href="#sagas?status=Active">Active sagas</a>}
      {inputs.map((input, index) => <button key={index} aria-pressed={target === input}
        onClick={() => setTarget(target === input ? undefined : input)}>Dead letters · {address(input)}</button>)}
    </div>
    {target && <DeadLetterSample key={JSON.stringify(target)} correlation="" target={{
      name: target.subscription ?? target.destination, topic: target.subscription ? target.destination : null
    }} />}
  </>;
}

export function EndpointPage({ entry, entries, bindings, children }: Props & { children: ReactNode }) {
  const dependencies = paths(entries).flatMap(path => path.targets
    .filter(target => path.source === entry || target.endpoint === entry)
    .map(target => ({ ...path, target })));
  return <article className="catalog endpoint-page">
    <a href="#catalog">Back to catalog</a>
    <h2>{entry.endpoint} <span className="environment">{entry.environment}</span></h2>
    <p>{entry.replicaCount} declared {entry.replicaCount === 1 ? "replica" : "replicas"}
      {entry.metadata?.owner && " · " + entry.metadata.owner}</p>
    <div className="endpoint-summary">
      <section><h3>Processing attempts</h3>{children}</section>
      <section><h3>Inspect records</h3>
        {entry.hasConflict ? <p className="catalog-conflict">Conflicting declarations · Links withheld</p>
          : <Records entry={entry} entries={entries} bindings={bindings} />}
      </section>
    </div>
    <h3>Declared dependencies</h3>
    {dependencies.length ? dependencies.map(({ source, target, identity, operation, destination }, index) =>
      <p key={index}>
        <a href={endpointLink(source)}>{source.endpoint}</a> → <a href={endpointLink(target.endpoint)}>{target.endpoint.endpoint}</a>
        {" · "}{operations[operation]} · {identity} via {destination}{target.subscription && " / " + target.subscription}
      </p>) : <p>No matching endpoints declared.</p>}
    {entry.variants.map(({ persistence, dispatcher, inputs, handlers, routes }, index) =>
      <section className="endpoint-settings" key={index}>
        <h3>Declared settings{entry.hasConflict && " · Variant " + (index + 1)}</h3>
        <dl>
          <dt>Persistence</dt><dd>{persistence}</dd>
          <dt>Dispatcher</dt><dd>{dispatcher ? [dispatcher.kind, dispatcher.name].join(" ") : "None"}</dd>
          <dt>Inputs</dt><dd>{inputs.length ? inputs.map((input, i) =>
            <div key={i}>{input.identity} via {address(input)} · {session(input.requiresSession)}{input.retry && " · Retry"}</div>) : "None"}</dd>
          <dt>Handlers</dt><dd>{handlers.length ? handlers.map((handler, i) =>
            <div key={i}>{handler.identity} → {handler.handler}</div>) : "None"}</dd>
          <dt>Routes</dt><dd>{routes.length ? routes.map((route, i) =>
            <div key={i}>{operations[route.operation]} · {route.identity} via {route.destination} · {session(route.requiresSession)}</div>) : "None"}</dd>
        </dl>
      </section>)}
  </article>;
}
