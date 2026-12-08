// The management API server URL: its default, and the one-time migration of a URL saved before v7.
//
// Since v7 the management API has its own listener (Management.Port, default 9000); gateway listeners (default
// 8000) no longer answer /_sb/v1.0 and send no CORS headers for it, so a dashboard pointed at port 8000 fails to
// sign in with a browser network (CORS) error.

// Local storage keys. SERVER_KEY is the saved server URL (AuthContext); STORAGE_VERSION_KEY records the storage
// schema the browser was last migrated to; NOTICE_KEY holds { from, to } until the user dismisses the notice.
export const SERVER_KEY = 'switchboard_server_url';
export const STORAGE_VERSION_KEY = 'switchboard_storage_version';
export const NOTICE_KEY = 'switchboard_server_url_notice';

// Storage schema version. 7: the saved server URL points at the management listener.
export const STORAGE_VERSION = 7;

// Default Management.Port, and the v6 port the management API shared with the gateway.
export const DEFAULT_MANAGEMENT_PORT = 9000;
export const V6_SERVER_PORT = 8000;

// Default server URL: the management port on the host the dashboard was opened from, so a dashboard at
// http://myhost:3000 points at http://myhost:9000. Pages not served over http or https (a file, for example)
// fall back to http://localhost:9000.
export function defaultServerUrl(location = typeof window !== 'undefined' ? window.location : null) {
  const web = location?.protocol === 'http:' || location?.protocol === 'https:';
  const protocol = web ? location.protocol : 'http:';
  const host = (web && location.hostname) || 'localhost';
  return `${protocol}//${host}:${DEFAULT_MANAGEMENT_PORT}`;
}

// The same URL on the management port when it names the v6 port 8000, otherwise null. Path and query are kept.
export function migratedServerUrl(saved) {
  let url;
  try {
    url = new URL(String(saved || '').trim());
  } catch {
    return null;
  }
  if ((url.protocol !== 'http:' && url.protocol !== 'https:') || url.port !== String(V6_SERVER_PORT)) return null;
  url.port = String(DEFAULT_MANAGEMENT_PORT);
  let next = url.toString();
  // URL adds a trailing slash to an empty path; keep the saved form.
  if (next.endsWith('/') && !String(saved).trim().endsWith('/')) next = next.slice(0, -1);
  return next;
}

// Run the one-time migration of values stored before v7. A browser with no storage version (it last ran a v6
// dashboard, or never ran one) whose saved server URL uses port 8000 gets the same host on 9000, and a notice is
// stored for the sign-in form. The version is written whatever the outcome, so this runs once per browser: a URL
// the user sets to port 8000 afterwards is left alone. Returns the notice ({ from, to }) when the URL changed,
// otherwise null. Storage errors are ignored.
export function migrateStoredServerUrl(storage = typeof localStorage !== 'undefined' ? localStorage : null) {
  if (!storage) return null;
  try {
    const version = Number(storage.getItem(STORAGE_VERSION_KEY) || 0);
    if (version >= STORAGE_VERSION) return null;
    let notice = null;
    const saved = storage.getItem(SERVER_KEY);
    const next = saved ? migratedServerUrl(saved) : null;
    if (next) {
      storage.setItem(SERVER_KEY, next);
      notice = { from: saved, to: next };
      storage.setItem(NOTICE_KEY, JSON.stringify(notice));
    }
    storage.setItem(STORAGE_VERSION_KEY, String(STORAGE_VERSION));
    return notice;
  } catch {
    return null;
  }
}

// The stored migration notice ({ from, to }), or null.
export function readServerUrlNotice(storage = typeof localStorage !== 'undefined' ? localStorage : null) {
  try {
    const raw = storage?.getItem(NOTICE_KEY);
    if (!raw) return null;
    const notice = JSON.parse(raw);
    return notice && typeof notice.from === 'string' && typeof notice.to === 'string' ? notice : null;
  } catch {
    return null;
  }
}

// Forget the migration notice.
export function clearServerUrlNotice(storage = typeof localStorage !== 'undefined' ? localStorage : null) {
  try {
    storage?.removeItem(NOTICE_KEY);
  } catch {
    /* storage unavailable */
  }
}
