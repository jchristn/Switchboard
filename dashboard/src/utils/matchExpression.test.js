import { describe, it, expect } from 'vitest';
import i18n from '../i18n';
import {
  MATCH_SOURCES,
  MATCH_SOURCES_NEEDING_NAME,
  MATCH_OPERATORS,
  MAX_MATCH_EXPRESSION_DEPTH,
  MAX_MATCH_EXPRESSION_NODES,
  normalizeEndpointPolicies,
  buildEndpointPayload,
  validateEndpointPolicies,
  validateMatchExpression,
  activePolicyBadges,
  sectionSummary,
  defaultMatchGroup,
  defaultMatchLeaf,
  matchNodeKind,
  matchExpressionStats,
  matchExpressionSummary,
  matchConditionSummary,
  endpointMatchSummary,
  matchNodeLocation,
  setMatchGroupKind,
  addMatchChild,
  removeMatchNode,
  updateMatchNode,
  getMatchNode,
  regexNeedsBacktracking,
  buildMatchExpressionPayload,
} from './policies';

// Key stub for validation (key|params) and the real English catalog for readable text.
const t = (key, params) => (params ? `${key}|${JSON.stringify(params)}` : key);
const keysOf = (errors) => errors.map((e) => e.split('|')[0]);
const en = i18n.getFixedT('en');

const leaf = (condition) => ({ condition: { operator: 'Equals', ignoreCase: false, ...condition } });

// The example from the feature description.
const EXAMPLE = {
  any: [
    { condition: { source: 'Header', name: 'x-beta', operator: 'Equals', value: '1', ignoreCase: false } },
    {
      all: [
        { condition: { source: 'ClientIp', operator: 'Cidr', value: '10.0.0.0/8' } },
        { not: { condition: { source: 'Cookie', name: 'legacy', operator: 'Present' } } },
      ],
    },
  ],
};

// A chain of Not groups `levels` deep in total (the leaf is the last level).
function chain(levels) {
  let node = leaf({ source: 'Method', value: 'GET' });
  for (let i = 1; i < levels; i++) node = { not: node };
  return node;
}

describe('match enums', () => {
  it('lists the new sources and the Cidr operator', () => {
    expect(MATCH_SOURCES).toEqual(['Header', 'Query', 'Cookie', 'Method', 'Path', 'Host', 'ClientIp']);
    expect(MATCH_SOURCES_NEEDING_NAME).toEqual(['Header', 'Query', 'Cookie']);
    expect(MATCH_OPERATORS).toContain('Cidr');
    expect(MAX_MATCH_EXPRESSION_DEPTH).toBe(8);
    expect(MAX_MATCH_EXPRESSION_NODES).toBe(128);
  });
});

describe('match expression normalization', () => {
  it('keeps null (or a missing member) as null', () => {
    expect(normalizeEndpointPolicies({}).match).toBeNull();
    expect(normalizeEndpointPolicies({ match: null }).match).toBeNull();
    expect(normalizeEndpointPolicies({ match: 'junk' }).match).toBeNull();
  });

  it('fills condition defaults, preserves unknown fields, and survives a round trip', () => {
    const input = {
      identifier: 'ep',
      match: {
        futureNodeField: 1,
        all: [{ condition: { source: 'Path', operator: 'Prefix', value: '/api', futureCondField: 'x' } }, { not: { any: [leaf({ source: 'Host', value: 'a' })] } }],
      },
    };
    const p = normalizeEndpointPolicies(input);
    expect(p.match.futureNodeField).toBe(1);
    expect(p.match.all[0].condition).toEqual({ source: 'Path', name: '', operator: 'Prefix', value: '/api', ignoreCase: false, futureCondField: 'x' });
    expect(matchNodeKind(p.match.all[1])).toBe('not');
    expect(normalizeEndpointPolicies(p)).toEqual(p);
    // The input is not mutated.
    expect(input.match.all[0].condition.name).toBeUndefined();
  });

  it('drops null members the server serialized next to the set one', () => {
    const p = normalizeEndpointPolicies({ match: { all: null, any: [leaf({ source: 'Method', value: 'GET' })], not: null, condition: null } });
    expect(Object.keys(p.match)).toEqual(['any']);
  });
});

