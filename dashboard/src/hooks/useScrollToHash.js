// Scroll to the element the address's hash names once the page has rendered it, so a link such as
// `/dashboard/settings#setting-analytics-captureClients` or `/dashboard/analytics/instances#an-70` opens at that
// field or panel. Runs again when the hash changes or `ready` turns true (after the page's data loaded).

import { useEffect } from 'react';
import { useLocation } from 'react-router-dom';

export function useScrollToHash(ready = true) {
  const { hash } = useLocation();
  useEffect(() => {
    if (!ready || !hash || hash.length < 2) return;
    let id;
    try {
      id = decodeURIComponent(hash.slice(1));
    } catch {
      return;
    }
    const element = typeof document !== 'undefined' ? document.getElementById(id) : null;
    if (element && typeof element.scrollIntoView === 'function') element.scrollIntoView({ block: 'start' });
  }, [hash, ready]);
}

export default useScrollToHash;
