import { useEffect, useRef, useState } from 'react';

/**
 * Resolve a bounded set of IDs (the values shown on the current table page) to records with
 * `resolve(id) -> Promise<record | null>`, usually a lookup from utils/lookups.js that fetches one record by
 * ID and caches it. Returns { [id]: record | null }; an ID still loading is absent. Never enumerates the
 * whole collection.
 */
export function useResolved(ids, resolve) {
  const [map, setMap] = useState({});
  const resolveRef = useRef(resolve);
  resolveRef.current = resolve;
  const key = Array.from(new Set((ids || []).filter(Boolean))).sort().join('\u0000');

  useEffect(() => {
    if (!key) return undefined;
    let cancelled = false;
    key.split('\u0000').forEach((id) => {
      Promise.resolve(resolveRef.current(id))
        .then((record) => {
          if (!cancelled) setMap((prev) => (prev[id] === record ? prev : { ...prev, [id]: record || null }));
        })
        .catch(() => {
          if (!cancelled) setMap((prev) => ({ ...prev, [id]: null }));
        });
    });
    return () => {
      cancelled = true;
    };
  }, [key]);

  return map;
}

export default useResolved;
