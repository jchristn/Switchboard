// Grouped navigation model. Groups follow the DSU "blessed" workflow labels rather than DB-table
// order. `tipKey` is the hover tooltip explaining what the page is for. `icon` is a key resolved to an Icons.jsx component in the Sidebar; `adminOnly` hides the
// item for read-only principals. Route metadata (`titleKey`/`subtitleKey`) drives the topbar and
// document title per route.

export const NAV_GROUPS = [
  {
    sectionKey: 'nav.groupOperate',
    sectionTipKey: 'nav.groupOperateTip',
    items: [
      { to: '/dashboard', end: true, labelKey: 'nav.overview', tipKey: 'nav.overviewTip', icon: 'Gauge', titleKey: 'overview.title', subtitleKey: 'overview.subtitle' },
      { to: '/dashboard/analytics', labelKey: 'nav.analytics', tipKey: 'nav.analyticsTip', icon: 'Analytics', titleKey: 'analytics.title', subtitleKey: 'analytics.subtitle' },
      { to: '/dashboard/observability', labelKey: 'nav.observability', tipKey: 'nav.observabilityTip', icon: 'Eye', titleKey: 'observability.title', subtitleKey: 'observability.subtitle' },
    ],
  },
  {
    sectionKey: 'nav.groupProvision',
    sectionTipKey: 'nav.groupProvisionTip',
    items: [
      { to: '/dashboard/origins', labelKey: 'nav.origins', tipKey: 'nav.originsTip', icon: 'Server', titleKey: 'origins.title', subtitleKey: 'origins.subtitle' },
      { to: '/dashboard/endpoints', labelKey: 'nav.endpoints', tipKey: 'nav.endpointsTip', icon: 'Route', titleKey: 'endpoints.title', subtitleKey: 'endpoints.subtitle' },
      { to: '/dashboard/tcp-endpoints', labelKey: 'nav.tcpEndpoints', tipKey: 'nav.tcpEndpointsTip', icon: 'Power', adminOnly: true, titleKey: 'tcpEndpoints.title', subtitleKey: 'tcpEndpoints.subtitle' },
      { to: '/dashboard/listeners', labelKey: 'nav.listeners', tipKey: 'nav.listenersTip', icon: 'Globe', titleKey: 'listeners.title', subtitleKey: 'listeners.subtitle' },
      { to: '/dashboard/certificates', labelKey: 'nav.certificates', tipKey: 'nav.certificatesTip', icon: 'Lock', titleKey: 'certificates.title', subtitleKey: 'certificates.subtitle' },
      { to: '/dashboard/scripts', labelKey: 'nav.scripts', tipKey: 'nav.scriptsTip', icon: 'Code', titleKey: 'scripts.title', subtitleKey: 'scripts.subtitle' },
      { to: '/dashboard/rewrites', labelKey: 'nav.rewrites', tipKey: 'nav.rewritesTip', icon: 'Shuffle', titleKey: 'nav.rewrites' },
    ],
  },
  {
    sectionKey: 'nav.groupGovern',
    sectionTipKey: 'nav.groupGovernTip',
    items: [
      { to: '/dashboard/users', labelKey: 'nav.users', tipKey: 'nav.usersTip', icon: 'Users', adminOnly: true, titleKey: 'nav.users' },
      { to: '/dashboard/credentials', labelKey: 'nav.credentials', tipKey: 'nav.credentialsTip', icon: 'Key', adminOnly: true, titleKey: 'nav.credentials' },
      { to: '/dashboard/blocked-headers', labelKey: 'nav.blockedHeaders', tipKey: 'nav.blockedHeadersTip', icon: 'Shield', titleKey: 'nav.blockedHeaders' },
    ],
  },
  {
    sectionKey: 'nav.groupSystem',
    sectionTipKey: 'nav.groupSystemTip',
    items: [
      { to: '/dashboard/settings', labelKey: 'nav.settings', tipKey: 'nav.settingsTip', icon: 'Settings', titleKey: 'settings.title', subtitleKey: 'settings.subtitle' },
      { to: '/dashboard/api-explorer', labelKey: 'nav.apiExplorer', tipKey: 'nav.apiExplorerTip', icon: 'Terminal', titleKey: 'nav.apiExplorer' },
    ],
  },
];

// Flat lookup for route metadata (topbar title/subtitle + document.title).
export const ROUTE_META = NAV_GROUPS.flatMap((g) => g.items).reduce((acc, item) => {
  acc[item.to] = item;
  return acc;
}, {});

export function metaForPath(pathname) {
  if (ROUTE_META[pathname]) return ROUTE_META[pathname];
  // Longest-prefix match for nested/detail routes.
  const match = Object.keys(ROUTE_META)
    .filter((p) => p !== '/dashboard' && pathname.startsWith(p))
    .sort((a, b) => b.length - a.length)[0];
  return match ? ROUTE_META[match] : ROUTE_META['/dashboard'];
}
