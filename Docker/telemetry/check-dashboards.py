#!/usr/bin/env python3
"""
Check the provisioned Switchboard Grafana dashboards against the instruments Switchboard exports.

Every Prometheus query (panel targets and template variable queries) must name only metrics that exist:
the instruments created in src/Switchboard.Core (parsed from the C# source, so a renamed or removed instrument
fails the check) and the Watson webserver instruments listed below. The OpenTelemetry Collector exports them with
dots turned into underscores and no added suffixes (add_metric_suffixes: false in otel-collector-config.yaml);
histograms are queried through their _bucket, _count, and _sum series.

Also checked:
- switchboard_tcp_connections_total is always filtered on outcome, because a relayed connection is counted twice
  (outcome relayed when the relay starts, and clean, reset_or_timeout, or drained when it closes).
- Each dashboard has the instance, listener, endpoint or tcp_endpoint, and origin variables (F13.1).
- UIDs are unique, and every /d/<uid> link names a provisioned dashboard.

Usage: python3 Docker/telemetry/check-dashboards.py [repository root]
Exit code 0 when every check passes, 1 otherwise. Needs only the Python 3 standard library.
"""

import json
import os
import re
import sys

# Watson 8 webserver instruments (WatsonWebserver.Core telemetry), subscribed by TelemetryService. They are not in
# Switchboard's source; update this list when the Watson package changes them.
WATSON_INSTRUMENTS = {
    'http.server.request.duration': 'Histogram',
    'http.server.request.body.size': 'Histogram',
    'http.server.response.body.size': 'Histogram',
    'http.server.active_requests': 'UpDownCounter',
    'watson.server.up': 'ObservableGauge',
    'watson.server.uptime': 'ObservableGauge',
    'watson.server.connections.active': 'UpDownCounter',
    'watson.server.connections.total': 'Counter',
    'watson.server.connections.denied': 'Counter',
    'watson.server.received.bytes': 'Counter',
    'watson.server.sent.bytes': 'Counter',
    'watson.server.exceptions': 'Counter',
    'watson.server.requests.aborted': 'Counter',
    'watson.server.requests.disconnected': 'Counter',
    'watson.route.matches': 'Counter',
    'watson.route.unmatched': 'Counter',
    'watson.auth.requests': 'Counter',
    'watson.websocket.sessions.active': 'UpDownCounter',
    'watson.websocket.sessions.total': 'Counter',
    'watson.websocket.handshake.failures': 'Counter',
}

CREATE_RE = re.compile(
    r'\.Create(Counter|Histogram|UpDownCounter|ObservableGauge|ObservableCounter|ObservableUpDownCounter|Gauge)'
    r'<[^>]*>\(\s*"([^"]+)"')

PROMQL_FUNCTIONS = {
    'abs', 'absent', 'absent_over_time', 'ceil', 'changes', 'clamp', 'clamp_max', 'clamp_min', 'day_of_month',
    'day_of_week', 'day_of_year', 'days_in_month', 'delta', 'deriv', 'exp', 'floor', 'histogram_quantile',
    'histogram_avg', 'histogram_count', 'histogram_sum', 'histogram_fraction', 'histogram_stddev', 'histogram_stdvar',
    'holt_winters', 'hour', 'idelta', 'increase', 'irate', 'label_join', 'label_replace', 'ln', 'log2', 'log10',
    'minute', 'month', 'predict_linear', 'rate', 'resets', 'round', 'scalar', 'sgn', 'sort', 'sort_desc', 'sqrt',
    'time', 'timestamp', 'vector', 'year', 'avg_over_time', 'min_over_time', 'max_over_time', 'sum_over_time',
    'count_over_time', 'quantile_over_time', 'stddev_over_time', 'stdvar_over_time', 'last_over_time',
    'present_over_time', 'sum', 'min', 'max', 'avg', 'group', 'stddev', 'stdvar', 'count', 'count_values', 'bottomk',
    'topk', 'quantile', 'limitk', 'limit_ratio',
}
PROMQL_KEYWORDS = {'by', 'without', 'on', 'ignoring', 'group_left', 'group_right', 'bool', 'and', 'or', 'unless',
                   'offset', 'inf', 'nan', 'atan2'}

