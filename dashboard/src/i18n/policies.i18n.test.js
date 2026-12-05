import { describe, it, expect } from 'vitest';
import { resources } from './resources';
import { KEY_SOURCES, MATCH_OPERATORS, MATCH_SOURCES, HEADER_ACTIONS, HEADER_PHASES, IP_FILTER_MODES, PINNING_FALLBACKS } from '../utils/policies';
import { ENDPOINT_POLICY_SECTIONS } from '../components/policies/EndpointPolicyEditor';

function flatten(obj, prefix = '') {
  return Object.entries(obj).reduce((acc, [k, v]) => {
    const key = prefix ? `${prefix}.${k}` : k;
    if (v && typeof v === 'object') Object.assign(acc, flatten(v, key));
    else acc[key] = v;
    return acc;
  }, {});
}

const placeholders = (s) => (String(s).match(/\{\{\s*\w+\s*\}\}|\{[a-z_:.A-Z]+\}/g) || []).sort();

const en = flatten(resources.en.translation.policies);
const locales = Object.keys(resources).filter((l) => l !== 'en');

describe('policies i18n block', () => {
  it('has a label for every enum value and editor section', () => {
    ENDPOINT_POLICY_SECTIONS.forEach((s) => expect(en[`sections.${s}`]).toBeTruthy());
    KEY_SOURCES.forEach((s) => expect(en[`keySources.${s}`]).toBeTruthy());
    MATCH_OPERATORS.forEach((s) => expect(en[`match.operators.${s}`]).toBeTruthy());
    MATCH_SOURCES.forEach((s) => expect(en[`match.sources.${s}`]).toBeTruthy());
    HEADER_ACTIONS.forEach((s) => expect(en[`headers.actions.${s}`]).toBeTruthy());
    HEADER_PHASES.forEach((s) => expect(en[`headers.phases.${s}`]).toBeTruthy());
    IP_FILTER_MODES.forEach((s) => expect(en[`ipFilter.modes.${s}`]).toBeTruthy());
    PINNING_FALLBACKS.forEach((s) => expect(en[`pinning.fallbacks.${s}`]).toBeTruthy());
  });

  it.each(locales)('%s translates every key with the same placeholders', (locale) => {
    const block = resources[locale].translation.policies;
    expect(block).toBeTruthy();
    const flat = flatten(block);
    expect(Object.keys(flat).sort()).toEqual(Object.keys(en).sort());
    for (const [key, value] of Object.entries(en)) {
      expect(typeof flat[key]).toBe('string');
      expect(flat[key].length).toBeGreaterThan(0);
      expect([key, placeholders(flat[key])]).toEqual([key, placeholders(value)]);
    }
  });
});
