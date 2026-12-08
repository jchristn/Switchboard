// The chart panels of each Analytics view, by view key (V7_ANALYTICS_PLAN.md "Analytics page contents by
// protocol"). AnalyticsView shows a view's panels under its KPI row, and the placeholder for a view with none
// yet. Each view's panels live in their own file, so the surface waves can fill views in parallel.

import TrafficPanels from './TrafficPanels';
import ProtocolsPanels from './ProtocolsPanels';
import LatencyPanels from './LatencyPanels';
import ErrorsPanels from './ErrorsPanels';
import ThroughputPanels from './ThroughputPanels';
import ConnectionsPanels from './ConnectionsPanels';
import TcpPanels from './TcpPanels';
import OriginsPanels from './OriginsPanels';
import HotspotsPanels from './HotspotsPanels';
import './panels.css';

export const VIEW_PANELS = {
  traffic: TrafficPanels,
  protocols: ProtocolsPanels,
  latency: LatencyPanels,
  errors: ErrorsPanels,
  throughput: ThroughputPanels,
  connections: ConnectionsPanels,
  tcp: TcpPanels,
  origins: OriginsPanels,
  hotspots: HotspotsPanels,
};
