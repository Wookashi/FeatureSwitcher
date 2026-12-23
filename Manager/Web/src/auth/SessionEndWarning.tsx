import { useEffect, useState } from 'react';
import { Alert, Button } from 'antd';
import { getTokenTimes, removeToken } from './authToken';

/** How long before the end of the session the warning appears. */
const WARNING_MS = 5 * 60 * 1000;
const TICK_MS = 10 * 1000;

/**
 * Warns before the session reaches Jwt:MaxSessionMinutes (ADR 0007): activity cannot extend it, so the user
 * has to sign in again. A request sent after the end is refused, not carried out.
 */
export default function SessionEndWarning() {
  const [now, setNow] = useState(() => Date.now());
  const [dismissedFor, setDismissedFor] = useState<number | null>(null);

  useEffect(() => {
    const timer = window.setInterval(() => setNow(Date.now()), TICK_MS);
    return () => window.clearInterval(timer);
  }, []);

  const sessionEndsAt = getTokenTimes()?.sessionEndsAt ?? null;
  if (sessionEndsAt === null || sessionEndsAt === dismissedFor) return null;
  const remaining = sessionEndsAt - now;
  if (remaining <= 0 || remaining > WARNING_MS) return null;

  const minutes = Math.ceil(remaining / 60000);

  return (
    // The app-wide ThemeModeProvider themes this warning like the page under it.
    <div
      role="status"
      style={{ position: 'fixed', bottom: 24, left: '50%', transform: 'translateX(-50%)', zIndex: 1100, maxWidth: 520, width: 'calc(100% - 48px)' }}
    >
      <Alert
        type="warning"
        showIcon
        closable={{ onClose: () => setDismissedFor(sessionEndsAt) }}
        title={`Your session ends in ${minutes === 1 ? 'less than a minute' : `${minutes} minutes`}`}
        description={`At ${new Date(sessionEndsAt).toLocaleTimeString([], { hour: '2-digit', minute: '2-digit' })} you will need to sign in again; changes sent after that are not saved.`}
        action={
          <Button
            size="small"
            onClick={() => {
              removeToken();
              window.location.href = '/login';
            }}
          >
            Sign in again
          </Button>
        }
      />
    </div>
  );
}