describe('match expression payload', () => {
  it('sends exactly one member per node and drops the name of nameless sources', () => {
    const payload = buildEndpointPayload({
      match: {
        all: [
          { condition: { source: 'ClientIp', name: '', operator: 'Cidr', value: '10.0.0.0/8', ignoreCase: false } },
          { condition: { source: 'Header', name: ' x-a ', operator: 'Present', value: '' } },
          { any: [leaf({ source: 'Method', name: 'ignored', value: 'GET' })], all: null, not: null },
        ],
        any: null,
        condition: null,
      },
    });
    expect(payload.match).toEqual({
      all: [
        { condition: { source: 'ClientIp', operator: 'Cidr', value: '10.0.0.0/8', ignoreCase: false } },
        { condition: { source: 'Header', name: 'x-a', operator: 'Present', value: null, ignoreCase: false } },
        { any: [{ condition: { source: 'Method', name: 'ignored', operator: 'Equals', value: 'GET', ignoreCase: false } }] },
      ],
    });
  });

  it('sends null when there is no expression and drops blank names in the flat list', () => {
    const payload = buildEndpointPayload({
      matchConditions: [
        { source: 'Path', name: '', operator: 'Prefix', value: '/v2' },
        { source: 'Query', name: ' q ', operator: 'Equals', value: '1' },
      ],
    });
    expect(payload.match).toBeNull();
    expect(payload.matchConditions[0]).not.toHaveProperty('name');
    expect(payload.matchConditions[1].name).toBe('q');
  });

  it('keeps an emptied Not as { not: null } so the server reports it', () => {
    expect(buildMatchExpressionPayload({ not: null })).toEqual({ not: null });
  });
});

describe('match expression validation', () => {
  it('accepts the example and null', () => {
    expect(validateMatchExpression(EXAMPLE, t)).toEqual([]);
    expect(validateMatchExpression(null, t)).toEqual([]);
    expect(validateEndpointPolicies({ match: EXAMPLE }, t)).toEqual([]);
  });

  it('reports empty groups, an empty Not, and a node without a member, with their location', () => {
    const errors = validateMatchExpression({ any: [{ all: [] }, { not: null }, { futureKind: [] }] }, en);
    expect(errors).toEqual([
      'Match expression at Any › 1 › All: the group has no entries.',
      'Match expression at Any › 2 › Not: the group has no entries.',
      'Match expression at Any › 3 › ?: each entry must be exactly one of All, Any, Not, or a condition.',
    ]);
  });

  it('enforces the depth limit (the root is level 1, conditions count)', () => {
    expect(matchExpressionStats(chain(8)).depth).toBe(8);
    expect(validateMatchExpression(chain(8), t)).toEqual([]);
    expect(keysOf(validateMatchExpression(chain(9), t))).toEqual(['policies.v.matchExprDepth']);
  });

  it('enforces the node limit', () => {
    const wide = (n) => ({ any: Array.from({ length: n }, () => leaf({ source: 'Method', value: 'GET' })) });
    expect(matchExpressionStats(wide(127)).nodes).toBe(128);
    expect(validateMatchExpression(wide(127), t)).toEqual([]);
    const errors = validateMatchExpression(wide(128), t);
    expect(keysOf(errors)).toEqual(['policies.v.matchExprNodes']);
    expect(errors[0]).toContain('"total":129');
  });

  it('checks names, values, header tokens, CIDR lists, and non-backtracking regex in leaves', () => {
    const errors = validateMatchExpression(
      {
        all: [
          leaf({ source: 'Header', name: '', value: 'x' }),
          leaf({ source: 'Header', name: 'bad name', value: 'x' }),
          leaf({ source: 'Query', name: 'q', value: '' }),
          leaf({ source: 'ClientIp', operator: 'Cidr', value: '10.0.0.0/8, nope' }),
          leaf({ source: 'ClientIp', operator: 'Cidr', value: ' , ' }),
          leaf({ source: 'Path', operator: 'Regex', value: '^/(?!admin)' }),
          leaf({ source: 'Path', operator: 'Regex', value: '^/api/[a-z]+$' }),
          leaf({ source: 'Method', operator: 'In', value: 'GET,HEAD' }),
          leaf({ source: 'Cookie', name: 'c', operator: 'Absent' }),
        ],
      },
      t
    );
    expect(keysOf(errors)).toEqual([
      'policies.v.matchExprName',
      'policies.v.matchExprHeaderName',
      'policies.v.matchExprValue',
      'policies.v.matchExprCidr',
      'policies.v.matchExprValue',
      'policies.v.matchExprRegex',
    ]);
    expect(errors[3]).toContain('"value":"nope"');
    expect(errors[0]).toContain('"where":"policies.match.expr.kinds.all › 1 › policies.match.expr.kinds.condition"');
  });

  it('flat conditions: nameless sources need no name, Cidr values are checked, expression errors are included', () => {
    const errors = validateEndpointPolicies(
      {
        matchConditions: [
          { source: 'Method', name: '', operator: 'Equals', value: 'GET' },
          { source: 'ClientIp', operator: 'Cidr', value: '10.0.0.0/33' },
          { source: 'ClientIp', operator: 'Cidr', value: '192.168.0.0/16, ::1' },
        ],
        match: { all: [] },
      },
      t
    );
    expect(keysOf(errors)).toEqual(['policies.v.matchCidr', 'policies.v.matchExprEmpty']);
    expect(errors[0]).toContain('"n":2');
  });

  it('regexNeedsBacktracking flags lookarounds, backreferences, atomic groups, and conditionals only', () => {
    for (const p of ['(?=a)', '(?!a)', '(?<=a)b', '(?<!a)b', '(a)\\1', '(?<x>a)\\k<x>', '(?>a+)', '(?(a)b|c)']) expect(regexNeedsBacktracking(p), p).toBe(true);
    for (const p of ['^a+$', '(?i)abc', '(?<name>a)', '(?:a|b)', '\\\\1', '[(?=]', '\\(?=', 'a{1,3}']) expect(regexNeedsBacktracking(p), p).toBe(false);
  });
});

