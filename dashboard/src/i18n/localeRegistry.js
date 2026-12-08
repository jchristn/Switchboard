// Central registry of the locales Switchboard ships. Adding a locale is a matter of adding an entry
// here and a catalog under ./locales/<code>/, with no application logic changes. Direction metadata drives
// the document `dir` attribute so RTL locales lay out correctly.

import { PSEUDO_LOCALES } from './pseudo';

export const STORAGE_KEY = 'switchboard_locale';
export const DEFAULT_LOCALE = 'en';
export const FALLBACK_LOCALE = 'en';

export const LOCALES = [
  { code: 'en', dir: 'ltr', native: 'English', english: 'English' },
  { code: 'es', dir: 'ltr', native: 'Español', english: 'Spanish' },
  { code: 'pt', dir: 'ltr', native: 'Português', english: 'Portuguese' },
  { code: 'fr', dir: 'ltr', native: 'Français', english: 'French' },
  { code: 'it', dir: 'ltr', native: 'Italiano', english: 'Italian' },
  { code: 'de', dir: 'ltr', native: 'Deutsch', english: 'German' },
  { code: 'zh', dir: 'ltr', native: '中文（普通话）', english: 'Mandarin Chinese' },
  { code: 'yue', dir: 'ltr', native: '中文（廣東話）', english: 'Cantonese Chinese' },
  { code: 'ar', dir: 'rtl', native: 'العربية', english: 'Arabic' },
  { code: 'ru', dir: 'ltr', native: 'Русский', english: 'Russian' },
  { code: 'ms', dir: 'ltr', native: 'Bahasa Melayu', english: 'Malay' },
  { code: 'hi', dir: 'ltr', native: 'हिन्दी', english: 'Hindi' },
  { code: 'ja', dir: 'ltr', native: '日本語', english: 'Japanese' },
  { code: 'fa', dir: 'rtl', native: 'فارسی', english: 'Persian' },
];

export const SUPPORTED_CODES = LOCALES.map((l) => l.code);

export function localeMeta(code) {
  return LOCALES.find((l) => l.code === code) || LOCALES[0];
}

export function directionFor(code) {
  const pseudo = PSEUDO_LOCALES.find((p) => p.code === code);
  return pseudo ? pseudo.dir : localeMeta(code).dir;
}
