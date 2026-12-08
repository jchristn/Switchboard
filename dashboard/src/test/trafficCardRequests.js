// Requests the Traffic view's overview cards add (latency percentiles, top endpoints, and traffic by origin: the
// Latency, Hotspots, and Origins views' requests, and live origin health), which the earlier Traffic recordings
// predate. Those recorded-answer
// tests answer them 404 instead of listing them as unanswered; TrafficCards.real.test.jsx replays them from the
// Origins and Hotspots recording.

const HTTP = 'Http11,Http2,Http3,WebSocket,Sse,Grpc';
const TCP = 'Tcp,TcpProxyV2';

/** Whether a request (path without the base, and its query) is one a Traffic overview card makes. */
export function isTrafficCardRequest(path, params) {
  const get = (name) => params.get(name) ?? '';
  if (path === '/origins/health') return true;
  if (path === '/analytics/series') return get('metric') === 'latency' && get('latency') === 'total' && get('protocol') === HTTP && !get('groupBy');
  if (path !== '/analytics/breakdown') return false;
  if (['endpoint', 'tcpEndpoint'].includes(get('groupBy'))) return get('orderBy') === 'count' && get('latency') === 'total' && get('top') === '20';
  return get('groupBy') === 'origin' && get('top') === '20' && [HTTP, TCP].includes(get('protocol'));
}
