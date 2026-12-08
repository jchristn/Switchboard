#!/usr/bin/env node
// Catalog checks for the dashboard's translations. Run with `npm run i18n:check`; CI runs it on every push.
//
//   1. Missing keys: every locale has exactly the key set of the base locale (en), with the same value types,
//      no empty strings, and the same {{placeholders}} and $t() references as the English text. A plural key
//      (`summary_one`, `summary_other` in en) has, in each locale, exactly that locale's plural categories
//      (Intl.PluralRules: `_other` only in Japanese, `_one`, `_few`, `_many`, `_other` in Russian, all six in
//      Arabic), each with the placeholders of the English `_other` text.
//   2. Orphan keys: every key in the base catalog is referenced from source, either literally
//      ('nav.dashboard') or through a template literal that builds it (`policies.sections.${s}`).
//
// Hard-coded strings are caught by ESLint (`npm run lint`, see .eslintrc.cjs), and pseudo-locale coverage runs
// in the Vitest suite (src/i18n/pseudo.test.jsx).
//
// Exit code 0 when every check passes, 1 when any check fails.

import { readFileSync, readdirSync, statSync } from 'node:fs';
import { join, relative, dirname } from 'node:path';
import { fileURLToPath } from 'node:url';
import * as espree from 'espree';

const ROOT = join(dirname(fileURLToPath(import.meta.url)), '..');
const SRC = join(ROOT, 'src');
const LOCALES_DIR = join(SRC, 'i18n', 'locales');
const BASE_LOCALE = 'en';
const PLURAL_SUFFIXES = ['_zero', '_one', '_two', '_few', '_many', '_other'];

function flatten(obj, prefix = '', out = {}) {
  for (const [k, v] of Object.entries(obj)) {
    const key = prefix ? `${prefix}.${k}` : k;
    if (v && typeof v === 'object' && !Array.isArray(v)) flatten(v, key, out);
    else out[key] = v;
  }
  return out;
}

function tokens(value) {
  const s = String(value);
  const placeholders = s.match(/\{\{\s*[\w.]+\s*(?:,[^}]*)?\}\}/g) || [];
  const nested = s.match(/\$t\([^)]*\)/g) || [];
  return [...placeholders.map((p) => p.replace(/\s+/g, '')), ...nested].sort();
}

function loadCatalog(locale) {
  return flatten(JSON.parse(readFileSync(join(LOCALES_DIR, locale, 'translation.json'), 'utf8')));
}

function walk(dir, files = []) {
  for (const name of readdirSync(dir)) {
    const full = join(dir, name);
    if (statSync(full).isDirectory()) {
      if (full === LOCALES_DIR) continue;
      walk(full, files);
    } else if (/\.(js|jsx)$/.test(name) && !/\.(test|spec)\.(js|jsx)$/.test(name)) {
      files.push(full);
    }
  }
  return files;
}

function escapeRegex(s) {
  return s.replace(/[.*+?^${}()|[\]\\]/g, '\\$&');
}

// Parses every source file and collects its string literals, plus the static parts of each template literal
// that has expressions (`policies.sections.${s}` gives ['policies.sections.', '']).
function collectSourceReferences(files) {
  const literals = new Set();
  const templates = [];
  const visit = (node) => {
    if (!node || typeof node.type !== 'string') return;
    if (node.type === 'Literal' && typeof node.value === 'string') literals.add(node.value);
    else if (node.type === 'JSXText') literals.add(node.value.trim());
    else if (node.type === 'TemplateLiteral') {
      const statics = node.quasis.map((q) => q.value.cooked ?? q.value.raw);
      if (node.expressions.length === 0) literals.add(statics[0]);
      else templates.push(statics);
    }
    for (const [key, value] of Object.entries(node)) {
      if (key === 'parent' || key === 'loc' || key === 'range') continue;
      if (Array.isArray(value)) value.forEach(visit);
      else if (value && typeof value === 'object') visit(value);
    }
  };
  for (const file of files) {
    const ast = espree.parse(readFileSync(file, 'utf8'), {
      ecmaVersion: 'latest',
      sourceType: 'module',
      ecmaFeatures: { jsx: true },
    });
    visit(ast);
  }
  return { literals, templates };
}

/** The plural stem of a key (`summary_one` gives `summary`), or null. */
function pluralStem(key) {
  const suffix = PLURAL_SUFFIXES.find((s) => key.endsWith(s));
  return suffix ? key.slice(0, -suffix.length) : null;
}

/** The keys a locale must have for each plural stem of the base catalog, with the base key to compare each to. */
function pluralKeys(stems, locale) {
  const categories = new Intl.PluralRules(locale).resolvedOptions().pluralCategories;
  const out = {};
  for (const stem of stems) for (const category of categories) out[`${stem}_${category}`] = `${stem}_other`;
  return out;
}

