// Requests of the wave C HTTP panels (AN-43, AN-46, AN-47, AN-49, AN-50, AN-51, AN-54, AN-59), which the earlier
// recordings predate. The earlier recorded-answer tests answer them 404 instead of listing them as unanswered;
// WaveCHttpPanels.real.test.jsx replays them from their own recording.

const SKETCHES = ['host', 'clientIp', 'userAgent', 'credential', 'grpcStatus', 'clientHttpVersion'];
const COUNTERS = ['LargeRequestBodies', 'LargeResponseBodies', 'SseEventsRelayed', 'ResponsesCompressed', 'RequestsDecompressed', 'CompressionBytesSaved'];
const HTTP = 'Http11,Http2,Http3,WebSocket,Sse,Grpc';
const BODIES = 'Http11,Http2,Http3,Sse,Grpc';

/** Whether a request (path without the base, and its query) is one a wave C HTTP panel makes. */
export function isWaveCHttpRequest(path, params) {
  const get = (name) => params.get(name) ?? '';
  if (path === '/listeners') return true;
  if (path === '/analytics/breakdown') {
    return SKETCHES.includes(get('groupBy')) || get('protocol') === BODIES || (get('groupBy') === 'listener' && get('orderBy') === 'count' && get('top') === '20');
  }
  if (path === '/analytics/histogram') return ['requestBytes', 'responseBytes'].includes(get('measure')) || get('protocol') === 'Sse';
  if (path === '/analytics/gauges') return get('metric') === 'SseStreamsOpen';
  if (path === '/analytics/series') {
    if (get('metric') === 'counter') return COUNTERS.includes(get('counter'));
    if (get('protocol') === 'Sse') return true;
    return ['requests', 'bytesOut'].includes(get('metric')) && get('protocol') === HTTP && !get('groupBy');
  }
  return false;
}