REQUIRED_VARIABLES = ('instance', 'listener', 'origin')
HISTOGRAM_SUFFIXES = ('_bucket', '_count', '_sum')


def exported_instruments(root):
    """Map Prometheus metric name to instrument kind, from the C# source and the Watson list."""
    names = {}
    src = os.path.join(root, 'src')
    for directory, dirs, files in os.walk(src):
        rel = os.path.relpath(directory, src)
        top = rel.split(os.sep)[0]
        if top.startswith('Test') or 'bin' in rel.split(os.sep) or 'obj' in rel.split(os.sep):
            continue
        for f in files:
            if not f.endswith('.cs'):
                continue
            with open(os.path.join(directory, f), encoding='utf-8-sig') as fh:
                text = fh.read()
            for kind, name in CREATE_RE.findall(text):
                names[name.replace('.', '_')] = kind
    for name, kind in WATSON_INSTRUMENTS.items():
        names[name.replace('.', '_')] = kind
    return names


def substitute_variables(expr):
    expr = re.sub(r'\$__(rate_interval|range|interval)\b', '5m', expr)
    expr = re.sub(r'\$\{[^}]+\}', 'x', expr)
    expr = re.sub(r'\$[A-Za-z_][A-Za-z0-9_]*', '1', expr)
    return expr


def metric_names(expr):
    """Return (metric names, selectors) referenced by a PromQL expression; selectors are (name, body) pairs."""
    expr = substitute_variables(expr)
    names = []
    selectors = []
    # Selectors with a body; capture __name__ matchers too.
    for m in re.finditer(r'([A-Za-z_:][A-Za-z0-9_:]*)?\{([^}]*)\}', expr):
        name, body = m.group(1), m.group(2)
        if name and name not in PROMQL_FUNCTIONS and name not in PROMQL_KEYWORDS:
            selectors.append((name, body))
        for nm in re.finditer(r'__name__\s*(=~|=)\s*"([^"]*)"', body):
            for alt in nm.group(2).split('|'):
                names.append(alt)
                selectors.append((alt, body))
    stripped = re.sub(r'\{[^}]*\}', ' ', expr)
    stripped = re.sub(r'"(?:[^"\\]|\\.)*"', ' ', stripped)
    stripped = re.sub(r'`[^`]*`', ' ', stripped)
    stripped = re.sub(r'\b(by|without|on|ignoring|group_left|group_right)\s*\([^)]*\)', ' ', stripped)
    stripped = re.sub(r'\[[^\]]*\]', ' ', stripped)
    stripped = re.sub(r'\boffset\s+\S+', ' ', stripped)
    for m in re.finditer(r'(?<![A-Za-z0-9_.])([A-Za-z_:][A-Za-z0-9_:]*)(\s*\()?', stripped):
        ident, call = m.group(1), m.group(2)
        if call:
            continue
        if ident.lower() in PROMQL_KEYWORDS:
            continue
        if re.fullmatch(r'\d+[smhdwy]', ident):
            continue
        names.append(ident)
    return names, selectors


def check_name(name, instruments):
    if name in instruments:
        if instruments[name] == 'Histogram':
            return 'histogram %s must be queried as %s_bucket, _count, or _sum' % (name, name)
        return None
    for suffix in HISTOGRAM_SUFFIXES:
        if name.endswith(suffix):
            base = name[: -len(suffix)]
            if instruments.get(base) == 'Histogram':
                return None
            if base in instruments:
                return '%s is not a histogram, so %s does not exist' % (base, name)
    return '%s is not an exported instrument' % name


