// Storage utilization (AN-70; ANALYTICS.md, `GET /analytics/storage`): the table groups in the contract's order,
// their category colors, where each tip's setting is edited, the warnings the dashboard raises, and the
// "Editing a setting" formulas the Settings page uses to show the effect of a value before it is saved.
// Responses arrive camelCased from the ApiClient.

/** Table groups in the contract's order. */
export const STORAGE_GROUPS = [
  'AnalyticsRollups',
  'SetupRollups',
  'Counters',
  'DimensionCounts',
  'Samples',
  'SlowRequests',
  'RequestHistory',
  'TcpSessionHistory',
  'ManagementHistory',
  'Other',
];

/** Group categories, with the color each draws in (theme tokens, so light and dark both work). */
export const STORAGE_CATEGORIES = ['Analytics', 'History', 'Other'];
export const STORAGE_CATEGORY_COLORS = {
  Analytics: 'var(--color-chart-2)',
  History: 'var(--color-chart-1)',
  Other: 'var(--color-text-subtle)',
};

/** Warnings the server sends that the Overview raises as attention items. */
export const STORAGE_WARNINGS = ['ProjectedExceedsFreeDisk', 'ProjectedNearFreeDisk', 'UnboundedGrowth'];

/** The Settings page path of each tip's setting (camelCase, as the settings draft holds it); null when per policy. */
export const TIP_SETTING_PATHS = {
  CaptureClients: 'analytics.captureClients',
  MinuteRetentionHours: 'analytics.minuteRetentionHours',
  QuarterHourRetentionDays: 'analytics.quarterHourRetentionDays',
  HourRetentionDays: 'analytics.hourRetentionDays',
  SixHourRetentionDays: 'analytics.sixHourRetentionDays',
  MaxSeries: 'analytics.maxSeries',
  RequestHistoryRetentionDays: 'requestHistory.retentionDays',
  TcpSessionHistoryRetentionDays: 'tcpSessionHistory.retentionDays',
  ManagementHistoryRetentionDays: 'managementHistory.retentionDays',
  RequestHistorySampleRate: null,
};

/** The element id of a setting's field on the Settings page, so a link can open the page at it. */
export function settingAnchor(path) {
  return `setting-${String(path).replace(/\./g, '-')}`;
}

/** Where a tip is acted on: the setting on the Settings page, or the endpoints, whose History policy samples. */
export function tipHref(tip) {
  const path = TIP_SETTING_PATHS[tip?.tip];
  if (path) return `/dashboard/settings#${settingAnchor(path)}`;
  return '/dashboard/endpoints';
}

/** The groups of a response in the contract's order (unknown groups last, as sent). */
export function orderedGroups(storage) {
  const groups = Array.isArray(storage?.groups) ? storage.groups : [];
  const rank = (group) => {
    const index = STORAGE_GROUPS.indexOf(group.group);
    return index < 0 ? STORAGE_GROUPS.length : index;
  };
  return [...groups].sort((a, b) => rank(a) - rank(b));
}

/** The warnings of a response the dashboard knows. */
export function storageWarnings(storage) {
  return (Array.isArray(storage?.warnings) ? storage.warnings : []).filter((warning) => STORAGE_WARNINGS.includes(warning));
}

/** Bytes per category (Analytics, History, Other). */
export function categoryTotals(storage) {
  const totals = { Analytics: 0, History: 0, Other: 0 };
  for (const group of orderedGroups(storage)) totals[group.category in totals ? group.category : 'Other'] += group.bytes ?? 0;
  return totals;
}

// Tier retention settings: the tier's bucket width, and hours per unit of the setting.
const TIER_SETTINGS = {
  'analytics.minuteRetentionHours': { minutes: 1, hoursPerUnit: 1 },
  'analytics.quarterHourRetentionDays': { minutes: 15, hoursPerUnit: 24 },
  'analytics.hourRetentionDays': { minutes: 60, hoursPerUnit: 24 },
  'analytics.sixHourRetentionDays': { minutes: 360, hoursPerUnit: 24 },
};

