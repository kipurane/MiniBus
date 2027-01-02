import { useEffect, useState } from "react";
import type { Session } from "./App";

export type ListView = "inbox" | "outbox" | "sagas";
export type ViewName = ListView | "health" | "catalog";

export function availableViews(session?: Session): ViewName[] {
  if (!session?.endpoint) return ["inbox", "outbox", "sagas", "health", "catalog"];
  return session.sharedCatalog ? ["inbox", "outbox", "catalog"] : ["inbox", "outbox"];
}

export function readSearch(fragment: string, session?: Session) {
  const [name, query] = fragment.split("?");
  const view = availableViews(session).find(value => value === name) ?? "inbox";
  const allowed = ["from", "to", "correlationId"];
  if (view !== "sagas") allowed.push("messageId", "endpoint");
  if (view !== "inbox") allowed.push("status");
  if (view === "outbox") allowed.push("messageType");
  const values = new URLSearchParams(name === "catalog" && view !== "catalog" ? "" : query);
  if (view === "catalog") return { view, filters: values };
  const filters = new URLSearchParams();
  for (const key of allowed) {
    const value = values.get(key);
    if (value) filters.set(key, value);
  }
  return { view, filters };
}

export function useSearchLocation(session?: Session) {
  const [fragment, setFragment] = useState(() => location.hash.slice(1));
  useEffect(() => {
    const restore = () => setFragment(location.hash.slice(1));
    window.addEventListener("hashchange", restore);
    return () => window.removeEventListener("hashchange", restore);
  }, []);

  function navigate(value: string) {
    history.pushState(null, "", "#" + value);
    setFragment(value);
  }

  return { ...readSearch(fragment, session), navigate };
}

function loadSaved(key: string): string[] {
  try {
    const values: unknown = JSON.parse(localStorage.getItem(key) ?? "[]");
    return Array.isArray(values) ? values.filter(value => typeof value === "string").slice(0, 20) : [];
  } catch {
    return [];
  }
}

export function Searches({ view, filters, navigate, session }: {
  view: ListView;
  filters: URLSearchParams;
  navigate: (value: string) => void;
  session?: Session;
}) {
  const storage = JSON.stringify(["minibus.searches", session?.environment, session?.endpoint]);
  const [saved, setSaved] = useState(() => loadSaved(storage));
  const [notice, setNotice] = useState("");
  const path = filters.size ? view + "?" + filters : view;
  const states = view === "sagas" ? ["Active", "Completed"] :
    ["Pending", "Claimed", "RetryScheduled", "RetryDue", "ExpiredClaim", "Quarantined", "Dispatched", "Failed"];

  function apply(form: HTMLFormElement) {
    const query = new URLSearchParams();
    new FormData(form).forEach((value, key) => {
      const text = key === "messageType" ? value.toString().trim() : value.toString();
      if (text.trim()) query.set(key, key === "from" || key === "to" ? text + "Z" : text);
    });
    navigate(query.size ? view + "?" + query : view);
  }

  function toggle() {
    const updated = saved.includes(path) ? saved.filter(item => item !== path) : [path, ...saved].slice(0, 20);
    try {
      localStorage.setItem(storage, JSON.stringify(updated));
      setSaved(updated);
      setNotice("");
    } catch {
      setNotice("Browser storage unavailable.");
    }
  }

  async function copy() {
    try {
      const url = new URL(location.pathname, location.origin);
      url.hash = path;
      await navigator.clipboard.writeText(url.href);
      setNotice("Link copied.");
    } catch {
      setNotice("Copy the search link from the address bar.");
    }
  }

  function input(key: string, label: string, type = "text") {
    const value = filters.get(key) ?? "";
    return <label>{label}<input name={key} type={type}
      defaultValue={type === "text" ? value : value.replace(/Z$/, "")} /></label>;
  }

  return <>
    <form className="filters" key={path} onSubmit={event => {
      event.preventDefault();
      apply(event.currentTarget);
    }}>
      {view !== "sagas" && !session?.endpoint && input("endpoint", "Endpoint")}
      {view !== "sagas" && input("messageId", "Message ID")}
      {view === "outbox" && input("messageType", "Message type")}
      {input("correlationId", "List correlation")}
      {view !== "inbox" && <label>{view === "sagas" ? "Saga status" : "Recovery state"}
        <select name="status" defaultValue={filters.get("status") ?? ""}
          onChange={event => apply(event.currentTarget.form!)}>
          <option value="">All states</option>
          {states.map(state => <option key={state} value={state}>{stateLabel(state)}</option>)}
        </select>
      </label>}
      {input("from", "From (UTC)", "datetime-local")}
      {input("to", "To (UTC)", "datetime-local")}
      <button type="submit">Apply filters</button>
      <button type="reset" onClick={() => navigate(view)}>Clear</button>
    </form>
    <div className="search-actions">
      <button type="button" onClick={toggle}>{saved.includes(path) ? "Remove search" : "Save search"}</button>
      {saved.length > 0 && <select aria-label="Saved searches" value="" onChange={event => navigate(event.target.value)}>
        <option value="" disabled>Saved searches ({saved.length})</option>
        {saved.map(item => <option key={item} value={item}>{item}</option>)}
      </select>}
      <button type="button" onClick={copy}>Copy link</button>
      {notice && <span role="status">{notice}</span>}
    </div>
  </>;
}

export function stateLabel(state: string) {
  return state.replace(/([a-z])([A-Z])/g, (_, end, start) => end + " " + start.toLowerCase());
}
