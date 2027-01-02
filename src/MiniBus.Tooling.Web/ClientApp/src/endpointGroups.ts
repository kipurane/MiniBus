import type { Endpoint } from "./Catalog";

export const ungrouped = "Ungrouped (no context)";

export function groupEndpoints<T extends Endpoint>(entries: T[], flat = false) {
  const groups = new Map<string, T[]>();
  for (const entry of entries) {
    const key = flat ? "" : entry.metadata?.context ?? "";
    if (!groups.has(key)) groups.set(key, []);
    groups.get(key)!.push(entry);
  }
  return groups;
}
