import { useCallback, useEffect, useRef } from "react";

export function useLatestRequest() {
  const active = useRef<AbortController | null>(null);
  const cancel = useCallback(() => active.current?.abort(), []);
  useEffect(() => cancel, [cancel]);

  function start() {
    cancel();
    active.current = new AbortController();
    return active.current.signal;
  }

  return { start, cancel };
}
