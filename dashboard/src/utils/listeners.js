// Gateway listeners (Listeners.Http and Listeners.Tcp in the settings tree) as edited on the Settings page.
//
// validateListeners mirrors the server's ListenerValidator (src/Switchboard.Core/Settings/ListenerValidator.cs) rule
// for rule, with the same codes and field paths, so the form can show a problem at its field before saving. The
// server checks again on save, and also reports what the browser cannot know (HttpListenersRequired needs the
// endpoint count); issuesFromError turns those into the same shape.

// The literal the server uses for a stored secret. Sent back unchanged, it keeps the stored value.
export const SECRET_MASK = '********';

export const LISTENER_ID_PATTERN = /^[A-Za-z0-9_-]{1,64}$/;

export const CODES = {
  ID_REQUIRED: 'ListenerIdRequired',
  ID_INVALID: 'ListenerIdInvalid',
  ID_DUPLICATE: 'ListenerIdDuplicate',
  PORT_INVALID: 'ListenerPortInvalid',
  ADDRESS_CONFLICT: 'ListenerAddressConflict',
  MANAGEMENT_PORT_CONFLICT: 'ManagementPortConflict',
  HTTP_REQUIRED: 'HttpListenersRequired',
  PASSWORD_UNKNOWN: 'ListenerPasswordUnknown',
};

// Translation key (under settings.listenerEditor.errors) per code.
const ERROR_KEYS = {
  [CODES.ID_REQUIRED]: 'idRequired',
  [CODES.ID_INVALID]: 'idInvalid',
  [CODES.ID_DUPLICATE]: 'idDuplicate',
  [CODES.PORT_INVALID]: 'portInvalid',
  [CODES.ADDRESS_CONFLICT]: 'addressConflict',
  [CODES.MANAGEMENT_PORT_CONFLICT]: 'managementPortConflict',
  [CODES.HTTP_REQUIRED]: 'httpRequired',
  [CODES.PASSWORD_UNKNOWN]: 'passwordUnknown',
};

export function newHttpListener() {
  return {
    id: '',
    hostname: '*',
    port: '',
    // K1: connections are reused by default (the server's default too).
    io: { enableKeepAlive: true },
    ssl: {
      enable: false,
      mutuallyAuthenticate: false,
      pfxCertificateFile: null,
      pfxCertificatePassword: null,
    },
  };
}

export function newTcpListener() {
  return { id: '', ipAddress: '0.0.0.0', port: '', maxConnections: 0 };
}

export function listenerLists(listeners) {
  return {
    http: Array.isArray(listeners?.http) ? listeners.http : [],
    tcp: Array.isArray(listeners?.tcp) ? listeners.tcp : [],
  };
}

// The server trims IDs and treats blank as none.
const cleanId = (id) => (typeof id === 'string' ? id.trim() : '');

/**
 * The listener IDs as loaded, per kind and position: the form keeps this list beside the draft (a new listener
 * gets '', a removed one is dropped) so a changed ID can be told apart from a new listener.
 */
export function listenerIds(listeners) {
  const { http, tcp } = listenerLists(listeners);
  return { http: http.map((l) => cleanId(l?.id)), tcp: tcp.map((l) => cleanId(l?.id)) };
}

/**
 * What a rename updates, from a references response (GET /listeners/{id}/references): database and settings-file
 * endpoints alike, since a save renames both.
 */
export function renameCounts(refs) {
  return {
    endpoints: (refs?.endpoints || []).length + (refs?.settingsFileEndpoints || []).length,
    tcpEndpoints: (refs?.tcpEndpoints || []).length + (refs?.settingsFileTcpEndpoints || []).length,
  };
}

/** Why the server would refuse a rename (renameConflicts, each "Code: message"), as the messages alone. */
export function renameConflicts(refs) {
  return (Array.isArray(refs?.renameConflicts) ? refs.renameConflicts : [])
    .map((c) => String(c ?? '').replace(/^[A-Za-z]+:\s*/, ''))
    .filter(Boolean);
}

/** Key of one rename in a map of previews: "from>to" (listener IDs never contain ">"). */
export function renameKey(from, to) {
  return `${from}>${to}`;
}

