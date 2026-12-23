import { createRoot } from "react-dom/client";
import { App, type Session } from "./App";
import { getJson } from "./api";

const root = createRoot(document.getElementById("root")!);
getJson<Session>("/api/tooling/session", new AbortController().signal)
  .then(session => root.render(<App session={session} />))
  .catch(() => root.render(<p role="alert">Tooling access unavailable. Check your sign-in and environment settings.</p>));
