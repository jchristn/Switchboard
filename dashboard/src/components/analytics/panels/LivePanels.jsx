// The Live view's panels (../../../../../archive/V7_ANALYTICS_PLAN.md "All listeners"): AN-37 Live now (requests per second over the last
// 10 seconds, requests in flight, and open connections, per listener and protocol, with WebSocket tunnels and SSE
// streams) and AN-25 the drain monitor (the instance's own drain and every draining origin: requests in flight, TCP
// connections left, and affinity pins held until, with a countdown). Both read `GET /analytics/live`, which this view
// reloads every few seconds by itself (the toolbar's auto refresh takes over when it is set); the chart is the
// readings collected since the view opened, kept in the browser.

import { useCallback, useEffect, useState } from 'react';
import { Link, useNavigate } from 'react-router-dom';
import { useTranslation } from 'react-i18next';
import { Badge, Segmented } from '../../ui';
import ChartFrame from '../ChartFrame';
import MultiLineChart from '../MultiLineChart';
import { frameState, useAnalytics, usePanelSetting } from '../AnalyticsContext';
import { useAnalyticsFormat } from '../../../hooks/useAnalyticsFormat';
import { useFormatters } from '../../../hooks/useFormatters';
import { PROTOCOLS, TCP_PROTOCOLS, styleForSeries } from '../../../utils/analytics';
import { timeTable, useLive } from './connectionKit';
import './LivePanels.css';

/** How often the Live view reloads the live route when the toolbar's auto refresh is off. */
export const LIVE_POLL_MS = 5000;

/** Readings kept for the chart: ten minutes at the default poll. */
export const LIVE_HISTORY = 120;

/** The three live measures the chart can draw, each read from the response and from a listener. */
export const LIVE_MEASURES = {
  rps: { total: (live) => live?.requestsPerSecond ?? null, listener: (entry) => entry?.requestsPerSecond ?? null },
  active: { total: (live) => live?.activeRequests ?? null, listener: (entry) => entry?.activeRequests ?? null },
  open: { total: (live) => live?.openConnections ?? null, listener: (entry) => entry?.openConnections ?? null },
};

/** Tone of an instance state badge. */
export function stateTone(state) {
  if (state === 'Ready') return 'success';
  if (state === 'Drained') return 'warning';
  if (state === 'ShuttingDown') return 'danger';
  if (state === 'Starting') return 'info';
  return 'neutral';
}

/**
 * Append a live response to the readings kept for the chart, once per `asOfUtc`, keeping the newest `limit`.
 * A reading holds the totals and each listener's values, so the chart can be redrawn per listener.
 */
export function appendReading(history, live, limit = LIVE_HISTORY) {
  if (!live?.asOfUtc) return history;
  const time = new Date(live.asOfUtc).getTime();
  if (history.length && history[history.length - 1].time >= time) return history;
  const listeners = Object.fromEntries((live.listeners ?? []).map((entry) => [entry.listenerId, entry]));
  const draining = Object.fromEntries((live.drainingOrigins ?? []).map((entry) => [entry.identifier, entry]));
  const next = [...history, { time, live, listeners, draining }];
  return next.length > limit ? next.slice(next.length - limit) : next;
}

/**
 * Reload the page's data every LIVE_POLL_MS while the toolbar's auto refresh is off and the tab is visible, unless
 * paused. Returns [paused, setPaused].
 */
function useLivePolling() {
  const { params, refresh } = useAnalytics();
  const [paused, setPaused] = useState(false);
  useEffect(() => {
    if (paused || params.refresh || !refresh) return undefined;
    const id = setInterval(() => {
      if (typeof document !== 'undefined' && document.hidden) return;
      refresh();
    }, LIVE_POLL_MS);
    return () => clearInterval(id);
  }, [paused, params.refresh, refresh]);
  return [paused, setPaused];
}

/** The readings collected from every live response this view received. */
function useLiveHistory(live) {
  const [history, setHistory] = useState([]);
  useEffect(() => {
    if (live) setHistory((previous) => appendReading(previous, live));
  }, [live]);
  return history;
}