def prom_queries(dashboard):
    """Yield (where, expr) for every Prometheus query in a dashboard."""
    def is_prom(ds):
        if ds is None:
            return True
        if isinstance(ds, str):
            return ds.lower() in ('prometheus', '-- mixed --', '')
        return ds.get('type', 'prometheus') == 'prometheus' and ds.get('uid') not in ('-- Mixed --',)

    def panels(ps):
        for p in ps:
            yield p
            for q in panels(p.get('panels') or []):
                yield q

    for p in panels(dashboard.get('panels') or []):
        for t in p.get('targets') or []:
            ds = t.get('datasource', p.get('datasource'))
            if 'expr' in t and is_prom(ds):
                yield 'panel "%s" target %s' % (p.get('title'), t.get('refId')), t['expr']
    for v in (dashboard.get('templating') or {}).get('list') or []:
        if v.get('type') != 'query' or not is_prom(v.get('datasource')):
            continue
        q = v.get('query')
        q = q.get('query') if isinstance(q, dict) else q
        if not q:
            continue
        m = re.match(r'\s*label_values\((.*),\s*[A-Za-z_][A-Za-z0-9_]*\s*\)\s*$', q)
        if m:
            q = m.group(1)
        elif re.match(r'\s*label_values\(', q):
            continue
        yield 'variable "%s"' % v.get('name'), q


def dashboard_links(dashboard):
    blob = json.dumps(dashboard)
    return set(re.findall(r'/d/([A-Za-z0-9_-]+)', blob))


def main():
    root = os.path.abspath(sys.argv[1] if len(sys.argv) > 1 else os.path.join(os.path.dirname(__file__), '..', '..'))
    instruments = exported_instruments(root)
    if not instruments:
        print('error: no instruments found under %s/src' % root)
        return 1
    folder = os.path.join(root, 'Docker', 'telemetry', 'grafana', 'dashboards', 'switchboard')
    errors = []
    uids = {}
    links = []
    count_queries = 0
    files = []
    for directory, dirs, fs in os.walk(folder):
        dirs.sort()
        for f in sorted(fs):
            if f.endswith('.json'):
                files.append(os.path.join(directory, f))
    for path in files:
        rel = os.path.relpath(path, root)
        with open(path, encoding='utf-8') as fh:
            try:
                d = json.load(fh)
            except ValueError as e:
                errors.append('%s: invalid JSON: %s' % (rel, e))
                continue
        uid = d.get('uid')
        if not uid:
            errors.append('%s: no uid' % rel)
        elif uid in uids:
            errors.append('%s: uid %s is also used by %s' % (rel, uid, uids[uid]))
        else:
            uids[uid] = rel
        links.extend((rel, target) for target in dashboard_links(d))
        variables = {v.get('name') for v in (d.get('templating') or {}).get('list') or []}
        for name in REQUIRED_VARIABLES:
            if name not in variables:
                errors.append('%s: missing the %s variable' % (rel, name))
        if 'endpoint' not in variables and 'tcp_endpoint' not in variables:
            errors.append('%s: missing an endpoint or tcp_endpoint variable' % rel)
        for where, expr in prom_queries(d):
            count_queries += 1
            names, selectors = metric_names(expr)
            for name in names:
                problem = check_name(name, instruments)
                if problem:
                    errors.append('%s: %s: %s' % (rel, where, problem))
            for name, body in selectors:
                if name == 'switchboard_tcp_connections_total' and not re.search(r'\boutcome\s*(=~|!~|!=|=)', body):
                    if where.startswith('variable'):
                        continue
                    errors.append('%s: %s: switchboard_tcp_connections_total without an outcome filter counts relayed '
                                  'connections twice (at relay and at close)' % (rel, where))
            if re.search(r'\bswitchboard_tcp_connections_total\b(?!\s*\{)', expr) and not where.startswith('variable'):
                errors.append('%s: %s: switchboard_tcp_connections_total without an outcome filter' % (rel, where))
    for rel, target in links:
        if target not in uids:
            errors.append('%s: link to /d/%s, which no provisioned dashboard has' % (rel, target))

    for e in errors:
        print('FAIL ' + e)
    print('%d dashboards, %d Prometheus queries, %d known instruments: %s'
          % (len(files), count_queries, len(instruments), 'OK' if not errors else '%d problem(s)' % len(errors)))
    return 0 if not errors and files else 1


if __name__ == '__main__':
    sys.exit(main())
