// Requests of the instance comparison (AN-35) on the Instances view since it splits HTTP from TCP (UT-03): its
// series and breakdowns grouped by instance carry a protocol filter, which recordings made before it predate. Those
// recorded-answer tests answer them 404 instead of listing them as unanswered; InstanceComparison.real.test.jsx
// covers the comparison from its own recorded answers.

/** Whether a request (path without the base, and its query) is one the instance comparison makes with a protocol. */
export function isInstanceComparisonRequest(path, params) {
  if (path !== '/analytics/series' && path !== '/analytics/breakdown') return false;
  return params.get('groupBy') === 'instance' && params.has('protocol');
}