/** One second ticks for countdowns. */
function useNow(active) {
  const [now, setNow] = useState(() => Date.now());
  useEffect(() => {
    if (!active) return undefined;
    const id = setInterval(() => setNow(Date.now()), 1000);
    return () => clearInterval(id);
  }, [active]);
  return now;
}

/** Listener rows of the live table, narrowed to the toolbar's listener filter, by id. */
export function liveRows(live, params) {
  const chosen = String(params.listener || '')
    .split(',')
    .map((value) => value.trim().toLowerCase())
    .filter(Boolean);
  const connections = live?.connections ?? [];
  return (live?.listeners ?? [])
    .filter((entry) => !chosen.length || chosen.includes(String(entry.listenerId).toLowerCase()))
    .map((entry) => ({
      ...entry,
      id: entry.listenerId,
      protocols: connections
        .filter((row) => row.listenerId === entry.listenerId)
        .sort((a, b) => PROTOCOLS.indexOf(a.protocol) - PROTOCOLS.indexOf(b.protocol)),
    }));
}

/** AN-37: the present on this instance, and how it moved since the view opened. */
export function LiveNowPanel({ result, history, paused, onPause }) {
  const { t } = useTranslation();
  const f = useAnalyticsFormat();
  const fmt = useFormatters();
  const navigate = useNavigate();
  const { catalog, params, historyLinkFor } = useAnalytics();
  const [measure, setMeasure] = usePanelSetting('live.measure', Object.keys(LIVE_MEASURES), 'rps');
  const live = result.data;
  const rows = liveRows(live, params);
  const format = measure === 'rps' ? f.rate : f.exact;
  const times = history.map((reading) => reading.time);
  const ids = rows.map((row) => row.id);
  const series = [
    {
      key: '__total',
      label: t('analytics.liveNow.total'),
      color: 'var(--color-text)',
      dash: '',
      width: 2.5,
      values: history.map((reading) => LIVE_MEASURES[measure].total(reading.live)),
    },
    ...ids.slice(0, 7).map((id, index) => ({
      key: id,
      label: id,
      ...styleForSeries(id, index),
      values: history.map((reading) => (reading.listeners[id] ? LIVE_MEASURES[measure].listener(reading.listeners[id]) : null)),
    })),
  ];
  const measureLabel = t(`analytics.liveNow.measures.${measure}`);
  const title = t('analytics.liveNow.title');
  const others = live?.otherInstances ?? [];

  // A reading opens Request History (or TCP Sessions for a TCP listener filter) for the poll interval before it.
  const onSelect = useCallback(
    (index) => {
      const time = times[index];
      if (time === undefined) return;
      const previous = index > 0 ? times[index - 1] : time - LIVE_POLL_MS;
      const href = historyLinkFor({ fromMs: previous, toMs: time + 1000 });
      if (href) navigate(href);
    },
    [times, historyLinkFor, navigate]
  );

  const table = {
    columns: [
      { key: 'id', label: t('analytics.liveNow.colListener') },
      { key: 'type', label: t('analytics.liveNow.colType'), render: (row) => t(`analytics.listenerTypes.${row.type}`, { defaultValue: row.type }) },
      { key: 'rps', label: t('analytics.liveNow.colRps'), align: 'right', render: (row) => f.rate(row.requestsPerSecond), csv: (row) => row.requestsPerSecond },
      { key: 'active', label: t('analytics.liveNow.colActive'), align: 'right', render: (row) => f.exact(row.activeRequests), csv: (row) => row.activeRequests },
      { key: 'open', label: t('analytics.liveNow.colOpen'), align: 'right', render: (row) => f.exact(row.openConnections), csv: (row) => row.openConnections },
      {
        key: 'protocols',
        label: t('analytics.liveNow.colProtocols'),
        render: (row) => row.protocols.map((entry) => `${t(`analytics.protocols.${entry.protocol}`, { defaultValue: entry.protocol })} ${f.exact(entry.open)}`).join(', ') || '-',
        csv: (row) => row.protocols.map((entry) => `${entry.protocol}=${entry.open}`).join(' '),
      },
      { key: 'peak', label: t('analytics.liveNow.colPeak'), align: 'right', render: (row) => f.exact(row.peakConnectionsLastHour), csv: (row) => row.peakConnectionsLastHour },
    ],
    rows,
    rowKey: (row) => row.id,
  };
  const summary = live
    ? t('analytics.liveNow.summary', {
        rps: f.rate(live.requestsPerSecond),
        active: f.exact(live.activeRequests),
        open: f.exact(live.openConnections),
        ws: f.exact(live.webSocketTunnelsOpen),
        sse: f.exact(live.sseStreamsOpen),
        time: fmt.time(live.asOfUtc),
      })
    : '';
  const asOf = live?.asOfUtc ? t('analytics.liveNow.asOf', { time: fmt.time(live.asOfUtc), id: live.instanceId }) : null;
  const pollNote = params.refresh
    ? t('analytics.liveNow.toolbarRefresh', { seconds: params.refresh })
    : paused
      ? t('analytics.liveNow.pausedNote')
      : t('analytics.liveNow.polling', { seconds: LIVE_POLL_MS / 1000 });

  return (
    <ChartFrame
      title={title}
      help={t('analytics.liveNow.help')}
      legend={times.length > 1 ? series.map((item) => ({ key: item.key, label: item.label, color: item.color, dash: item.dash })) : []}
      summary={summary}
      note={[asOf, pollNote].filter(Boolean).join(' ')}
      state={frameState(result, catalog, () => false)}
      table={timeTable(times, series, format, t, fmt)}
      exportName="live-now"
      historyHref={historyLinkFor()}
      actions={
        <>
          <Segmented
            size="sm"
            ariaLabel={t('analytics.liveNow.measureLabel')}
            value={measure}
            onChange={setMeasure}
            options={Object.keys(LIVE_MEASURES).map((value) => ({
              value,
              label: t(`analytics.liveNow.measures.${value}`),
              title: t(`analytics.liveNow.measureTips.${value}`),
            }))}
          />
          {params.refresh ? null : (
            <button
              type="button"
              className="sb-btn sb-btn--ghost sb-an-small-btn"
              aria-pressed={paused}
              title={t(paused ? 'analytics.liveNow.resumeTip' : 'analytics.liveNow.pauseTip')}
              onClick={() => onPause(!paused)}
            >
              {t(paused ? 'analytics.liveNow.resume' : 'analytics.liveNow.pause')}
            </button>
          )}
        </>
      }
    >
      <div className="sb-an-live">
        {times.length > 1 ? (
          <MultiLineChart times={times} series={series} formatValue={format} onSelect={onSelect} ariaLabel={`${title}: ${measureLabel}`} height={240} />
        ) : (
          <p className="sb-an-live__waiting" role="status">
            {t('analytics.liveNow.collecting')}
          </p>
        )}
        <table className="sb-an-live__table">
          <caption className="sb-an-live__caption">{t('analytics.liveNow.tableCaption')}</caption>
          <thead>
            <tr>
              {table.columns.map((column) => (
                <th key={column.key} scope="col" style={{ textAlign: column.align || undefined }}>
                  {column.label}
                </th>
              ))}
            </tr>
          </thead>
          <tbody>
            {rows.map((row) => {
              const href = historyLinkFor({ listener: row.id, protocol: row.type === 'Tcp' ? TCP_PROTOCOLS.join(',') : undefined });
              return (
                <tr key={row.id}>
                  {table.columns.map((column) => (
                    <td key={column.key} style={{ textAlign: column.align || undefined }}>
                      {column.key === 'id' ? (
                        <span className="sb-an-live__name">
                          {href ? (
                            <Link className="sb-an-link" to={href} title={t('analytics.liveNow.openTip', { id: row.id })}>
                              {row.id}
                            </Link>
                          ) : (
                            row.id
                          )}
                          {!row.bound ? <Badge tone="warning">{t('analytics.liveNow.unbound')}</Badge> : null}
                        </span>
                      ) : column.render ? (
                        column.render(row)
                      ) : (
                        row[column.key]
                      )}
                    </td>
                  ))}
                </tr>
              );
            })}
          </tbody>
        </table>
        {others.length ? (
          <div className="sb-an-live__others">
            <h4 className="sb-an-live__subtitle">{t('analytics.liveNow.othersTitle')}</h4>
            <ul className="sb-an-live__other-list">
              {others.map((entry) => (
                <li key={entry.instanceId} className="sb-an-live__other">
                  <span className="sb-an-live__mono">{entry.instanceId}</span>
                  <Badge tone={entry.isAlive ? stateTone(entry.state) : 'danger'}>
                    {entry.isAlive
                      ? t(`analytics.instance.states.${entry.state ?? 'Unknown'}`)
                      : t('analytics.instance.states.NotReporting')}
                  </Badge>
                  <span>
                    {t('analytics.liveNow.otherValues', {
                      rps: f.rate(entry.requestsPerSecond),
                      open: f.exact(entry.openConnections),
                      time: entry.lastSampleUtc ? fmt.relative(entry.lastSampleUtc) : '-',
                    })}
                  </span>
                </li>
              ))}
            </ul>
            <p className="sb-an-note">{t('analytics.liveNow.othersNote')}</p>
          </div>
        ) : null}
      </div>
    </ChartFrame>
  );
}

