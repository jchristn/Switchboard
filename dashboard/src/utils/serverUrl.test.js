import { describe, it, expect, beforeEach } from 'vitest';
import {
  SERVER_KEY,
  STORAGE_VERSION_KEY,
  NOTICE_KEY,
  STORAGE_VERSION,
  defaultServerUrl,
  migratedServerUrl,
  migrateStoredServerUrl,
  readServerUrlNotice,
  clearServerUrlNotice,
} from './serverUrl';

describe('defaultServerUrl', () => {
  it('uses the page host and protocol with the management port', () => {
    expect(defaultServerUrl({ protocol: 'http:', hostname: 'myhost' })).toBe('http://myhost:9000');
    expect(defaultServerUrl({ protocol: 'https:', hostname: 'sb.example.com' })).toBe('https://sb.example.com:9000');
    expect(defaultServerUrl({ protocol: 'http:', hostname: '[::1]' })).toBe('http://[::1]:9000');
  });

  it('falls back to http://localhost:9000 off the web', () => {
    expect(defaultServerUrl({ protocol: 'file:', hostname: '' })).toBe('http://localhost:9000');
    expect(defaultServerUrl(null)).toBe('http://localhost:9000');
  });

  it('reads window.location by default', () => {
    expect(defaultServerUrl()).toBe(`${window.location.protocol}//${window.location.hostname}:9000`);
  });
});

describe('migratedServerUrl', () => {
  it('moves port 8000 to 9000 and keeps the rest of the URL', () => {
    expect(migratedServerUrl('http://localhost:8000')).toBe('http://localhost:9000');
    expect(migratedServerUrl('https://sb.example.com:8000/')).toBe('https://sb.example.com:9000/');
    expect(migratedServerUrl('http://10.0.0.5:8000/base')).toBe('http://10.0.0.5:9000/base');
  });

  it('leaves other URLs alone', () => {
    expect(migratedServerUrl('http://localhost:9000')).toBeNull();
    expect(migratedServerUrl('http://localhost')).toBeNull();
    expect(migratedServerUrl('http://localhost:18000')).toBeNull();
    expect(migratedServerUrl('not a url')).toBeNull();
    expect(migratedServerUrl('')).toBeNull();
  });
});

describe('migrateStoredServerUrl', () => {
  beforeEach(() => localStorage.clear());

  it('moves a pre-v7 URL on port 8000 to 9000 once and stores a notice', () => {
    localStorage.setItem(SERVER_KEY, 'http://myhost:8000');
    const notice = migrateStoredServerUrl();
    expect(notice).toEqual({ from: 'http://myhost:8000', to: 'http://myhost:9000' });
    expect(localStorage.getItem(SERVER_KEY)).toBe('http://myhost:9000');
    expect(localStorage.getItem(STORAGE_VERSION_KEY)).toBe(String(STORAGE_VERSION));
    expect(readServerUrlNotice()).toEqual(notice);

    // Once only: a URL the user sets back to 8000 afterwards is kept.
    localStorage.setItem(SERVER_KEY, 'http://myhost:8000');
    expect(migrateStoredServerUrl()).toBeNull();
    expect(localStorage.getItem(SERVER_KEY)).toBe('http://myhost:8000');
  });

  it('records the version without a notice when there is nothing to move', () => {
    expect(migrateStoredServerUrl()).toBeNull();
    expect(localStorage.getItem(STORAGE_VERSION_KEY)).toBe(String(STORAGE_VERSION));
    localStorage.setItem(SERVER_KEY, 'http://myhost:8000');
    expect(migrateStoredServerUrl()).toBeNull();
    expect(localStorage.getItem(SERVER_KEY)).toBe('http://myhost:8000');

    localStorage.clear();
    localStorage.setItem(SERVER_KEY, 'https://sb.example.com:9443');
    expect(migrateStoredServerUrl()).toBeNull();
    expect(localStorage.getItem(SERVER_KEY)).toBe('https://sb.example.com:9443');
    expect(localStorage.getItem(NOTICE_KEY)).toBeNull();
  });

  it('clears the notice and ignores a damaged one', () => {
    localStorage.setItem(NOTICE_KEY, '{bad json');
    expect(readServerUrlNotice()).toBeNull();
    localStorage.setItem(NOTICE_KEY, JSON.stringify({ from: 'a', to: 'b' }));
    clearServerUrlNotice();
    expect(readServerUrlNotice()).toBeNull();
  });

  it('survives storage that throws', () => {
    const broken = {
      getItem: () => {
        throw new Error('denied');
      },
    };
    expect(migrateStoredServerUrl(broken)).toBeNull();
    expect(readServerUrlNotice(broken)).toBeNull();
  });
});