function checkMissing(base, locales) {
  const problems = [];
  const stems = new Set(Object.keys(base).map(pluralStem).filter(Boolean));
  const baseKeys = Object.keys(base).filter((key) => !stems.has(pluralStem(key)));
  for (const [key, value] of Object.entries(base)) {
    if (typeof value !== 'string' || value.length === 0) problems.push(`${BASE_LOCALE}: "${key}" is empty or not a string`);
  }
  const ownPlurals = pluralKeys(stems, BASE_LOCALE);
  for (const key of Object.keys(ownPlurals)) if (!(key in base)) problems.push(`${BASE_LOCALE}: missing plural form "${key}"`);
  for (const stem of stems) if (!(`${stem}_other` in base)) problems.push(`${BASE_LOCALE}: plural "${stem}" has no _other form`);
  for (const key of Object.keys(base)) if (pluralStem(key) && !(key in ownPlurals)) problems.push(`${BASE_LOCALE}: "${key}" is not a plural category of ${BASE_LOCALE}`);
  for (const locale of locales) {
    const catalog = loadCatalog(locale);
    const plurals = pluralKeys(stems, locale);
    for (const [key, baseKey] of Object.entries(plurals)) {
      if (!(baseKey in base)) continue;
      const value = catalog[key];
      if (typeof value !== 'string' || value.length === 0) {
        problems.push(`${locale}: missing plural form "${key}"`);
        continue;
      }
      const expected = tokens(base[baseKey]).join(' ');
      const actual = tokens(value).join(' ');
      if (expected !== actual) problems.push(`${locale}: "${key}" has placeholders [${actual}], expected [${expected}]`);
    }
    for (const key of baseKeys) {
      if (!(key in catalog)) {
        problems.push(`${locale}: missing "${key}"`);
        continue;
      }
      const value = catalog[key];
      if (typeof value !== 'string' || value.length === 0) {
        problems.push(`${locale}: "${key}" is empty or not a string`);
        continue;
      }
      const expected = tokens(base[key]).join(' ');
      const actual = tokens(value).join(' ');
      if (expected !== actual) problems.push(`${locale}: "${key}" has placeholders [${actual}], expected [${expected}]`);
    }
    for (const key of Object.keys(catalog)) {
      if (stems.has(pluralStem(key))) {
        if (!(key in plurals)) problems.push(`${locale}: "${key}" is not a plural category of ${locale}`);
      } else if (!(key in base)) problems.push(`${locale}: "${key}" is not in the ${BASE_LOCALE} catalog`);
    }
  }
  return problems;
}

function checkOrphans(base, files) {
  const { literals, templates } = collectSourceReferences(files);
  const namespaces = new Set(Object.keys(base).map((k) => k.split('.')[0]));
  const matchers = [];
  const suffixes = [];
  for (const statics of templates) {
    const prefix = statics[0];
    if (prefix.length === 0) {
      // `${someKey}Tip`: the dynamic part is itself a key, so the suffix extends a key named elsewhere.
      if (statics.length === 2 && statics[1].length > 0) suffixes.push(statics[1]);
      continue;
    }
    if (!namespaces.has(prefix.split('.')[0]) || !prefix.includes('.')) continue;
    matchers.push(new RegExp(`^${statics.map(escapeRegex).join('.+')}$`));
  }
  const isUsed = (key) =>
    literals.has(key) ||
    matchers.some((re) => re.test(key)) ||
    suffixes.some((suffix) => key.endsWith(suffix) && literals.has(key.slice(0, -suffix.length)));

  const problems = [];
  for (const key of Object.keys(base)) {
    const plural = PLURAL_SUFFIXES.find((s) => key.endsWith(s));
    const stem = plural ? key.slice(0, -plural.length) : key;
    if (!isUsed(key) && !isUsed(stem)) problems.push(`${BASE_LOCALE}: "${key}" is not referenced from src/`);
  }
  return problems;
}

const locales = readdirSync(LOCALES_DIR).filter((l) => l !== BASE_LOCALE && statSync(join(LOCALES_DIR, l)).isDirectory());
const base = loadCatalog(BASE_LOCALE);
const files = walk(SRC);

const results = [
  ['Missing keys', checkMissing(base, locales)],
  ['Orphan keys', checkOrphans(base, files)],
];

let failed = false;
for (const [name, problems] of results) {
  if (problems.length === 0) {
    console.log(`PASS  ${name}`);
  } else {
    failed = true;
    console.log(`FAIL  ${name} (${problems.length})`);
    for (const p of problems) console.log(`      ${p}`);
  }
}
console.log(
  `\n${Object.keys(base).length} keys, ${locales.length + 1} locales, ${files.length} source files under ${relative(ROOT, SRC)}/`
);
process.exit(failed ? 1 : 0);
