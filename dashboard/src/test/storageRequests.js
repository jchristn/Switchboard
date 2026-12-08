// Requests of the storage panel (AN-70) on the Instances view, which recordings made before it predate: the
// storage answer and the DatabaseBytes gauge. Those recorded-answer tests answer them 404 instead of listing them
// as unanswered; StoragePanel.test.jsx covers the panel from its own recorded answers.

/** Whether a request (path without the base, and its query) is one the storage panel makes. */
export function isStorageRequest(path, params) {
  if (path === '/analytics/storage') return true;
  return path === '/analytics/gauges' && params.get('metric') === 'DatabaseBytes';
}
