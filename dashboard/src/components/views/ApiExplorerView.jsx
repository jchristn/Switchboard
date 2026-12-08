import { useCallback, useEffect, useMemo, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useAuth } from '../../context/AuthContext';
import {
  PageHeader,
  Segmented,
  MethodBadge,
  StatusBadge,
  Badge,
  CopyButton,
  EmptyState,
  ErrorBanner,
  Collapsible,
  ConfirmModal,
  Icons,
  Tooltip,
} from '../ui';
import { useFormatters } from '../../hooks/useFormatters';
import { redactHeaderRows, redactJsonBody } from '../../utils/redact';
import './ApiExplorerView.css';

const BODY_METHODS = new Set(['POST', 'PUT', 'PATCH']);
const OPERATION_METHODS = ['get', 'put', 'post', 'delete', 'patch', 'options', 'head'];
const CONTENT_TYPES = [
  'application/json',
  'application/x-www-form-urlencoded',
  'text/plain',
  'multipart/form-data',
];
const HISTORY_LIMIT = 12;
const OTHER_TAG = '__other__';
const SYSTEM_TAG = '__system_endpoints__';

// Gateway routes listed as executable operations: one bounded page, narrowed with the route search box.
const SYSTEM_ROUTES_PAGE = 100;

// Extract {name} path parameters from a route URL pattern so they can be filled in the builder.
function extractPathParams(path) {
  const out = [];
  const re = /\{([^}]+)\}/g;
  let m;
  while ((m = re.exec(path || '')) !== null) {
    out.push({ name: m[1], in: 'path', required: true, schema: { type: 'string' } });
  }
  return out;
}

const historyKey = (serverUrl) => `sb_api_explorer_history::${serverUrl || ''}`;
const operationKey = (method, path) => `${method.toUpperCase()} ${path}`;
const stripTrailingSlash = (url) => (url || '').replace(/\/+$/, '');

