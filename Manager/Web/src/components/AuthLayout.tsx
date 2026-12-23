import { useEffect, type ReactNode } from 'react';
import { Button, Card, Flex, Tooltip, Typography, theme as antTheme } from 'antd';
import { MoonOutlined, SunOutlined } from '@ant-design/icons';
import { useTheme } from '../views/FeatureMatrix/theme';
import { useAppVersion } from '../version/useAppVersion';
import { BrandMark } from './BrandMark';

const { Text, Title } = Typography;

interface AuthLayoutProps {
  /** Name of the page in the browser tab, such as "Sign in". */
  pageTitle: string;
  /** One line under the product name, such as "Sign in to manage feature flags". */
  subtitle: string;
  children: ReactNode;
}

/** The frame of the signed-out pages (sign-in and first setup): a centred card on a soft backdrop. */
export function AuthLayout({ pageTitle, subtitle, children }: AuthLayoutProps) {
  const [themeMode, toggleTheme] = useTheme();
  const appVersion = useAppVersion();
  const { token } = antTheme.useToken();
  const isDark = themeMode === 'dark';

  useEffect(() => {
    document.title = `${pageTitle} · Feature Switcher`;
  }, [pageTitle]);

  return (
    <Flex vertical align="center" justify="center" className="auth-backdrop" style={{ minHeight: '100vh', padding: 24 }}>
      <div style={{ position: 'absolute', top: 16, right: 24 }}>
        <Tooltip title={isDark ? 'Switch to light mode' : 'Switch to dark mode'}>
          <Button
            type="text"
            shape="circle"
            icon={isDark ? <SunOutlined /> : <MoonOutlined />}
            onClick={toggleTheme}
            aria-label={isDark ? 'Switch to light mode' : 'Switch to dark mode'}
          />
        </Tooltip>
      </div>

      <Card variant="borderless" className="auth-card" style={{ width: 400, maxWidth: '100%' }}>
        <Flex vertical align="center" gap={6} style={{ marginBottom: 28 }}>
          <BrandMark size={52} />
          <Title level={3} style={{ margin: '12px 0 0', letterSpacing: -0.4 }}>Feature Switcher</Title>
          <Text type="secondary">{subtitle}</Text>
        </Flex>
        {children}
      </Card>

      {appVersion && appVersion !== 'unknown' && (
        <Text type="secondary" style={{ fontSize: 12, marginTop: 20 }}>v{appVersion}</Text>
      )}

      <style>{`
        .auth-backdrop {
          background:
            radial-gradient(1200px 600px at 50% -10%, ${isDark ? 'rgba(59, 91, 253, 0.18)' : 'rgba(59, 91, 253, 0.10)'}, transparent 60%),
            ${token.colorBgLayout};
        }
        .auth-card {
          box-shadow: ${isDark
            ? '0 0 0 1px rgba(255, 255, 255, 0.06), 0 12px 32px rgba(0, 0, 0, 0.45)'
            : '0 0 0 1px rgba(16, 24, 40, 0.04), 0 12px 32px rgba(16, 24, 40, 0.08)'};
        }
        .auth-card .ant-card-body { padding: 36px 32px 32px; }
      `}</style>
    </Flex>
  );
}
