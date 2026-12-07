// Password policy shared with the server: at least 8 and at most 256 characters.
export const PASSWORD_MIN_LENGTH = 8;
export const PASSWORD_MAX_LENGTH = 256;

/**
 * Check a new password and its confirmation. Returns a list of { key, params } problems (i18n keys under
 * `password.v.*`), empty when the pair is acceptable.
 */
export function validateNewPassword(password, confirm) {
  const problems = [];
  const value = String(password ?? '');
  if (value.length === 0) problems.push({ key: 'password.v.required' });
  else if (value.length < PASSWORD_MIN_LENGTH) problems.push({ key: 'password.v.tooShort', params: { min: PASSWORD_MIN_LENGTH } });
  else if (value.length > PASSWORD_MAX_LENGTH) problems.push({ key: 'password.v.tooLong', params: { max: PASSWORD_MAX_LENGTH } });
  if (confirm !== undefined && value !== String(confirm ?? '')) problems.push({ key: 'password.v.mismatch' });
  return problems;
}

/** The server's own explanation from an ApiError (its Description), or the error message. */
export function serverMessage(err) {
  const body = err?.body;
  if (body && typeof body === 'object') return body.description || body.message || err.message || '';
  return err?.message || '';
}
