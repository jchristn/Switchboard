// The Analytics toolbar (F6.1), one wrapping row above every chart: the view selector, the shared range control
// (hour, day, week, month, or the custom window chip a drag on a chart sets), the percentile selector where the
// view shows percentiles, the filters filled from /analytics/catalog (instance, listener, protocol, endpoint, TCP
// endpoint, origin, status class), auto refresh, and a refresh button. Below it, every filter that is set shows
// as a removable chip, with "Clear filters". All of it lives in the URL (AN-38). On a history tab only the view
// selector shows: the history has its own range and filters. `hidden` leaves out the controls the view's charts
// do not read (VIEW_HIDDEN_CONTROLS); on Live a note says why the range is gone. Modeled on PepperX
// `AnalyticsToolbar.jsx`.

import { useTranslation } from 'react-i18next';
import { Segmented, Tooltip } from '../ui';
import { Refresh, Close } from '../ui/Icons';
import { useFormatters } from '../../hooks/useFormatters';
import { FILTER_KEYS, PERCENTILES, PROTOCOLS, RANGE_KEYS, RANGES, REFRESH_INTERVALS, STATUS_CLASSES } from '../../utils/analytics';

function FilterSelect({ id, label, tip, value, options, onChange, anyLabel }) {
  const known = options.some((option) => option.value === value);
  return (
    <label className={`sb-an-field${value ? ' is-set' : ''}`} htmlFor={id} title={tip}>
      <span className="sb-an-field__label" id={`${id}-label`}>
        {label}
      </span>
      <select id={id} className="sb-input" aria-labelledby={`${id}-label`} value={value} onChange={(event) => onChange(event.target.value)}>
        <option value="">{anyLabel}</option>
        {value && !known ? <option value={value}>{value}</option> : null}
        {options.map((option) => (
          <option key={option.value} value={option.value}>
            {option.label}
          </option>
        ))}
      </select>
    </label>
  );
}

/** Select options for each toolbar filter, from the catalog (camelCased) and the fixed enums. */
export function filterOptions(catalog, t) {
  const values = (entries) => (entries ?? []).filter((entry) => entry && entry.value).map((entry) => ({ value: entry.value, label: entry.value }));
  return {
    instance: (catalog?.instances ?? []).map((entry) => ({
      value: entry.instanceId,
      label: entry.isAlive === false ? t('analytics.filters.instanceNotAlive', { id: entry.instanceId }) : entry.instanceId,
    })),
    listener: (catalog?.listeners ?? []).map((entry) => ({
      value: entry.value,
      label: t('analytics.filters.listenerOption', { id: entry.value, type: t(`analytics.listenerTypes.${entry.type === 'Tcp' ? 'Tcp' : 'Http'}`) }),
    })),
    protocol: (catalog?.protocols?.length ? catalog.protocols : PROTOCOLS)
      .filter((value) => PROTOCOLS.includes(value))
      .map((value) => ({ value, label: t(`analytics.protocols.${value}`) })),
    endpoint: values(catalog?.endpoints),
    tcpEndpoint: values(catalog?.tcpEndpoints),
    origin: values(catalog?.origins),
    statusClass: STATUS_CLASSES.map((value) => ({ value, label: t(`analytics.statusClasses.${value}`) })),
  };
}

/** A set filter's display value: comma lists joined, enum values translated. */
export function filterLabel(name, value, t) {
  return value
    .split(',')
    .map((entry) => {
      if (name === 'protocol') return t(`analytics.protocols.${entry}`, { defaultValue: entry });
      if (name === 'statusClass') return t(`analytics.statusClasses.${entry}`, { defaultValue: entry });
      return entry;
    })
    .join(', ');
}

