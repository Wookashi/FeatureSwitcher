import { getToken, getTokenTimes, setIsSystemAdmin, setToken } from './authToken';

// ADR 0007: the token is renewed only on user input, so a session ends after one token lifetime without
// activity. Background requests (e.g. the Feature Matrix auto refresh) must not keep it alive.
const ACTIVITY_EVENTS = ['pointerdown', 'keydown'] as const;

let installed = false;
let renewing = false;

async function renewIfDue(): Promise<void> {
  if (renewing || !getToken()) return;

  const times = getTokenTimes();
  if (!times) return;
  const now = Date.now();
  // Renew after half of the lifetime; an expired token cannot be renewed, the 401 handling takes over.
  if (now >= times.expiresAt || now < times.issuedAt + (times.expiresAt - times.issuedAt) / 2) return;

  const tokenBefore = getToken();
  renewing = true;
  try {
    const response = await fetch('/api/auth/refresh', {
      method: 'POST',
      headers: { Authorization: `Bearer ${tokenBefore}` },
    });
    // A refused renewal is not an error: the current token is used until it expires.
    if (!response.ok) return;

    const data = await response.json();
    // Skip if the user logged out or in again meanwhile.
    if (getToken() !== tokenBefore) return;
    setToken(data.token);
    setIsSystemAdmin(data.isSystemAdmin);
  } catch {
    // Network problem: try again on the next activity.
  } finally {
    renewing = false;
  }
}

function onActivity(): void {
  void renewIfDue();
}

/** Starts renewing the session on user activity. Safe to call more than once. */
export function installSessionRenewal(): void {
  if (installed) return;
  installed = true;
  for (const type of ACTIVITY_EVENTS) {
    document.addEventListener(type, onActivity, { capture: true, passive: true });
  }
}