/** Renames to send with the settings (ListenerRenames): loaded listeners whose ID changed. */
export function listenerRenames(listeners, originalIds) {
  const { http, tcp } = listenerLists(listeners);
  const renames = [];
  const visit = (list, ids) =>
    list.forEach((l, i) => {
      const from = ids?.[i] || '';
      const to = cleanId(l?.id);
      if (from && to && from !== to) renames.push({ from, to });
    });
  visit(http, originalIds?.http);
  visit(tcp, originalIds?.tcp);
  return renames;
}

/** True when a listener's keep-alive is on: IO.EnableKeepAlive, true unless set to false. */
export const keepAliveOn = (listener) => listener?.io?.enableKeepAlive !== false;

export const listenerPath = (kind, index) =>
  `Listeners.${kind === 'tcp' ? 'Tcp' : 'Http'}[${index}]`;

// Same as ListenerValidator.AddressesOverlap: equal ignoring case and IPv6 brackets, localhost as 127.0.0.1, or
// either side a wildcard (*, +, 0.0.0.0, ::, or empty).
function normalizeAddress(address) {
  let a = String(address ?? '').trim();
  if (a === '') return '*';
  if (a.startsWith('[') && a.endsWith(']')) a = a.slice(1, -1);
  if (a === '*' || a === '+' || a === '0.0.0.0' || a === '::') return '*';
  if (a.toLowerCase() === 'localhost') return '127.0.0.1';
  return a.toLowerCase();
}

export function addressesOverlap(a, b) {
  const na = normalizeAddress(a);
  const nb = normalizeAddress(b);
  return na === '*' || nb === '*' || na === nb;
}

const isValidPort = (port) => {
  if (port === '' || port == null) return false;
  const n = Number(port);
  return Number.isInteger(n) && n >= 1 && n <= 65535;
};

/**
 * Validate listeners as the server will: IDs (required, valid, unique across both lists), ports, no two listeners
 * on one address and port, and the management port differing from every listener port when management is enabled.
 * A masked certificate password is only valid on a listener whose ID had a stored password (`original`), or whose
 * ID as loaded (`originalIds`, from listenerIds) had one when it is renamed.
 * @returns {Array<{code: string, field: string, listener: string|null, params: object}>}
 */
export function validateListeners(listeners, management, original, originalIds) {
  const issues = [];
  const { http, tcp } = listenerLists(listeners);
  const ids = new Map();
  const sockets = [];

  const visit = (kind, list, addressOf) => {
    list.forEach((l, i) => {
      const path = listenerPath(kind, i);
      const id = cleanId(l?.id);
      if (!id) {
        issues.push({ code: CODES.ID_REQUIRED, field: `${path}.Id`, listener: null, params: {} });
      } else if (!LISTENER_ID_PATTERN.test(id)) {
        issues.push({ code: CODES.ID_INVALID, field: `${path}.Id`, listener: id, params: { id } });
      } else if (ids.has(id.toLowerCase())) {
        issues.push({
          code: CODES.ID_DUPLICATE,
          field: `${path}.Id`,
          listener: id,
          params: { id },
        });
      } else {
        ids.set(id.toLowerCase(), path);
      }
      if (!isValidPort(l?.port)) {
        issues.push({
          code: CODES.PORT_INVALID,
          field: `${path}.Port`,
          listener: id || null,
          params: { id },
        });
      } else {
        sockets.push({ id: id || null, path, address: addressOf(l), port: Number(l.port) });
      }
    });
  };
  visit('http', http, (l) => l?.hostname);
  visit('tcp', tcp, (l) => l?.ipAddress);

  for (let i = 0; i < sockets.length; i++) {
    for (let j = i + 1; j < sockets.length; j++) {
      if (
        sockets[i].port !== sockets[j].port ||
        !addressesOverlap(sockets[i].address, sockets[j].address)
      )
        continue;
      issues.push({
        code: CODES.ADDRESS_CONFLICT,
        field: `${sockets[j].path}.Port`,
        listener: sockets[j].id,
        params: {
          other: sockets[i].id || sockets[i].path,
          address: sockets[j].address || '*',
          port: sockets[j].port,
        },
      });
    }
  }

  if (management && management.enable !== false && isValidPort(management.port)) {
    const port = Number(management.port);
    sockets
      .filter((s) => s.port === port)
      .forEach((s) => {
        issues.push({
          code: CODES.MANAGEMENT_PORT_CONFLICT,
          field: `${s.path}.Port`,
          listener: s.id,
          params: { port },
        });
      });
  }

  const stored = new Set(
    listenerLists(original)
      .http.filter((l) => l?.ssl?.pfxCertificatePassword === SECRET_MASK && cleanId(l?.id))
      .map((l) => cleanId(l.id).toLowerCase())
  );
  http.forEach((l, i) => {
    if (l?.ssl?.pfxCertificatePassword !== SECRET_MASK) return;
    if (stored.has(cleanId(l?.id).toLowerCase())) return;
    if (stored.has(String(originalIds?.http?.[i] || '').toLowerCase())) return;
    issues.push({
      code: CODES.PASSWORD_UNKNOWN,
      field: `${listenerPath('http', i)}.Ssl.PfxCertificatePassword`,
      listener: cleanId(l?.id) || null,
      params: {},
    });
  });

  return issues;
}