// Day-based retention settings and the group each one keeps.
const RETENTION_SETTINGS = {
  'requestHistory.retentionDays': 'RequestHistory',
  'tcpSessionHistory.retentionDays': 'TcpSessionHistory',
  'managementHistory.retentionDays': 'ManagementHistory',
  'analytics.slowRequestRetentionDays': 'SlowRequests',
};

// Groups that grow with the number of series (the MaxSeries tip's groups).
const SERIES_GROUPS = ['AnalyticsRollups', 'SetupRollups', 'Counters', 'DimensionCounts'];

/** The Settings page fields that show their storage effect. */
export const STORAGE_SETTING_PATHS = [...Object.keys(TIER_SETTINGS), ...Object.keys(RETENTION_SETTINGS), 'analytics.captureClients', 'analytics.maxSeries'];

const groupOf = (storage, name) => orderedGroups(storage).find((group) => group.group === name) ?? null;

/** A history group's projection at `days` of retention (0 keeps rows until deleted: unbounded unless capped). */
export function historyProjection(group, days) {
  const cap = group.maxRows ? group.maxRows * (group.bytesPerRow ?? 0) : null;
  if (!(days > 0)) return cap === null ? { bytes: null, unbounded: true } : { bytes: cap, unbounded: false };
  const bytes = (group.growthBytesPerDay ?? 0) * days;
  return { bytes: cap === null ? bytes : Math.min(bytes, cap), unbounded: false };
}

/**
 * The storage effect of a setting at a value (ANALYTICS.md, "Editing a setting"): `current` is what the setting's
 * data takes now, `projected` its steady state at the configured value, and `delta` the change in the steady state
 * at `value` (null when it cannot be estimated, `unbounded` when it grows without a limit). Null when the setting
 * has no storage figure or the response lacks it.
 */
export function storageEffect(storage, path, value) {
  if (!storage) return null;
  const tier = TIER_SETTINGS[path];
  if (tier) {
    const entry = (storage.tiers ?? []).find((item) => item.bucketMinutes === tier.minutes);
    if (!entry) return null;
    const hours = Number(value) * tier.hoursPerUnit;
    const delta = Number.isFinite(hours) ? ((entry.bytesPerBucket ?? 0) * (hours - entry.retentionHours) * 60) / tier.minutes : null;
    return { current: entry.bytes ?? 0, projected: entry.projectedBytes ?? 0, delta: delta === null ? null : Math.round(delta), unbounded: false };
  }
  const groupName = RETENTION_SETTINGS[path];
  if (groupName) {
    const group = groupOf(storage, groupName);
    if (!group) return null;
    const next = historyProjection(group, Number(value));
    return {
      current: group.bytes ?? 0,
      projected: group.projectedBytes ?? 0,
      delta: next.bytes === null ? null : Math.round(next.bytes - (group.projectedBytes ?? 0)),
      unbounded: next.unbounded,
    };
  }
  if (path === 'analytics.captureClients') {
    const group = groupOf(storage, 'DimensionCounts');
    if (!group) return null;
    const tip = (storage.tips ?? []).find((item) => item.tip === 'CaptureClients');
    let delta = 0;
    // Turning capture off saves the tip's estimate; turning it on cannot be estimated from stored rows.
    if (value === false && storage.captureClients) delta = tip ? -tip.savingsBytes : 0;
    else if (value === true && !storage.captureClients) delta = null;
    return { current: group.bytes ?? 0, projected: group.projectedBytes ?? 0, delta, unbounded: false };
  }
  if (path === 'analytics.maxSeries') {
    const groups = orderedGroups(storage).filter((group) => SERIES_GROUPS.includes(group.group));
    const current = groups.reduce((sum, group) => sum + (group.bytes ?? 0), 0);
    const projected = groups.reduce((sum, group) => sum + (group.projectedBytes ?? 0), 0);
    const active = storage.activeSeries ?? 0;
    const cap = Number(value);
    // A lower cap folds the series past it into (other); a higher one changes nothing until more series appear.
    const delta = active > 0 && Number.isFinite(cap) && cap < active ? -Math.round(projected * (1 - cap / active)) : 0;
    return { current, projected, delta, unbounded: false };
  }
  return null;
}