// Resolve a possible { $ref } into the object it points at within the spec.
// Only the shallow local-reference form (#/components/...) is handled — enough
// for the management document's parameters and request bodies.
function resolveRef(node, spec) {
  if (!node || typeof node !== 'object') return node;
  if (!node.$ref || typeof node.$ref !== 'string') return node;
  const parts = node.$ref.replace(/^#\//, '').split('/');
  let cursor = spec;
  for (const part of parts) {
    if (cursor == null) return node;
    cursor = cursor[part];
  }
  return cursor || node;
}

// Flatten spec.paths into a list of operations, merging path-level parameters
// with operation-level parameters (operation wins on name+location collisions).
function flattenOperations(spec) {
  const out = [];
  const paths = spec?.paths;
  if (!paths || typeof paths !== 'object') return out;

  Object.entries(paths).forEach(([path, pathItem]) => {
    if (!pathItem || typeof pathItem !== 'object') return;
    const sharedParams = Array.isArray(pathItem.parameters) ? pathItem.parameters : [];

    OPERATION_METHODS.forEach((method) => {
      const op = pathItem[method];
      if (!op || typeof op !== 'object') return;

      const merged = new Map();
      [...sharedParams, ...(Array.isArray(op.parameters) ? op.parameters : [])].forEach((raw) => {
        const p = resolveRef(raw, spec);
        if (!p || !p.name) return;
        merged.set(`${p.in}:${p.name}`, p);
      });

      out.push({
        key: operationKey(method, path),
        method: method.toUpperCase(),
        path,
        operationId: op.operationId || '',
        summary: op.summary || op.description || '',
        tags: Array.isArray(op.tags) && op.tags.length ? op.tags : [],
        parameters: Array.from(merged.values()),
        requestBody: op.requestBody ? resolveRef(op.requestBody, spec) : null,
      });
    });
  });

  return out;
}

// Group operations by tag, honoring spec.tags order; untagged fall under "Other".
function groupOperations(operations, specTags) {
  const byTag = new Map();
  const add = (tag, op) => {
    if (!byTag.has(tag)) byTag.set(tag, []);
    byTag.get(tag).push(op);
  };

  operations.forEach((op) => {
    if (op.tags.length) op.tags.forEach((tag) => add(tag, op));
    else add(OTHER_TAG, op);
  });

  const ordered = [];
  const seen = new Set();
  (Array.isArray(specTags) ? specTags : []).forEach((tagDef) => {
    const name = typeof tagDef === 'string' ? tagDef : tagDef?.name;
    if (name && byTag.has(name) && !seen.has(name)) {
      ordered.push({ tag: name, operations: byTag.get(name) });
      seen.add(name);
    }
  });
  // Any tags present on operations but absent from spec.tags, alphabetically.
  Array.from(byTag.keys())
    .filter((tag) => tag !== OTHER_TAG && !seen.has(tag))
    .sort((a, b) => a.localeCompare(b))
    .forEach((tag) => ordered.push({ tag, operations: byTag.get(tag) }));

  if (byTag.has(OTHER_TAG)) {
    ordered.push({ tag: OTHER_TAG, operations: byTag.get(OTHER_TAG) });
  }
  return ordered;
}

// Best-effort JSON body template from a requestBody's example/schema example.
function bodyTemplate(requestBody, spec) {
  const json = requestBody?.content?.['application/json'];
  if (!json) return '';
  const example =
    json.example ??
    (json.examples && Object.values(json.examples)[0]?.value) ??
    resolveRef(json.schema, spec)?.example;
  if (example === undefined) return '';
  try {
    return JSON.stringify(example, null, 2);
  } catch {
    return '';
  }
}

function prettyJson(text) {
  if (!text) return '';
  try {
    return JSON.stringify(JSON.parse(text), null, 2);
  } catch {
    return null;
  }
}

// Turns a failure from getOpenApiSpec into a specific, actionable message. getOpenApiSpec throws an
// ApiError carrying the HTTP status for a non-OK response, a TypeError when the browser cannot read the
// response at all (server down, wrong address, or blocked by CORS), and a SyntaxError when the body is
// not JSON. loadSpec raises an error with code 'shape' when the JSON is not an OpenAPI document.
export function describeSpecError(err, t) {
  const status = typeof err?.status === 'number' ? err.status : null;
  if (err?.code === 'shape') return t('apiExplorer.specErrorShape');
  if (status === 0 || err?.isNetworkError || (status == null && err instanceof TypeError)) {
    return t('apiExplorer.specErrorNetwork');
  }
  if (status === 401 || status === 403) return t('apiExplorer.specErrorAuth', { status });
  if (status === 404) return t('apiExplorer.specErrorNotFound');
  if (status != null) return t('apiExplorer.specErrorHttp', { status });
  if (err instanceof SyntaxError) return t('apiExplorer.specErrorParse', { detail: err.message });
  return t('apiExplorer.specErrorUnknown', { detail: err?.message || String(err) });
}

let rowSeq = 0;
const newHeaderRow = () => ({ id: `h${(rowSeq += 1)}`, key: '', value: '' });

function ApiExplorerView() {
  const { t } = useTranslation();
  const fmt = useFormatters();
  const { apiClient, serverUrl } = useAuth();
  const base = stripTrailingSlash(serverUrl);

  const [spec, setSpec] = useState(null);
  const [loading, setLoading] = useState(true);
  const [loadError, setLoadError] = useState(null);

  const [selectedKey, setSelectedKey] = useState(null);
  const [systemOps, setSystemOps] = useState([]);
  const [systemTotal, setSystemTotal] = useState(0);
  const [routeSearch, setRouteSearch] = useState('');
  const [routeQuery, setRouteQuery] = useState('');

  useEffect(() => {
    if (routeSearch === routeQuery) return undefined;
    const id = setTimeout(() => setRouteQuery(routeSearch), 300);
    return () => clearTimeout(id);
  }, [routeSearch, routeQuery]);

  // Request builder state (reset whenever the selected operation changes).
  const [paramValues, setParamValues] = useState({});
  const [headerRows, setHeaderRows] = useState([]);
  const [contentType, setContentType] = useState('application/json');
  const [bodyText, setBodyText] = useState('');
  const [bodyError, setBodyError] = useState(null);

  const [running, setRunning] = useState(false);
  const [response, setResponse] = useState(null);
  const [responseError, setResponseError] = useState(null);
  const [responseTab, setResponseTab] = useState('body');
  const [confirmOpen, setConfirmOpen] = useState(false);

  const [history, setHistory] = useState([]);

  // ---- Load the OpenAPI document on mount ----
  const loadSpec = useCallback(async () => {
    setLoading(true);
    setLoadError(null);
    try {
      const doc = await apiClient.getOpenApiSpec();
      if (!doc || typeof doc !== 'object' || !doc.paths || typeof doc.paths !== 'object') {
        const shapeError = new Error('Not an OpenAPI document');
        shapeError.code = 'shape';
        throw shapeError;
      }
      setSpec(doc);
    } catch (err) {
      setSpec(null);
      setLoadError(describeSpecError(err, t));
    } finally {
      setLoading(false);
    }
  }, [apiClient, t]);

  useEffect(() => {
    loadSpec();
  }, [loadSpec]);

  // ---- Load the system's configured API endpoints (routes) as executable operations ----
  const loadSystemOps = useCallback(async () => {
    try {
      const routes = await apiClient.enumerateRoutes({
        maxResults: SYSTEM_ROUTES_PAGE,
        ordering: 'NameAscending',
        search: routeQuery.trim() || undefined,
      });
      setSystemTotal(routes.totalRecords || 0);
      const ops = (routes.objects || []).map((r) => {
        const method = String(r.httpMethod || 'GET').toUpperCase();
        const path = r.urlPattern || '/';
        return {
          key: operationKey(method, path),
          method,
          path,
          operationId: '',
          summary: r.endpointIdentifier || '',
          tags: [SYSTEM_TAG],
          parameters: extractPathParams(path),
          requestBody: null,
        };
      });
      setSystemOps(ops);
    } catch {
      setSystemOps([]);
      setSystemTotal(0);
    }
  }, [apiClient, routeQuery]);

  useEffect(() => {
    loadSystemOps();
  }, [loadSystemOps]);

  // ---- Request history (localStorage, keyed by server) ----
  useEffect(() => {
    try {
      const raw = localStorage.getItem(historyKey(serverUrl));
      const parsed = raw ? JSON.parse(raw) : [];
      setHistory(Array.isArray(parsed) ? parsed : []);
    } catch {
      setHistory([]);
    }
  }, [serverUrl]);

  const pushHistory = useCallback(
    (entry) => {
      setHistory((prev) => {
        const next = [entry, ...prev].slice(0, HISTORY_LIMIT);
        try {
          localStorage.setItem(historyKey(serverUrl), JSON.stringify(next));
        } catch {
          /* storage may be unavailable — keep the in-memory list */
        }
        return next;
      });
    },
    [serverUrl]
  );

  // ---- Derived operation data ----
  // Management API operations from the OpenAPI document, plus the proxy API endpoints configured in
  // the system (each endpoint route becomes a selectable operation executed through the gateway).
  const operations = useMemo(() => [...flattenOperations(spec), ...systemOps], [spec, systemOps]);
  const operationsByKey = useMemo(() => {
    const map = new Map();
    operations.forEach((op) => map.set(op.key, op));
    return map;
  }, [operations]);

  const groups = useMemo(() => groupOperations(operations, spec?.tags), [operations, spec]);

  const selected = selectedKey ? operationsByKey.get(selectedKey) : null;

  const pathParams = useMemo(
    () => (selected ? selected.parameters.filter((p) => p.in === 'path') : []),
    [selected]
  );
  const queryParams = useMemo(
    () => (selected ? selected.parameters.filter((p) => p.in === 'query') : []),
    [selected]
  );

  const hasBody = useMemo(
    () => Boolean(selected && (BODY_METHODS.has(selected.method) || selected.requestBody)),
    [selected]
  );

  // ---- Select / load an operation into the builder ----
  const applyOperation = useCallback(
    (op, preset) => {
      if (!op) return;
      setSelectedKey(op.key);
      setParamValues(preset?.paramValues || {});
      setHeaderRows(
        Array.isArray(preset?.headerRows) && preset.headerRows.length
          ? preset.headerRows.map((r) => ({ ...newHeaderRow(), ...r }))
          : [newHeaderRow()]
      );
      setContentType(preset?.contentType || 'application/json');
      setBodyText(preset?.bodyText ?? bodyTemplate(op.requestBody, spec));
      setBodyError(null);
      setResponse(null);
      setResponseError(null);
      setResponseTab('body');
    },
    [spec]
  );

  const selectOperation = useCallback((op) => applyOperation(op, null), [applyOperation]);

  const loadFromHistory = useCallback(
    (entry) => {
      const op = operationsByKey.get(operationKey(entry.method, entry.path));
      if (!op) return;
      applyOperation(op, {
        paramValues: entry.paramValues,
        headerRows: entry.headerRows,
        contentType: entry.contentType,
        bodyText: entry.bodyText,
      });
    },
    [operationsByKey, applyOperation]
  );

  // ---- Builder mutations ----
  const setParam = (param, value) =>
    setParamValues((prev) => ({ ...prev, [`${param.in}:${param.name}`]: value }));
  const getParam = useCallback(
    (param) => paramValues[`${param.in}:${param.name}`] ?? '',
    [paramValues]
  );

  const updateHeader = (id, patch) =>
    setHeaderRows((prev) => prev.map((r) => (r.id === id ? { ...r, ...patch } : r)));
  const addHeader = () => setHeaderRows((prev) => [...prev, newHeaderRow()]);
  const removeHeader = (id) => setHeaderRows((prev) => prev.filter((r) => r.id !== id));

  // ---- Resolved path / URL ----
  const resolvedPath = useMemo(() => {
    if (!selected) return '';
    let path = selected.path;
    pathParams.forEach((p) => {
      const raw = getParam(p);
      if (raw !== '') {
        path = path.replace(`{${p.name}}`, encodeURIComponent(raw));
      }
    });
    const usp = new URLSearchParams();
    queryParams.forEach((p) => {
      const raw = getParam(p);
      if (raw !== '') usp.append(p.name, raw);
    });
    const qs = usp.toString();
    return qs ? `${path}?${qs}` : path;
  }, [selected, pathParams, queryParams, getParam]);

  const resolvedUrl = useMemo(
    () => (selected ? `${base}${resolvedPath}` : ''),
    [base, resolvedPath, selected]
  );

  // Custom request headers (excludes Authorization, which apiClient.execute adds).
  const customHeaders = useMemo(() => {
    const headers = {};
    headerRows.forEach((r) => {
      const key = r.key.trim();
      if (key) headers[key] = r.value;
    });
    if (hasBody && bodyText.trim()) headers['Content-Type'] = contentType;
    return headers;
  }, [headerRows, hasBody, bodyText, contentType]);

  const requiresConfirm = useMemo(
    () => Boolean(selected && (selected.method === 'DELETE' || selected.path.includes('/bulk'))),
    [selected]
  );

  // ---- Execute ----
  const validateBody = useCallback(() => {
    if (!hasBody || !bodyText.trim()) return true;
    if (contentType !== 'application/json') return true;
    try {
      JSON.parse(bodyText);
      setBodyError(null);
      return true;
    } catch (err) {
      setBodyError(err?.message || t('apiExplorer.invalidJson'));
      return false;
    }
  }, [hasBody, bodyText, contentType, t]);

  const runExecute = useCallback(async () => {
    if (!selected) return;
    setRunning(true);
    setResponse(null);
    setResponseError(null);
    const body = hasBody && bodyText.trim() ? bodyText : undefined;
    try {
      const res = await apiClient.execute(selected.method, resolvedPath, {
        headers: customHeaders,
        body,
      });
      setResponse(res);
      setResponseTab('body');
      pushHistory({
        method: selected.method,
        path: selected.path,
        summary: selected.summary,
        paramValues,
        // Stored in localStorage: secrets in headers and the body are redacted first.
        headerRows: redactHeaderRows(headerRows.filter((r) => r.key.trim())),
        contentType,
        bodyText: redactJsonBody(bodyText),
        status: res.status,
        ts: Date.now(),
      });
    } catch (err) {
      setResponseError(err?.message || t('apiExplorer.executeError'));
    } finally {
      setRunning(false);
    }
  }, [
    selected,
    hasBody,
    bodyText,
    apiClient,
    resolvedPath,
    customHeaders,
    paramValues,
    headerRows,
    contentType,
    pushHistory,
    t,
  ]);

  const handleExecute = () => {
    if (!validateBody()) return;
    if (requiresConfirm) {
      setConfirmOpen(true);
      return;
    }
    runExecute();
  };

  const confirmExecute = () => {
    setConfirmOpen(false);
    runExecute();
  };

  // ---- Generated code snippets (recomputed on every change) ----
  const snippets = useMemo(() => {
    if (!selected) return { curl: '', fetch: '', csharp: '' };
    const url = resolvedUrl;
    const method = selected.method;
    const codeHeaders = { Authorization: 'Bearer ***', ...customHeaders };
    const includeBody = hasBody && bodyText.trim();

    // curl
    const curlLines = [`curl -X ${method} '${url}'`];
    Object.entries(codeHeaders).forEach(([k, v]) => curlLines.push(`  -H '${k}: ${v}'`));
    if (includeBody) curlLines.push(`  --data '${bodyText.replace(/'/g, "'\\''")}'`);
    const curl = curlLines.join(' \\\n');

    // fetch
    const fetchHeaders = JSON.stringify(codeHeaders, null, 2)
      .split('\n')
      .map((line, i) => (i === 0 ? line : `  ${line}`))
      .join('\n');
    const fetchOpts = [`  method: '${method}'`, `  headers: ${fetchHeaders}`];
    if (includeBody) fetchOpts.push(`  body: ${JSON.stringify(bodyText)}`);
    const fetchSnippet = `const response = await fetch('${url}', {\n${fetchOpts.join(
      ',\n'
    )}\n});\nconst data = await response.text();`;

    // C# HttpClient
    const csLines = [
      'using var client = new HttpClient();',
      `var request = new HttpRequestMessage(HttpMethod.${
        method.charAt(0) + method.slice(1).toLowerCase()
      }, "${url}");`,
    ];
    Object.entries(codeHeaders).forEach(([k, v]) => {
      if (k.toLowerCase() === 'content-type') return; // set via StringContent below
      csLines.push(`request.Headers.Add("${k}", "${v}");`);
    });
    if (includeBody) {
      const escaped = bodyText.replace(/"/g, '""');
      csLines.push(
        `request.Content = new StringContent(@"${escaped}", System.Text.Encoding.UTF8, "${contentType}");`
      );
    }
    csLines.push('var response = await client.SendAsync(request);');
    csLines.push('var body = await response.Content.ReadAsStringAsync();');
    const csharp = csLines.join('\n');

    return { curl, fetch: fetchSnippet, csharp };
  }, [selected, resolvedUrl, customHeaders, hasBody, bodyText, contentType]);

  const snippetList = [
    { label: 'cURL', code: snippets.curl, tip: t('apiExplorer.snippetCurlTip') },
    { label: 'fetch()', code: snippets.fetch, tip: t('apiExplorer.snippetFetchTip') },
    { label: 'C# HttpClient', code: snippets.csharp, tip: t('apiExplorer.snippetCsharpTip') },
  ];

  // ---- Response formatting ----
  const prettyBody = useMemo(() => (response ? prettyJson(response.body) : null), [response]);

  const tabOptions = useMemo(
    () => [
      { value: 'body', label: <span title={t('apiExplorer.tabBodyTip')}>{t('apiExplorer.tabBody')}</span> },
      {
        value: 'headers',
        label: <span title={t('apiExplorer.tabHeadersTip')}>{t('apiExplorer.tabHeaders')}</span>,
      },
      {
        value: 'timing',
        label: <span title={t('apiExplorer.tabTimingTip')}>{t('apiExplorer.tabTiming')}</span>,
      },
      { value: 'code', label: <span title={t('apiExplorer.tabCodeTip')}>{t('apiExplorer.tabCode')}</span> },
    ],
    [t]
  );

  const tagLabel = (tag) =>
    tag === OTHER_TAG ? t('apiExplorer.otherGroup') : tag === SYSTEM_TAG ? t('nav.endpoints') : tag;

  // ---- Render ----
  if (loading) {
    return (
      <div className="view api-explorer">
        <PageHeader title={t('apiExplorer.title')} subtitle={t('apiExplorer.subtitle')} />
        <div className="api-explorer__loading">{t('common.loading')}</div>
      </div>
    );
  }

  const specUrl = `${base}${apiClient?.basePath || '/_sb/v1.0'}/openapi.json`;
  const specErrorBanner = loadError ? (
    <ErrorBanner
      className="api-explorer__spec-error"
      message={
        <>
          <strong>{t('apiExplorer.specErrorTitle', { url: specUrl })}</strong> {loadError}
        </>
      }
      onRetry={loadSpec}
    />
  ) : null;

  // Without the spec there are no management operations, but configured API endpoints can still be
  // explored; only show the error page alone when there is nothing at all to select.
  if (!spec && systemOps.length === 0) {
    return (
      <div className="view api-explorer">
        <PageHeader title={t('apiExplorer.title')} subtitle={t('apiExplorer.subtitle')} />
        {specErrorBanner || <ErrorBanner message={t('apiExplorer.specError')} onRetry={loadSpec} />}
        <p className="api-explorer__note">{t('apiExplorer.specErrorNote')}</p>
      </div>
    );
  }

  return (
    <div className="view api-explorer">
      <PageHeader
        title={t('apiExplorer.title')}
        subtitle={spec?.info?.title ? `${spec.info.title} · ${t('apiExplorer.subtitle')}` : t('apiExplorer.subtitle')}
      />

      {specErrorBanner}
      {specErrorBanner && <p className="api-explorer__note">{t('apiExplorer.specErrorPartial')}</p>}

      <div className="api-explorer__layout">
        {/* Full-width operation dropdown: categories are optgroups, operations are options */}
        <div className="api-explorer__selectbar">
          <label
            className="api-explorer__select-label"
            htmlFor="ax-operation"
            title={t('apiExplorer.operationsTip')}
          >
            {t('apiExplorer.operations')}
          </label>
          <select
            id="ax-operation"
            className="sb-input api-explorer__select"
            title={t('apiExplorer.operationsTip')}
            value={selectedKey || ''}
            onChange={(e) => {
              const op = operationsByKey.get(e.target.value);
              if (op) selectOperation(op);
            }}
          >
            <option value="" disabled>
              {t('apiExplorer.selectPrompt')}
            </option>
            {groups.map((group) => (
              <optgroup key={group.tag} label={`${tagLabel(group.tag)} (${group.operations.length})`}>
                {group.operations.map((op) => (
                  <option key={op.key} value={op.key}>
                    {op.method} {op.path}
                    {op.summary ? ` — ${op.summary}` : ''}
                  </option>
                ))}
              </optgroup>
            ))}
          </select>

          <label className="api-explorer__select-label" htmlFor="ax-route-search" title={t('apiExplorer.routeSearchTip')}>
            {t('apiExplorer.routeSearch')}
          </label>
          <input
            id="ax-route-search"
            type="search"
            className="sb-input api-explorer__select"
            value={routeSearch}
            onChange={(e) => setRouteSearch(e.target.value)}
            placeholder={t('apiExplorer.routeSearchPlaceholder')}
            title={t('apiExplorer.routeSearchTip')}
          />
          {systemTotal > systemOps.length && (
            <p className="api-explorer__hint" role="note" title={t('apiExplorer.routesTruncatedTip')}>
              {t('apiExplorer.routesTruncated', { shown: systemOps.length, total: systemTotal })}
            </p>
          )}

          {history.length > 0 && (
            <Collapsible
              title={<span title={t('apiExplorer.recentTip')}>{t('apiExplorer.recent')}</span>}
              defaultOpen={false}
              className="api-explorer__recent"
            >
              <ul className="api-explorer__recent-list">
                {history.map((entry, i) => (
                  <li key={`${entry.method}-${entry.path}-${entry.ts}-${i}`}>
                    <button
                      type="button"
                      className="api-explorer__op"
                      title={t('apiExplorer.recentItemTip', {
                        method: entry.method,
                        path: entry.path,
                        status: entry.status ?? '—',
                      })}
                      onClick={() => loadFromHistory(entry)}
                    >
                      <MethodBadge method={entry.method} />
                      <span className="api-explorer__op-path">{entry.path}</span>
                      {entry.status != null && <StatusBadge status={entry.status} />}
                    </button>
                  </li>
                ))}
              </ul>
            </Collapsible>
          )}
        </div>

        {/* Request builder, then the response below it */}
        <section className="api-explorer__main" aria-label={t('apiExplorer.requestBuilder')}>
          {!selected ? (
            <div title={t('apiExplorer.selectPromptTip')}>
              <EmptyState
                icon={<Icons.Terminal size={28} />}
                message={t('apiExplorer.selectPrompt')}
                hint={t('apiExplorer.selectHint')}
              />
            </div>
          ) : (
            <>
              <div className="api-explorer__op-header">
                <div className="api-explorer__op-title">
                  <MethodBadge method={selected.method} />
                  <span className="api-explorer__op-title-path" title={t('apiExplorer.opPathTip')}>
                    {selected.path}
                  </span>
                </div>
                {selected.summary && (
                  <p className="api-explorer__op-desc">{selected.summary}</p>
                )}
                {selected.operationId && (
                  <p className="api-explorer__op-id" title={t('apiExplorer.opIdTip')}>
                    {selected.operationId}
                  </p>
                )}
              </div>

              {/* Parameters */}
              {(pathParams.length > 0 || queryParams.length > 0) && (
                <div className="api-explorer__section">
                  <h3 className="api-explorer__section-title" title={t('apiExplorer.parametersTip')}>
                    {t('apiExplorer.parameters')}
                  </h3>
                  <div className="api-explorer__params">
                    {[...pathParams, ...queryParams].map((p) => {
                      const tip = t('apiExplorer.paramTip', {
                        location: p.in === 'path' ? t('apiExplorer.inPath') : t('apiExplorer.inQuery'),
                        name: p.name,
                        required: p.required ? t('apiExplorer.paramRequired') : '',
                        description: p.description || '',
                      }).trim();
                      return (
                        <label
                          key={`${p.in}:${p.name}`}
                          className="api-explorer__field"
                          title={tip}
                        >
                          <span className="api-explorer__field-label">
                            <span className="api-explorer__param-name">{p.name}</span>
                            {p.required && (
                              <span className="api-explorer__required" title={t('apiExplorer.requiredTip')}>
                                *
                              </span>
                            )}
                            <Badge
                              tone={p.in === 'path' ? 'accent' : 'info'}
                              title={p.in === 'path' ? t('apiExplorer.inPathTip') : t('apiExplorer.inQueryTip')}
                            >
                              {p.in === 'path' ? t('apiExplorer.inPath') : t('apiExplorer.inQuery')}
                            </Badge>
                          </span>
                          <input
                            type="text"
                            className="sb-input api-explorer__mono-input"
                            title={tip}
                            value={getParam(p)}
                            placeholder={p.schema?.example != null ? String(p.schema.example) : ''}
                            onChange={(e) => setParam(p, e.target.value)}
                          />
                          {p.description && (
                            <span className="api-explorer__field-hint">{p.description}</span>
                          )}
                        </label>
                      );
                    })}
                  </div>
                </div>
              )}

              {/* Headers */}
              <div className="api-explorer__section">
                <h3 className="api-explorer__section-title" title={t('apiExplorer.headersTip')}>
                  {t('apiExplorer.headers')}
                </h3>
                <div className="api-explorer__headers">
                  {headerRows.map((row) => (
                    <div key={row.id} className="api-explorer__header-row">
                      <input
                        type="text"
                        className="sb-input"
                        title={t('apiExplorer.headerNameTip')}
                        placeholder={t('apiExplorer.headerName')}
                        value={row.key}
                        onChange={(e) => updateHeader(row.id, { key: e.target.value })}
                      />
                      <input
                        type="text"
                        className="sb-input"
                        title={t('apiExplorer.headerValueTip')}
                        placeholder={t('apiExplorer.headerValue')}
                        value={row.value}
                        onChange={(e) => updateHeader(row.id, { value: e.target.value })}
                      />
                      <Tooltip tip={t('apiExplorer.removeHeaderTip')}>
                        <button
                          type="button"
                          className="sb-btn sb-btn--ghost api-explorer__icon-btn"
                          onClick={() => removeHeader(row.id)}
                          aria-label={t('apiExplorer.removeHeaderTip')}
                        >
                          <Icons.Close size={16} />
                        </button>
                      </Tooltip>
                    </div>
                  ))}
                  <button
                    type="button"
                    className="sb-btn sb-btn--ghost"
                    title={t('apiExplorer.addHeaderTip')}
                    onClick={addHeader}
                  >
                    <Icons.Plus size={16} />
                    <span>{t('apiExplorer.addHeader')}</span>
                  </button>
                </div>
                <label
                  className="api-explorer__field api-explorer__content-type"
                  title={t('apiExplorer.contentTypeTip')}
                >
                  <span className="api-explorer__field-label" title={t('apiExplorer.contentTypeTip')}>
                    {t('apiExplorer.contentType')}
                  </span>
                  <select
                    className="sb-input"
                    title={t('apiExplorer.contentTypeTip')}
                    value={contentType}
                    onChange={(e) => setContentType(e.target.value)}
                  >
                    {CONTENT_TYPES.map((ct) => (
                      <option key={ct} value={ct}>
                        {ct}
                      </option>
                    ))}
                  </select>
                </label>
              </div>

              {/* Body */}
              {hasBody && (
                <div className="api-explorer__section">
                  <h3 className="api-explorer__section-title" title={t('apiExplorer.requestBodySectionTip')}>
                    {t('apiExplorer.requestBody')}
                  </h3>
                  <textarea
                    className="api-explorer__body-editor"
                    title={t('apiExplorer.requestBodyTip')}
                    value={bodyText}
                    spellCheck={false}
                    rows={8}
                    placeholder={t('apiExplorer.bodyPlaceholder')}
                    onChange={(e) => {
                      setBodyText(e.target.value);
                      if (bodyError) setBodyError(null);
                    }}
                  />
                  {bodyError && (
                    <p className="api-explorer__inline-error" role="alert">
                      {t('apiExplorer.invalidJson')}: {bodyError}
                    </p>
                  )}
                </div>
              )}

              {/* Resolved URL + execute */}
              <div className="api-explorer__section">
                <h3 className="api-explorer__section-title" title={t('apiExplorer.resolvedUrlTip')}>
                  {t('apiExplorer.resolvedUrl')}
                </h3>
                <div className="api-explorer__url">
                  <code className="api-explorer__url-text" title={t('apiExplorer.resolvedUrlTip')}>
                    {resolvedUrl}
                  </code>
                  <CopyButton value={resolvedUrl} title={t('apiExplorer.copyUrlTip')} />
                </div>
                <div className="api-explorer__actions">
                  <button
                    type="button"
                    className="sb-btn sb-btn--primary"
                    title={running ? t('apiExplorer.runningTip') : t('apiExplorer.executeTip')}
                    onClick={handleExecute}
                    disabled={running}
                  >
                    {running ? (
                      t('apiExplorer.running')
                    ) : (
                      <>
                        <Icons.ArrowRight size={16} />
                        <span>{t('apiExplorer.execute')}</span>
                      </>
                    )}
                  </button>
                  {requiresConfirm && (
                    <span className="api-explorer__warn-note" title={t('apiExplorer.confirmHintTip')}>
                      <Icons.Warning size={14} /> {t('apiExplorer.confirmHint')}
                    </span>
                  )}
                </div>
              </div>

              {/* Response */}
              {responseError && <ErrorBanner message={responseError} onRetry={runExecute} />}

              {response && (
                <div className="api-explorer__section api-explorer__response">
                  <div className="api-explorer__response-summary" title={t('apiExplorer.responseTip')}>
                    <StatusBadge
                      status={response.status}
                      label={`${response.status} ${response.statusText}`}
                      title={t('apiExplorer.responseStatusTip')}
                    />
                    <span className="api-explorer__meta" title={t('apiExplorer.durationTip')}>
                      {t('apiExplorer.duration')}: {fmt.duration(response.durationMs)}
                    </span>
                    <span className="api-explorer__meta" title={t('apiExplorer.sizeTip')}>
                      {t('apiExplorer.size')}: {fmt.bytes(response.bytes)}
                    </span>
                  </div>

                  <div className="api-explorer__tabs" title={t('apiExplorer.responseTabsTip')}>
                    <Segmented
                      options={tabOptions}
                      value={responseTab}
                      onChange={setResponseTab}
                      ariaLabel={t('apiExplorer.responseTabs')}
                    />
                  </div>

                  {responseTab === 'body' && (
                    <div className="api-explorer__code-block">
                      <div className="api-explorer__code-toolbar">
                        <CopyButton value={response.body} title={t('apiExplorer.copyBodyTip')} />
                      </div>
                      <pre className="api-explorer__pre" title={t('apiExplorer.tabBodyTip')}>
                        {prettyBody != null ? prettyBody : response.body || t('apiExplorer.emptyBody')}
                      </pre>
                    </div>
                  )}

                  {responseTab === 'headers' && (
                    <div className="api-explorer__code-block">
                      <div className="api-explorer__code-toolbar">
                        <CopyButton
                          value={Object.entries(response.headers)
                            .map(([k, v]) => `${k}: ${v}`)
                            .join('\n')}
                          title={t('apiExplorer.copyHeadersTip')}
                        />
                      </div>
                      <table className="api-explorer__headers-table">
                        <tbody>
                          {Object.entries(response.headers).map(([k, v]) => (
                            <tr key={k}>
                              <th scope="row" title={t('apiExplorer.headerRowTip', { name: k })}>
                                {k}
                              </th>
                              <td title={v}>{v}</td>
                            </tr>
                          ))}
                        </tbody>
                      </table>
                    </div>
                  )}

                  {responseTab === 'timing' && (
                    <dl className="api-explorer__timing">
                      <div>
                        <dt title={t('apiExplorer.responseStatusTip')}>{t('apiExplorer.status')}</dt>
                        <dd>
                          {response.status} {response.statusText}
                        </dd>
                      </div>
                      <div>
                        <dt title={t('apiExplorer.durationTip')}>{t('apiExplorer.duration')}</dt>
                        <dd>{fmt.duration(response.durationMs)}</dd>
                      </div>
                      <div>
                        <dt title={t('apiExplorer.sizeTip')}>{t('apiExplorer.size')}</dt>
                        <dd>{fmt.bytes(response.bytes)}</dd>
                      </div>
                    </dl>
                  )}

                  {responseTab === 'code' && (
                    <div className="api-explorer__snippets">
                      {snippetList.map((snip) => (
                        <div className="api-explorer__code-block" key={snip.label}>
                          <div className="api-explorer__code-toolbar">
                            <span className="api-explorer__code-label" title={snip.tip}>
                              {snip.label}
                            </span>
                            <CopyButton
                              value={snip.code}
                              title={t('apiExplorer.copySnippetTip', { name: snip.label })}
                            />
                          </div>
                          <pre className="api-explorer__pre" title={t('apiExplorer.codeSectionTip')}>
                            {snip.code}
                          </pre>
                        </div>
                      ))}
                    </div>
                  )}
                </div>
              )}

              {/* Generated code is also available before executing. */}
              {!response && !responseError && (
                <div className="api-explorer__section">
                  <h3 className="api-explorer__section-title" title={t('apiExplorer.codeSectionTip')}>
                    {t('apiExplorer.tabCode')}
                  </h3>
                  <div className="api-explorer__snippets">
                    {snippetList.map((snip) => (
                      <div className="api-explorer__code-block" key={snip.label}>
                        <div className="api-explorer__code-toolbar">
                          <span className="api-explorer__code-label" title={snip.tip}>
                              {snip.label}
                            </span>
                          <CopyButton
                              value={snip.code}
                              title={t('apiExplorer.copySnippetTip', { name: snip.label })}
                            />
                        </div>
                        <pre className="api-explorer__pre" title={t('apiExplorer.codeSectionTip')}>
                            {snip.code}
                          </pre>
                      </div>
                    ))}
                  </div>
                </div>
              )}
            </>
          )}
        </section>
      </div>

      <ConfirmModal
        open={confirmOpen}
        onCancel={() => setConfirmOpen(false)}
        onConfirm={confirmExecute}
        variant="danger"
        title={t('apiExplorer.confirmTitle')}
        message={t('apiExplorer.confirmMessage', {
          method: selected?.method || '',
          path: selected?.path || '',
        })}
        confirmLabel={t('apiExplorer.execute')}
      />
    </div>
  );
}

export default ApiExplorerView;