/** Seconds from now until a time (negative once passed), or null. */
export function secondsUntil(value, nowMs) {
  if (!value) return null;
  const time = new Date(value).getTime();
  return Number.isNaN(time) ? null : Math.round((time - nowMs) / 1000);
}

/**
 * The text of a countdown: "in 25 s", "in 3 min 5 s", or "released" once passed; null without a time.
 */
export function countdownText(t, seconds) {
  if (seconds === null || seconds === undefined) return null;
  if (seconds <= 0) return t('analytics.drain.released');
  if (seconds < 60) return t('analytics.drain.inSeconds', { seconds });
  return t('analytics.drain.inMinutes', { minutes: Math.floor(seconds / 60), seconds: seconds % 60 });
}

/** Elapsed text since a time: "2 min 10 s", or null. */
export function elapsedText(t, value, nowMs) {
  if (!value) return null;
  const seconds = Math.max(0, Math.round((nowMs - new Date(value).getTime()) / 1000));
  if (seconds < 60) return t('analytics.drain.elapsedSeconds', { seconds });
  if (seconds < 3600) return t('analytics.drain.elapsedMinutes', { minutes: Math.floor(seconds / 60), seconds: seconds % 60 });
  return t('analytics.drain.elapsedHours', { hours: Math.floor(seconds / 3600), minutes: Math.floor((seconds % 3600) / 60) });
}