describe('match expression summary', () => {
  it('reads as one line with localized words', () => {
    expect(matchExpressionSummary(EXAMPLE, en)).toBe('ANY(header x-beta = "1", ALL(client IP in 10.0.0.0/8, NOT(cookie legacy present)))');
  });

  it('formats lists, case-insensitivity, and nameless sources', () => {
    expect(matchConditionSummary({ source: 'Method', name: 'x', operator: 'In', value: 'GET,HEAD' }, en)).toBe('method in GET, HEAD');
    expect(matchConditionSummary({ source: 'Query', name: 'v', operator: 'Prefix', value: 'b', ignoreCase: true }, en)).toBe('query v starts with "b" (ignore case)');
  });

  it('endpointMatchSummary joins the flat list and the expression with AND', () => {
    const text = endpointMatchSummary({ matchConditions: [{ source: 'Path', operator: 'Prefix', value: '/api' }], match: { not: leaf({ source: 'Host', value: 'a.example.com' }) } }, en);
    expect(text).toBe('path starts with "/api" AND NOT(host = "a.example.com")');
    expect(endpointMatchSummary({}, en)).toBe('');
    expect(endpointMatchSummary({ matchConditions: Array.from({ length: 100 }, () => ({ source: 'Path', operator: 'Prefix', value: '/api' })) }, en, 50)).toHaveLength(50);
  });

  it('locates nodes by kind and position', () => {
    expect(matchNodeLocation(EXAMPLE, [1, 1], en)).toBe('Any › 2 › All › 2 › Not');
    expect(matchNodeLocation(EXAMPLE, [1, 1, 0], en)).toBe('Any › 2 › All › 2 › Not › Condition');
  });
});

describe('match expression tree editing', () => {
  it('creates groups with one empty condition', () => {
    expect(defaultMatchGroup()).toEqual({ all: [defaultMatchLeaf()] });
    expect(defaultMatchGroup('any')).toEqual({ any: [defaultMatchLeaf()] });
    expect(defaultMatchGroup('not')).toEqual({ not: defaultMatchLeaf() });
  });

  it('switches kinds without losing entries', () => {
    const a = leaf({ source: 'Method', value: 'GET' });
    const b = leaf({ source: 'Method', value: 'PUT' });
    expect(setMatchGroupKind({ all: [a, b] }, 'any')).toEqual({ any: [a, b] });
    expect(setMatchGroupKind({ all: [a, b] }, 'not')).toEqual({ not: { all: [a, b] } });
    expect(setMatchGroupKind({ any: [a, b] }, 'not')).toEqual({ not: { any: [a, b] } });
    expect(setMatchGroupKind({ all: [a] }, 'not')).toEqual({ not: a });
    expect(setMatchGroupKind({ all: [] }, 'not')).toEqual({ not: null });
    expect(setMatchGroupKind({ not: a }, 'any')).toEqual({ any: [a] });
    expect(setMatchGroupKind({ not: null }, 'all')).toEqual({ all: [] });
    expect(setMatchGroupKind(a, 'all')).toBe(a);
  });

  it('adds, updates, and removes nodes by path', () => {
    let root = defaultMatchGroup('all');
    root = addMatchChild(root, [], defaultMatchGroup('not'));
    expect(matchNodeKind(getMatchNode(root, [1]))).toBe('not');
    root = updateMatchNode(root, [1, 0], (n) => ({ ...n, condition: { ...n.condition, name: 'x-a' } }));
    expect(getMatchNode(root, [1, 0]).condition.name).toBe('x-a');
    // A Not takes a child only while it is empty.
    expect(addMatchChild(root, [1], defaultMatchLeaf())).toEqual(root);
    root = removeMatchNode(root, [1, 0]);
    expect(getMatchNode(root, [1])).toEqual({ not: null });
    root = addMatchChild(root, [1], defaultMatchGroup('any'));
    expect(matchNodeKind(getMatchNode(root, [1, 0]))).toBe('any');
    root = removeMatchNode(root, [0]);
    expect(root.all).toHaveLength(1);
  });
});

describe('match badge and section count', () => {
  it('shows a match badge for flat conditions or an expression', () => {
    expect(activePolicyBadges({ matchConditions: [{ name: 'x' }] }).map((b) => b.key)).toEqual(['match']);
    expect(activePolicyBadges({ match: EXAMPLE }).map((b) => b.key)).toEqual(['match']);
    expect(activePolicyBadges({ match: null, matchConditions: [] })).toEqual([]);
  });

  it('counts flat conditions plus expression leaves', () => {
    expect(sectionSummary({ matchConditions: [{}, {}], match: EXAMPLE }).match).toBe(5);
    expect(sectionSummary({ match: { not: null } }).match).toBe(0);
  });
});
