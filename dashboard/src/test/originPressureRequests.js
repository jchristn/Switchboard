// Requests of the origin connection pressure panel (AN-29) on the Origins view, which recordings made before it
// predate: its gauges and the origins list (for the limits). Those recorded-answer tests answer them 404 instead of
// listing them as unanswered; OriginPressure.real.test.jsx replays them from their own recording.

/** Whether a request (path without the base, and its query) is one the origin pressure panel makes. */
export function isOriginPressureRequest(path, params) {
  if (path === '/origins') return params.get('maxResults') === '100';
  return path === '/analytics/gauges' && params.get('metric') === 'OriginActiveRequests,OriginPendingRequests';
}
