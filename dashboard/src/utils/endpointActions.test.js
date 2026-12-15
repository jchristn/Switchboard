import { describe, it, expect } from 'vitest';
import {
  ENDPOINT_ACTIONS,
  RESPONSE_RULE_ACTIONS,
  RESPONSE_RULE_OPERATORS,
  MAX_RESPONSE_RULES,
  normalizeEndpointPolicies,
  buildEndpointPayload,
  validateEndpointPolicies,
  validateResponseRules,
  activePolicyBadges,
  sectionSummary,
  endpointAction,
  isStaticEndpoint,
  withEndpointAction,
  withResponseRuleAction,
  defaultResponseRule,
  unknownActionTemplateVariable,
  redirectLocationProblem,
  forwardPathProblem,
  statusCodeSetWithin,
} from './policies';
import { keysToPascalCase, keysToCamelCase } from './api';
import { COUNTER_DIMENSIONS } from './analytics';

// Messages as key plus options, so assertions name the rule that fired.
const t = (key, opts) => `${key}${opts ? JSON.stringify(opts) : ''}`;
const has = (errors, key) => errors.some((e) => e.startsWith(key));

describe('endpoint actions (7.4.0): model', () => {
  it('mirrors the server enums', () => {
    expect(ENDPOINT_ACTIONS).toEqual(['Proxy', 'Respond', 'Redirect']);
    expect(RESPONSE_RULE_ACTIONS).toEqual(['Respond', 'Redirect', 'Template', 'Forward']);
    expect(RESPONSE_RULE_OPERATORS).not.toContain('In');
    expect(RESPONSE_RULE_OPERATORS).not.toContain('Cidr');
  });

  it('defaults a 7.3 record to Proxy with no actions and no rules', () => {
    const p = normalizeEndpointPolicies({ identifier: 'ep' });
    expect(p).toMatchObject({ action: 'Proxy', respond: null, redirect: null, responseRules: [] });
    expect(endpointAction({ action: 'Something' })).toBe('Proxy');
    expect(isStaticEndpoint({})).toBe(false);
    expect(isStaticEndpoint({ action: 'Respond' })).toBe(true);
    expect(isStaticEndpoint({ action: 'Redirect' })).toBe(true);
  });

  it('fills in the settings of the chosen action and keeps the other one', () => {
    const f = withEndpointAction({ identifier: 'ep', redirect: { statusCode: 308, location: '/x' } }, 'Respond');
    expect(f.action).toBe('Respond');
    expect(f.respond).toMatchObject({ statusCode: 200, contentType: 'text/plain; charset=utf-8', headers: {} });
    expect(f.redirect).toEqual({ statusCode: 308, location: '/x' });
    expect(withEndpointAction({}, 'Redirect').redirect).toEqual({ statusCode: 302, location: '/', preserveQuery: false });
    const r = withResponseRuleAction(defaultResponseRule(), 'Forward');
    expect(r.forward).toEqual({ origin: '', path: null });
    expect(withResponseRuleAction(r, 'Template').template).toEqual({ statusCode: 0 });
  });

  it('builds the payload: blank body null, default content type, rules carry only their own action', () => {
    const p = buildEndpointPayload({
      identifier: 'ep',
      action: 'Respond',
      respond: { statusCode: '410', contentType: ' ', body: '', headers: { ' Cache-Control ': 'no-store', '': 'x' } },
      responseRules: [
        {
          name: ' ',
          match: { statusCodes: ' 404 ', header: '', operator: 'Equals', value: 'x' },
          action: 'Forward',
          respond: { statusCode: 404 },
          forward: { origin: ' backup ', path: '' },
        },
        { match: { statusCodes: '500-599', header: 'x-kind', operator: 'Present', value: 'ignored' }, action: 'Template', template: { statusCode: '' } },
      ],
    });
    expect(p.action).toBe('Respond');
    expect(p.respond).toEqual({ statusCode: 410, contentType: 'text/plain; charset=utf-8', body: null, headers: { 'Cache-Control': 'no-store' } });
    expect(p.redirect).toBeNull();
    expect(p.responseRules[0]).toMatchObject({
      name: null,
      match: { statusCodes: '404', header: null, operator: 'Present', value: null, ignoreCase: true },
      action: 'Forward',
      respond: null,
      redirect: null,
      template: null,
      forward: { origin: 'backup', path: null },
    });
    expect(p.responseRules[1]).toMatchObject({ match: { header: 'x-kind', value: null }, template: { statusCode: 0 }, forward: null });
  });

  it('keeps header names of a static response as they are across the PascalCase boundary', () => {
    const wire = keysToPascalCase({ respond: { statusCode: 200, headers: { 'x-frame-options': 'DENY' } }, responseRules: [{ respond: { headers: { etag: '"1"' } } }] });
    expect(wire.Respond.Headers).toEqual({ 'x-frame-options': 'DENY' });
    expect(wire.ResponseRules[0].Respond.Headers).toEqual({ etag: '"1"' });
    expect(keysToCamelCase(wire).respond.headers).toEqual({ 'x-frame-options': 'DENY' });
  });

  it('shows the action and response rules as badges and counts the rules in the navigator', () => {
    expect(activePolicyBadges({ action: 'Respond' })[0]).toEqual({ key: 'respond', tone: 'accent' });
    expect(activePolicyBadges({ action: 'Redirect' })[0]).toEqual({ key: 'redirect', tone: 'accent' });
    expect(activePolicyBadges({ responseRules: [defaultResponseRule()] }).map((b) => b.key)).toContain('responseRules');
    // A static endpoint ignores response rules, so they are not advertised.
    expect(activePolicyBadges({ action: 'Respond', responseRules: [defaultResponseRule()] }).map((b) => b.key)).not.toContain('responseRules');
    expect(sectionSummary({ responseRules: [defaultResponseRule(), defaultResponseRule()] }).responseRules).toBe(2);
  });
});

