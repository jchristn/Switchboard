import { describe, expect, it } from 'vitest';
import { REDACTED, isSensitiveHeader, redactHeaderRows, redactJsonBody } from './redact';

describe('redact', () => {
  it('recognizes credential headers case-insensitively', () => {
    expect(isSensitiveHeader('Authorization')).toBe(true);
    expect(isSensitiveHeader(' x-api-key ')).toBe(true);
    expect(isSensitiveHeader('Content-Type')).toBe(false);
  });

  it('redacts credential header rows and keeps others', () => {
    const rows = redactHeaderRows([
      { key: 'Authorization', value: 'Bearer abc' },
      { key: 'Accept', value: 'application/json' },
    ]);
    expect(rows[0].value).toBe(REDACTED);
    expect(rows[1].value).toBe('application/json');
  });

  it('redacts secret fields in JSON bodies, including nested ones', () => {
    const out = JSON.parse(redactJsonBody('{"Username":"amy","Password":"hunter22","Management":{"AdminToken":"t"}}'));
    expect(out.Username).toBe('amy');
    expect(out.Password).toBe(REDACTED);
    expect(out.Management.AdminToken).toBe(REDACTED);
  });

  it('leaves non-JSON and secret-free bodies unchanged', () => {
    expect(redactJsonBody('not json')).toBe('not json');
    expect(redactJsonBody('{"Name":"x"}')).toBe('{"Name":"x"}');
    expect(redactJsonBody('')).toBe('');
  });
});
