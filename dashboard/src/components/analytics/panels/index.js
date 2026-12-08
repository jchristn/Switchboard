// The chart panels of each Analytics view, by view key (../../../../../archive/V7_ANALYTICS_PLAN.md "Analytics page contents by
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
import PoliciesPanels, { ManagementLoginsPanel } from './PoliciesPanels';
import RejectionPanels from './RejectionPanels';
import OverheadPanel from './OverheadPanel';
import SlowRequestsPanel from './SlowRequestsPanel';
import OriginsPanels from './OriginsPanels';
import OriginPressurePanel from './OriginPressurePanel';
import HotspotsPanels from './HotspotsPanels';
import TopValuesPanels from './TopValuesPanels';
import BodySizePanels from './BodySizePanels';
import StreamPanels, { GrpcStatusPanel } from './StreamPanels';
import CompressionPanels from './CompressionPanels';
import ClientTlsPanels from './ClientTlsPanels';
import HistoryCapturePanel from './HistoryCapturePanel';
import StoragePanel from './StoragePanel';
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
  protocols: combine(ProtocolsPanels, StreamPanels),
  latency: combine(LatencyPanels, OverheadPanel, SlowRequestsPanel),
  errors: combine(ErrorsPanels, RejectionPanels, GrpcStatusPanel),
  throughput: combine(ThroughputPanels, BodySizePanels),
  connections: ConnectionsPanels,
  tcp: combine(TcpPanels, ProxyV2Panel),
  live: LivePanels,
  instances: combine(InstancesPanels, HistoryCapturePanel, StoragePanel),
  security: combine(SecurityPanels, ManagementLoginsPanel, ClientTlsPanels),
  resilience: ResiliencePanels,
  policies: combine(PoliciesPanels, CompressionPanels),
  origins: combine(OriginsPanels, OriginPressurePanel, DnsChangesPanel),
  hotspots: combine(HotspotsPanels, TopValuesPanels),
};