describe('endpoint actions (7.4.0): validation', () => {
  it('accepts template variables the server accepts and reports the first other one', () => {
    expect(unknownActionTemplateVariable('{request_id} {rest} {status} {header:X} {route.id} {listener}')).toBeNull();
    expect(unknownActionTemplateVariable('{"error":"{request_id}"}')).toBeNull();
    expect(unknownActionTemplateVariable('/a/{foo-bar}')).toBe('foo-bar');
    expect(unknownActionTemplateVariable('{header:}')).toBe('header:');
  });

  it('checks a redirect Location like StaticResponseRenderer', () => {
    expect(redirectLocationProblem('https://example.com/docs/{rest}')).toBeNull();
    expect(redirectLocationProblem('{scheme}://{host}/x')).toBeNull();
    expect(redirectLocationProblem('/docs')).toBeNull();
    expect(redirectLocationProblem('')).toBe('locationRequired');
    expect(redirectLocationProblem('/a b')).toBe('locationWhitespace');
    expect(redirectLocationProblem('https://user@evil.example/')).toBe('locationHost');
    expect(redirectLocationProblem('https:///x')).toBe('locationHost');
    expect(redirectLocationProblem('ftp://example.com/')).toBe('locationScheme');
    expect(redirectLocationProblem('docs')).toBe('locationRelative');
    expect(redirectLocationProblem('//evil.example')).toBe('locationProtocolRelative');
    expect(forwardPathProblem('/\\evil')).toBe('locationProtocolRelative');
  });

  it('validates the endpoint Respond and Redirect settings only for the chosen action', () => {
    const bad = {
      respond: { statusCode: 700, contentType: 'not a type', body: 'x'.repeat(262145), headers: { 'Transfer-Encoding': 'chunked', 'Content-Type': 'a/b', 'bad name': 'x', 'X-A': 'a\nb' } },
      redirect: { statusCode: 200, location: '//evil' },
    };
    expect(validateEndpointPolicies({ ...bad, action: 'Proxy' }, t).filter((e) => /static|redirect|location/.test(e))).toEqual([]);
    const respond = validateEndpointPolicies({ ...bad, action: 'Respond' }, t);
    for (const key of ['staticStatus', 'staticContentType', 'staticBodyTooLong', 'staticHeaderProtected', 'staticHeaderContentType', 'staticHeaderName', 'staticHeaderLineBreak'])
      expect([key, has(respond, `policies.v.${key}`)]).toEqual([key, true]);
    const redirect = validateEndpointPolicies({ ...bad, action: 'Redirect' }, t);
    expect(has(redirect, 'policies.v.redirectStatus')).toBe(true);
    expect(has(redirect, 'policies.v.locationProtocolRelative')).toBe(true);
    expect(validateEndpointPolicies(withEndpointAction({ identifier: 'ep' }, 'Respond'), t)).toEqual([]);
    expect(validateEndpointPolicies(withEndpointAction({ identifier: 'ep' }, 'Redirect'), t)).toEqual([]);
  });

  it('validates response rules like PolicyValidator.ValidateResponseRules', () => {
    const rule = (patch) => ({ ...defaultResponseRule(), ...patch });
    expect(validateResponseRules([rule({})], t)).toEqual([]);
    const errors = validateResponseRules(
      [
        rule({ name: 'dup' }),
        rule({ name: 'dup', match: { statusCodes: '99' } }),
        rule({ name: 'has space', match: { statusCodes: '404', header: 'x-a', operator: 'Equals', value: '' } }),
        rule({ match: { statusCodes: '404', header: 'x-a', operator: 'Regex', value: '(' } }),
        rule({ match: { statusCodes: '404', header: 'x-a', operator: 'Cidr', value: '10.0.0.0/8' } }),
        withResponseRuleAction(rule({ match: { statusCodes: '200-299' } }), 'Template'),
        { ...withResponseRuleAction(rule({}), 'Template'), template: { statusCode: 302 } },
        withResponseRuleAction(rule({}), 'Forward'),
        { ...withResponseRuleAction(rule({}), 'Forward'), forward: { origin: 'b', path: 'relative' } },
      ],
      t
    );
    for (const key of [
      'responseRuleNameDuplicate',
      'responseRuleStatusCodes',
      'responseRuleName',
      'responseRuleValue',
      'responseRuleRegex',
      'responseRuleOperator',
      'responseRuleTemplateKeep',
      'responseRuleTemplateStatus',
      'responseRuleForwardOrigin',
      'locationRelative',
    ])
      expect([key, has(errors, `policies.v.${key}`)]).toEqual([key, true]);
    // A template that keeps the origin's status is fine for 4xx and 5xx statuses.
    expect(validateResponseRules([withResponseRuleAction(rule({ match: { statusCodes: '404,500-599' } }), 'Template')], t)).toEqual([]);
    const tooMany = Array.from({ length: MAX_RESPONSE_RULES + 1 }, () => rule({}));
    expect(has(validateResponseRules(tooMany, t), 'policies.v.responseRulesTooMany')).toBe(true);
    expect(statusCodeSetWithin('404, 500-599', 400, 599)).toBe(true);
    expect(statusCodeSetWithin('302,404', 400, 599)).toBe(false);
  });
});

describe('endpoint actions (7.4.0): analytics counters', () => {
  it('lists StaticResponses and ResponseRuleMatches with their dimensions', () => {
    expect(COUNTER_DIMENSIONS.StaticResponses).toEqual(['listener', 'endpoint']);
    expect(COUNTER_DIMENSIONS.ResponseRuleMatches).toEqual(['listener', 'endpoint', 'origin']);
  });
});