/**
 * Listener issues from a rejected settings save: the server lists them in the error's Context (code, message,
 * listener, field). A management port conflict is reported at Management.Port; it is moved to the port of the
 * listener it names, which is the field the operator edits here. Returns [] when the error carries none.
 */
export function issuesFromError(err, listeners) {
  const context = err?.body?.context;
  if (!Array.isArray(context)) return [];
  const { http, tcp } = listenerLists(listeners);
  const pathOfId = (id) => {
    if (!id) return null;
    const lower = String(id).toLowerCase();
    const h = http.findIndex((l) => cleanId(l?.id).toLowerCase() === lower);
    if (h >= 0) return listenerPath('http', h);
    const t = tcp.findIndex((l) => cleanId(l?.id).toLowerCase() === lower);
    return t >= 0 ? listenerPath('tcp', t) : null;
  };
  return context
    .filter((c) => c && typeof c === 'object' && c.code)
    .map((c) => {
      let field = c.field || null;
      if (c.code === CODES.MANAGEMENT_PORT_CONFLICT) {
        const path = pathOfId(c.listener);
        if (path) field = `${path}.Port`;
      }
      // The context names the listener but not the other details some translations need (the other listener, the
      // port), so those keep the server's own message.
      const serverText =
        c.code === CODES.ADDRESS_CONFLICT || c.code === CODES.MANAGEMENT_PORT_CONFLICT;
      return {
        code: c.code,
        field,
        listener: c.listener || null,
        params: { id: c.listener || '' },
        message: c.message,
        serverText,
      };
    });
}

// A listener's name for messages: its ID, or its kind and position ("HTTP listener 3") when it has none.
function listenerName(idOrPath, t) {
  const match = /^Listeners\.(Http|Tcp)\[(\d+)\]/.exec(idOrPath || '');
  if (!match) return idOrPath;
  const key =
    match[1] === 'Http'
      ? 'settings.listenerEditor.unnamedHttp'
      : 'settings.listenerEditor.unnamedTcp';
  return t(key, { n: Number(match[2]) + 1 });
}

/** The translated text of one issue; unknown codes fall back to the server's own message. */
export function issueMessage(issue, t) {
  const key = ERROR_KEYS[issue.code];
  if (!key || (issue.serverText && issue.message)) return issue.message || issue.code;
  const params = { ...(issue.params || {}) };
  if (params.other) params.other = listenerName(params.other, t);
  return t(`settings.listenerEditor.errors.${key}`, params);
}

/** Issues grouped by field path, for the inline messages under each control. */
export function issuesByField(issues) {
  const map = {};
  issues.forEach((issue) => {
    if (!issue.field) return;
    (map[issue.field] = map[issue.field] || []).push(issue);
  });
  return map;
}

/** One summary line per issue, naming the listener (its ID, or its kind and position when it has none). */
export function issueSummaries(issues, t) {
  return issues.map((issue) => {
    const name = issue.listener || listenerName(issue.field, t);
    const message = issueMessage(issue, t);
    return name && name !== issue.field
      ? t('settings.listenerEditor.summaryItem', { listener: name, message })
      : message;
  });
}
