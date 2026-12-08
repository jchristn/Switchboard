// The chart panels of each Analytics view, by view key (V7_ANALYTICS_PLAN.md "Analytics page contents by
// protocol"). AnalyticsView shows a view's panels under its KPI row, and the placeholder for a view with none
// yet. Each view's panels live in their own file, so the surface waves can fill views in parallel.

import { createElement } from 'react';
import TrafficPanels from './TrafficPanels';
import ProtocolsPanels from './ProtocolsPanels';
import LatencyPanels from './LatencyPanels';
import ErrorsPanels from './ErrorsPanels';
import ThroughputPanels from './ThroughputPanels';
import ConnectionsPanels from './ConnectionsPanels';
import TcpPanels from './TcpPanels';
import LivePanels from './LivePanels';
import InstancesPanels from './InstancesPanels';
import SecurityPanels from './SecurityPanels';
import ResiliencePanels from './ResiliencePanels';
import PoliciesPanels from './PoliciesPanels';
import RejectionPanels from './RejectionPanels';
import OverheadPanel from './OverheadPanel';
import SlowRequestsPanel from './SlowRequestsPanel';
import OriginsPanels from './OriginsPanels';
import HotspotsPanels from './HotspotsPanels';
import HistoryCapturePanel from './HistoryCapturePanel';
import ProxyV2Panel from './ProxyV2Panel';
import DnsChangesPanel from './DnsChangesPanel';
import './panels.css';

/** A view made of several panel files, shown in order in one grid (wave B adds to wave A's views this way). */
function combine(...parts) {
  function CombinedPanels() {
    return createElement('div', { className: 'sb-an-grid' }, ...parts.map((Part, index) => createElement(Part, { key: index })));
  }
  return CombinedPanels;
}

export const VIEW_PANELS = {
  traffic: TrafficPanels,
  protocols: ProtocolsPanels,
  latency: combine(LatencyPanels, OverheadPanel, SlowRequestsPanel),
  errors: combine(ErrorsPanels, RejectionPanels),
  throughput: ThroughputPanels,
  connections: ConnectionsPanels,
  tcp: combine(TcpPanels, ProxyV2Panel),
  live: LivePanels,
  instances: combine(InstancesPanels, HistoryCapturePanel),
  security: SecurityPanels,
  resilience: ResiliencePanels,
  policies: PoliciesPanels,
  origins: combine(OriginsPanels, DnsChangesPanel),
  hotspots: HotspotsPanels,
};
