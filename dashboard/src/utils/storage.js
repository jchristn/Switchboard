// Storage utilization (AN-70; ANALYTICS.md, `GET /analytics/storage`): the table groups in the contract's order,
// their category colors, where each tip's setting is edited, the warnings the dashboard raises, and the current
// size the Settings page shows under each storage setting.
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

/**
 * Warnings the server sends that the dashboard shows (Overview attention items, the Storage panel). The growth
 * forecast warnings (ProjectedExceedsFreeDisk, ProjectedNearFreeDisk) are left out with the forecast (UT-15):
 * LowFreeDisk is measured and UnboundedGrowth follows from the retention settings.
 */
export const STORAGE_WARNINGS = ['LowFreeDisk', 'UnboundedGrowth'];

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

// Tier retention settings and the bucket width of the tier each one keeps.
const TIER_SETTINGS = {
  'analytics.minuteRetentionHours': 1,
  'analytics.quarterHourRetentionDays': 15,
  'analytics.hourRetentionDays': 60,
  'analytics.sixHourRetentionDays': 360,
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

/** The Settings page fields that show their storage figure. */
export const STORAGE_SETTING_PATHS = [...Object.keys(TIER_SETTINGS), ...Object.keys(RETENTION_SETTINGS), 'analytics.captureClients', 'analytics.maxSeries'];

const groupOf = (storage, name) => orderedGroups(storage).find((group) => group.group === name) ?? null;

/**
 * What a setting's data takes now (ANALYTICS.md, "Editing a setting"): `current` is the bytes of the tier or groups
 * the setting governs, and `unbounded` is true when a history retention of 0 at `value` keeps rows until deleted
 * with no row cap. No growth forecast is shown (UT-15), so the response's projection fields are not read. Null when
 * the setting has no storage figure or the response lacks it.
 */
export function storageEffect(storage, path, value) {
  if (!storage) return null;
  const minutes = TIER_SETTINGS[path];
  if (minutes) {
    const entry = (storage.tiers ?? []).find((item) => item.bucketMinutes === minutes);
    return entry ? { current: entry.bytes ?? 0, unbounded: false } : null;
  }
  const groupName = RETENTION_SETTINGS[path];
  if (groupName) {
    const group = groupOf(storage, groupName);
    if (!group) return null;
    const days = Number(value);
    const keptUntilDeleted = groupName !== 'SlowRequests' && Number.isFinite(days) && days <= 0;
    return { current: group.bytes ?? 0, unbounded: keptUntilDeleted && !group.maxRows };
  }
  if (path === 'analytics.captureClients') {
    const group = groupOf(storage, 'DimensionCounts');
    return group ? { current: group.bytes ?? 0, unbounded: false } : null;
  }
  if (path === 'analytics.maxSeries') {
    const groups = orderedGroups(storage).filter((group) => SERIES_GROUPS.includes(group.group));
    return { current: groups.reduce((sum, group) => sum + (group.bytes ?? 0), 0), unbounded: false };
  }
  return null;
}
