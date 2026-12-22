const TOKEN_KEY = 'jwt_token';
const IS_ADMIN_KEY = 'is_system_admin';

export function getToken(): string | null {
  return localStorage.getItem(TOKEN_KEY);
}

export function setToken(token: string): void {
  localStorage.setItem(TOKEN_KEY, token);
}

export function removeToken(): void {
  localStorage.removeItem(TOKEN_KEY);
  localStorage.removeItem(IS_ADMIN_KEY);
}

export interface TokenTimes {
  /** Milliseconds since epoch. */
  issuedAt: number;
  /** Milliseconds since epoch. */
  expiresAt: number;
  /**
   * Milliseconds since epoch: when the session ends for good and no renewal helps; null for tokens issued
   * before the Manager added it.
   */
  sessionEndsAt: number | null;
}

/** Issue and expiry time of the stored token, or null when there is none or it cannot be read. */
export function getTokenTimes(): TokenTimes | null {
  const token = getToken();
  if (!token) return null;

  try {
    const payload = JSON.parse(atob(token.split('.')[1].replace(/-/g, '+').replace(/_/g, '/')));
    if (typeof payload.exp !== 'number') return null;
    // Claims are in seconds; tokens issued before session renewal have no iat.
    const expiresAt = payload.exp * 1000;
    const issuedAt = typeof payload.iat === 'number' ? payload.iat * 1000 : expiresAt;
    const sessionEndsAt = typeof payload.session_end === 'number' ? payload.session_end * 1000 : null;
    return { issuedAt, expiresAt, sessionEndsAt };
  } catch {
    return null;
  }
}

export function isTokenExpired(): boolean {
  const times = getTokenTimes();
  return times === null || times.expiresAt < Date.now();
}

export function setIsSystemAdmin(isSystemAdmin: boolean): void {
  localStorage.setItem(IS_ADMIN_KEY, String(isSystemAdmin));
}

export function getIsSystemAdmin(): boolean {
  return localStorage.getItem(IS_ADMIN_KEY) === 'true';
}
