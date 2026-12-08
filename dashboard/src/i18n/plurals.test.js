import { describe, it, expect } from 'vitest';
import i18next from 'i18next';
import { resources } from './resources';

// Count strings in the analytics panels use i18next plural forms (`_one`, `_other`, and the other categories each
// locale's Intl.PluralRules has), so a single origin reads "1 origin", not "1 origins".
async function translator(lng) {
  const instance = i18next.createInstance();
  await instance.init({ lng, fallbackLng: 'en', resources, interpolation: { escapeValue: false } });
  return instance.t.bind(instance);
}

describe('analytics plural forms', () => {
  it('uses the singular for one in English', async () => {
    const t = await translator('en');
    expect(t('analyticsSurfaces.timeline.summary', { count: 1, attention: 'none' })).toBe('1 origin; not healthy at the latest sample: none');
    expect(t('analyticsSurfaces.timeline.summary', { count: 3, attention: 'none' })).toBe('3 origins; not healthy at the latest sample: none');
    expect(t('analytics.units.days', { value: '1', count: 1 })).toBe('1 day');
    expect(t('analytics.kpiNotes.errors', { value: '2', count: 2 })).toBe('2 errors');
    expect(t('analytics.conn.dial.summary', { pct: 'P99', value: '3 ms', connections: '1', count: 1 })).toBe('P99 3 ms over 1 connection.');
  });

  it('follows the locale plural rules (Russian few and many, Japanese other only)', async () => {
    const ru = await translator('ru');
    expect(ru('analytics.units.days', { value: '2', count: 2 })).toBe('2 дня');
    expect(ru('analytics.units.days', { value: '5', count: 5 })).toBe('5 дней');
    expect(ru('analytics.units.days', { value: '21', count: 21 })).toBe('21 день');
    const ja = await translator('ja');
    expect(ja('analytics.units.days', { value: '1', count: 1 })).toBe('1日');
  });

  it('has every plural category of each locale for every plural key', () => {
    const flatten = (obj, prefix = '', out = {}) => {
      for (const [key, value] of Object.entries(obj)) {
        const path = prefix ? `${prefix}.${key}` : key;
        if (value && typeof value === 'object') flatten(value, path, out);
        else out[path] = value;
      }
      return out;
    };
    const en = flatten(resources.en.translation);
    const stems = Object.keys(en).filter((key) => key.endsWith('_other')).map((key) => key.slice(0, -'_other'.length));
    expect(stems).toContain('analyticsSurfaces.load.summary');
    for (const locale of Object.keys(resources)) {
      const catalog = flatten(resources[locale].translation);
      const categories = new Intl.PluralRules(locale).resolvedOptions().pluralCategories;
      for (const stem of stems) for (const category of categories) expect(catalog[`${stem}_${category}`], `${locale} ${stem}_${category}`).toBeTruthy();
    }
  });
});