export default function AnalyticsToolbar({
  view = null,
  history = false,
  hidden = [],
  showPercentile = false,
  params,
  catalog,
  busy = false,
  onRange,
  onClearWindow,
  onFilter,
  onClearFilters,
  onRefresh,
  onAutoRefresh,
  onPercentile,
}) {
  const { t } = useTranslation();
  const fmt = useFormatters();
  const options = filterOptions(catalog, t);
  const chips = history ? [] : FILTER_KEYS.filter((key) => params[key]).map((key) => [key, filterLabel(key, params[key], t)]);
  const custom = Boolean(params.from && params.to);
  const windowText = custom
    ? t('analytics.toolbar.window', { from: fmt.dateTime(params.from, { dateStyle: 'short', timeStyle: 'short' }), to: fmt.dateTime(params.to, { dateStyle: 'short', timeStyle: 'short' }) })
    : '';

  return (
    <div className="sb-an-toolbar" role="toolbar" aria-label={t('analytics.toolbar.label')}>
      <div className="sb-an-toolbar__row">
        {view}
        {history ? null : (
          <>
            {hidden.includes('range') ? (
              <p className="sb-an-toolbar__note" role="note">
                {t('analytics.toolbar.liveNote')}
              </p>
            ) : (
              <div className="sb-an-field sb-an-field--range" title={t('analytics.toolbar.rangeTip')}>
                <span className="sb-an-field__label">{t('analytics.toolbar.range')}</span>
                <Segmented
                  size="sm"
                  options={RANGE_KEYS.map((key) => ({
                    value: key,
                    label: t(`chart.range${key.charAt(0).toUpperCase()}${key.slice(1)}`),
                    title: t(`analytics.toolbar.range${key.charAt(0).toUpperCase()}${key.slice(1)}Tip`, { minutes: RANGES[key].bucketMinutes }),
                  }))}
                  value={custom ? null : params.range}
                  onChange={onRange}
                  ariaLabel={t('analytics.toolbar.range')}
                />
              </div>
            )}
            {custom ? (
              <span className="sb-an-chip sb-an-chip--window" title={t('analytics.toolbar.windowTip')}>
                <span>{windowText}</span>
                <Tooltip tip={t('analytics.toolbar.clearWindow')}>
                  <button type="button" onClick={onClearWindow} aria-label={t('analytics.toolbar.clearWindow')}>
                    <Close size={12} />
                  </button>
                </Tooltip>
              </span>
            ) : null}
            {showPercentile ? (
              <label className="sb-an-field" htmlFor="analytics-pct" title={t('analytics.toolbar.percentileTip')}>
                <span className="sb-an-field__label" id="analytics-pct-label">
                  {t('analytics.toolbar.percentile')}
                </span>
                <select id="analytics-pct" className="sb-input" aria-labelledby="analytics-pct-label" value={params.pct} onChange={(event) => onPercentile(event.target.value)}>
                  {PERCENTILES.map((pct) => (
                    <option key={pct} value={pct}>
                      {t(`analytics.percentiles.${pct}`)}
                    </option>
                  ))}
                </select>
              </label>
            ) : null}
            {FILTER_KEYS.filter((key) => !hidden.includes(key)).map((key) => (
              <FilterSelect
                key={key}
                id={`analytics-filter-${key}`}
                label={t(`analytics.filters.${key}`)}
                tip={t(`analytics.filters.${key}Tip`)}
                value={params[key]}
                options={options[key]}
                onChange={(value) => onFilter(key, value)}
                anyLabel={t('analytics.filters.any')}
              />
            ))}
            <span className="sb-an-toolbar__spacer" />
            <label className="sb-an-field" htmlFor="analytics-refresh" title={t('analytics.toolbar.autoRefreshTip')}>
              <span className="sb-an-field__label" id="analytics-refresh-label">
                {t('analytics.toolbar.autoRefresh')}
              </span>
              <select id="analytics-refresh" className="sb-input" aria-labelledby="analytics-refresh-label" value={params.refresh} onChange={(event) => onAutoRefresh(Number(event.target.value))}>
                {REFRESH_INTERVALS.map((seconds) => (
                  <option key={seconds} value={seconds}>
                    {seconds === 0
                      ? t('analytics.toolbar.refreshOff')
                      : seconds < 60
                        ? t('analytics.toolbar.refreshSeconds', { value: seconds })
                        : t('analytics.toolbar.refreshMinutes', { value: seconds / 60 })}
                  </option>
                ))}
              </select>
            </label>
            <Tooltip tip={busy ? t('chart.refreshingTip') : t('analytics.toolbar.refreshTip')}>
              <button
                type="button"
                className={`sb-chart__refresh sb-an-refresh${busy ? ' sb-chart__refresh--spin' : ''}`}
                onClick={onRefresh}
                disabled={busy}
                aria-label={t('common.refresh')}
              >
                <Refresh size={16} />
              </button>
            </Tooltip>
          </>
        )}
      </div>
      {chips.length ? (
        <div className="sb-an-toolbar__row sb-an-chips" role="group" aria-label={t('analytics.toolbar.activeFilters')}>
          {chips.map(([name, value]) => {
            const remove = t('analytics.toolbar.removeFilter', { name: t(`analytics.filters.${name}`), value });
            return (
              <span key={name} className="sb-an-chip">
                <span>
                  {t('analytics.toolbar.filterChip', { name: t(`analytics.filters.${name}`), value })}
                </span>
                <Tooltip tip={remove}>
                  <button type="button" onClick={() => onFilter(name, '')} aria-label={remove}>
                    <Close size={12} />
                  </button>
                </Tooltip>
              </span>
            );
          })}
          {chips.length > 1 ? (
            <button type="button" className="sb-btn sb-btn--ghost sb-an-small-btn" onClick={onClearFilters} title={t('analytics.toolbar.clearFiltersTip')}>
              {t('analytics.toolbar.clearFilters')}
            </button>
          ) : null}
        </div>
      ) : null}
    </div>
  );
}