/** AN-25: the instance's drain and every draining origin, with what each still has in flight. */
export function DrainMonitorPanel({ result, history }) {
  const { t } = useTranslation();
  const f = useAnalyticsFormat();
  const fmt = useFormatters();
  const { catalog, historyLinkFor } = useAnalytics();
  const live = result.data;
  const drain = live?.instanceDrain ?? null;
  const origins = live?.drainingOrigins ?? [];
  const others = (live?.otherInstances ?? []).filter((entry) => entry.state && entry.state !== 'Ready');
  const instanceDraining = Boolean(drain && drain.state !== 'Ready' && drain.state !== 'Starting');
  const counting = instanceDraining || origins.length > 0;
  const now = useNow(counting);
  const title = t('analytics.drain.title');

  // Left to finish over the readings collected: the instance (when draining) and each draining origin.
  const times = history.map((reading) => reading.time);
  const ids = [...new Set(history.flatMap((reading) => Object.keys(reading.draining)))];
  const series = [
    ...(history.some((reading) => reading.live?.instanceDrain && reading.live.instanceDrain.state !== 'Ready')
      ? [
          {
            key: '__instance',
            label: t('analytics.drain.instanceSeries'),
            color: 'var(--color-text)',
            dash: '',
            values: history.map((reading) =>
              reading.live?.instanceDrain && reading.live.instanceDrain.state !== 'Ready'
                ? (reading.live.instanceDrain.inFlightRequests ?? 0) + (reading.live.instanceDrain.tcpConnections ?? 0)
                : null
            ),
          },
        ]
      : []),
    ...ids.slice(0, 7).map((id, index) => ({
      key: id,
      label: id,
      ...styleForSeries(id, index),
      values: history.map((reading) =>
        reading.draining[id] ? (reading.draining[id].inFlightRequests ?? 0) + (reading.draining[id].tcpConnections ?? 0) : null
      ),
    })),
  ];

  const table = {
    columns: [
      { key: 'identifier', label: t('analytics.drain.colOrigin') },
      { key: 'started', label: t('analytics.drain.colStarted'), render: (row) => (row.drainStartedUtc ? fmt.dateTime(row.drainStartedUtc) : '-'), csv: (row) => row.drainStartedUtc ?? '' },
      { key: 'inFlight', label: t('analytics.drain.colInFlight'), align: 'right', render: (row) => f.exact(row.inFlightRequests), csv: (row) => row.inFlightRequests },
      { key: 'tcp', label: t('analytics.drain.colTcp'), align: 'right', render: (row) => f.exact(row.tcpConnections), csv: (row) => row.tcpConnections },
      { key: 'webSockets', label: t('analytics.drain.colWebSockets'), align: 'right', render: (row) => f.exact(row.webSocketConnections ?? 0), csv: (row) => row.webSocketConnections ?? 0 },
      {
        key: 'deadline',
        label: t('analytics.drain.colDeadline'),
        render: (row) => (row.deadlineUtc ? fmt.dateTime(row.deadlineUtc) : t('analytics.drain.noDeadline')),
        csv: (row) => row.deadlineUtc ?? '',
      },
      {
        key: 'pins',
        label: t('analytics.drain.colPins'),
        render: (row) => (row.affinityPinsUntilUtc ? fmt.dateTime(row.affinityPinsUntilUtc) : t('analytics.drain.noPins')),
        csv: (row) => row.affinityPinsUntilUtc ?? '',
      },
      { key: 'idle', label: t('analytics.drain.colIdle'), render: (row) => t(row.idle ? 'analytics.drain.idle' : 'analytics.drain.busy'), csv: (row) => row.idle },
    ],
    rows: origins,
    rowKey: (row) => row.identifier,
  };
  const summary = live
    ? t('analytics.drain.summary', {
        state: t(`analytics.instance.states.${drain?.state ?? 'Unknown'}`),
        origins: f.exact(live.drainingOriginCount ?? origins.length),
        inFlight: f.exact(origins.reduce((sum, row) => sum + (row.inFlightRequests ?? 0), 0)),
        tcp: f.exact(origins.reduce((sum, row) => sum + (row.tcpConnections ?? 0), 0)),
      })
    : '';

  return (
    <ChartFrame
      title={title}
      help={t('analytics.drain.help')}
      legend={series.length && times.length > 1 ? series.map((item) => ({ key: item.key, label: item.label, color: item.color, dash: item.dash })) : []}
      summary={summary}
      state={frameState(result, catalog, () => false)}
      table={table}
      exportName="drain-monitor"
    >
      <div className="sb-an-drain">
        <section className="sb-an-drain__instance" aria-label={t('analytics.drain.instanceLabel')}>
          <div className="sb-an-drain__head">
            <span className="sb-an-live__mono">{live?.instanceId}</span>
            <Badge tone={stateTone(drain?.state)}>{t(`analytics.instance.states.${drain?.state ?? 'Unknown'}`)}</Badge>
            {drain?.changedUtc ? (
              <span className="sb-an-drain__since" title={fmt.dateTime(drain.changedUtc)}>
                {t('analytics.drain.since', { elapsed: elapsedText(t, drain.changedUtc, now) })}
              </span>
            ) : null}
          </div>
          <p className="sb-an-drain__values">
            {instanceDraining
              ? t('analytics.drain.instanceLeft', { inFlight: f.exact(drain.inFlightRequests), tcp: f.exact(drain.tcpConnections) })
              : t('analytics.drain.instanceReady', { inFlight: f.exact(drain?.inFlightRequests), tcp: f.exact(drain?.tcpConnections) })}
          </p>
          {others.length ? (
            <p className="sb-an-drain__values">
              {t('analytics.drain.otherInstances', {
                list: others.map((entry) => `${entry.instanceId} (${t(`analytics.instance.states.${entry.state}`)})`).join(', '),
              })}
            </p>
          ) : null}
        </section>

        {origins.length ? (
          <ul className="sb-an-drain__origins" aria-label={t('analytics.drain.originsLabel')}>
            {origins.map((row) => {
              const pinSeconds = secondsUntil(row.affinityPinsUntilUtc, now);
              const href = historyLinkFor({ origin: row.identifier, fromMs: row.drainStartedUtc ? new Date(row.drainStartedUtc).getTime() : undefined, toMs: row.drainStartedUtc ? now : undefined });
              return (
                <li key={row.identifier} className="sb-an-drain__origin">
                  <div className="sb-an-drain__head">
                    {href ? (
                      <Link className="sb-an-link sb-an-live__mono" to={href} title={t('analytics.drain.openTip', { id: row.identifier })}>
                        {row.identifier}
                      </Link>
                    ) : (
                      <span className="sb-an-live__mono">{row.identifier}</span>
                    )}
                    <Badge tone={row.idle ? 'success' : 'warning'}>{t(row.idle ? 'analytics.drain.idle' : 'analytics.drain.busy')}</Badge>
                    {row.drainStartedUtc ? (
                      <span className="sb-an-drain__since" title={fmt.dateTime(row.drainStartedUtc)}>
                        {t('analytics.drain.draining', { elapsed: elapsedText(t, row.drainStartedUtc, now) })}
                      </span>
                    ) : null}
                  </div>
                  <p className="sb-an-drain__values">
                    {t('analytics.drain.originLeft', { inFlight: f.exact(row.inFlightRequests), tcp: f.exact(row.tcpConnections) })}{' '}
                    {row.webSocketConnections ? (
                      <>
                        <span>{t('analytics.drain.webSocketsLeft', { webSockets: f.exact(row.webSocketConnections) })}</span>{' '}
                      </>
                    ) : null}
                    {row.deadlineUtc ? (
                      <>
                        <span title={fmt.dateTime(row.deadlineUtc)}>
                          {t('analytics.drain.deadlineAt', { countdown: countdownText(t, secondsUntil(row.deadlineUtc, now)) })}
                        </span>{' '}
                      </>
                    ) : null}
                    {row.affinityPinsUntilUtc ? (
                      <span title={fmt.dateTime(row.affinityPinsUntilUtc)}>
                        {t('analytics.drain.pinsHeld', { countdown: countdownText(t, pinSeconds) })}
                      </span>
                    ) : (
                      t('analytics.drain.noPinsSentence')
                    )}
                  </p>
                </li>
              );
            })}
          </ul>
        ) : (
          <p className="sb-an-drain__none" role="status">
            {t('analytics.drain.noOrigins')}
          </p>
        )}

        {series.length && times.length > 1 ? (
          <MultiLineChart times={times} series={series} formatValue={f.exact} ariaLabel={t('analytics.drain.chartLabel')} height={200} />
        ) : null}
        <p className="sb-an-note">
          {t('analytics.drain.howTo')}{' '}
          <Link className="sb-an-link" to="/dashboard/origins" title={t('analytics.drain.originsPageTip')}>
            {t('analytics.drain.originsPage')}
          </Link>
        </p>
      </div>
    </ChartFrame>
  );
}

/** The Live view below its KPI row. */
export default function LivePanels() {
  const result = useLive();
  const [paused, setPaused] = useLivePolling();
  const history = useLiveHistory(result.data);
  return (
    <div className="sb-an-grid" data-testid="analytics-live-panels">
      <LiveNowPanel result={result} history={history} paused={paused} onPause={setPaused} />
      <DrainMonitorPanel result={result} history={history} />
    </div>
  );
}
