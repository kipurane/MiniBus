import { act, cleanup, fireEvent, render, screen } from "@testing-library/react";
import { afterEach, beforeEach, expect, it, vi } from "vitest";
import { App } from "./App";

const requests: ((response: Response) => void)[] = [];

beforeEach(() => {
  vi.stubGlobal("fetch", vi.fn(() => new Promise<Response>(resolve => requests.push(resolve))));
  render(<App />);
});

afterEach(() => {
  cleanup();
  requests.length = 0;
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
});

async function respond(index: number, data: unknown, status = 200) {
  await act(async () => requests[index](Response.json(data, { status })));
}

function click(name: string) {
  fireEvent.click(screen.getByText(name));
}

function search(query: string) {
  fireEvent.change(screen.getByLabelText("Correlation id"), { target: { value: query } });
  fireEvent.click(screen.getByRole("button", { name: "Timeline" }));
}

function timeline(title: string) {
  return { sources: [], fragments: [{ title, kind: "sent", timestamp: "now", source: "SQL" }] };
}

function inbox(endpointName: string) {
  return { endpointName, messageId: "shared", processedUtc: "now" };
}

it("clears rows and selection before the next list loads", async () => {
  await respond(0, [inbox("Billing")]);
  click("Billing");
  expect(screen.getByText(/processedUtc/)).toBeTruthy();
  click("outbox");
  expect(screen.queryByText(/Billing/)).toBeNull();
});

it("ignores late rows and errors even after returning to inbox", async () => {
  click("outbox");
  click("inbox");
  expect(fetch).toHaveBeenNthCalledWith(2, "/api/tooling/outbox");
  await respond(2, [inbox("Current")]);
  await respond(1, { detail: "obsolete" }, 500);
  await respond(0, [inbox("Old")]);
  expect(screen.getByText("Current")).toBeTruthy();
  expect(screen.queryByText("obsolete")).toBeNull();
});

it("keeps the newest timeline across competing and repeated searches", async () => {
  search("one");
  search("two");
  search("two");
  expect(fetch).toHaveBeenNthCalledWith(4, "/api/tooling/timeline/correlation/two");
  await respond(3, timeline("Current"));
  await respond(2, timeline("Old"));
  await respond(1, { detail: "obsolete" }, 500);
  expect(screen.getByText("Current")).toBeTruthy();
  expect(screen.queryByText("obsolete")).toBeNull();
  search("three");
  expect(screen.queryByText("Current")).toBeNull();
});

it("keeps current errors independent and rejects late timeline success", async () => {
  await respond(0, { detail: "list failed" }, 500);
  search("one");
  search("two");
  await respond(2, { detail: "search failed" }, 500);
  await respond(1, timeline("Old"));
  expect(screen.queryByText("Old")).toBeNull();
  expect(screen.getByText("list failed")).toBeTruthy();
  click("sagas");
  expect(screen.queryByText("list failed")).toBeNull();
  expect(screen.getByText("search failed")).toBeTruthy();
  search("three");
  expect(screen.queryByText("search failed")).toBeNull();
});

it("uses distinct keys and details for one message at two endpoints", async () => {
  const errors = vi.spyOn(console, "error");
  await respond(0, [inbox("Billing"), inbox("Inventory")]);
  for (const endpoint of ["Billing", "Inventory"]) {
    click(endpoint);
    expect(screen.getByText(/processedUtc/).textContent).toContain(endpoint);
  }
  expect(errors).not.toHaveBeenCalled();
});
