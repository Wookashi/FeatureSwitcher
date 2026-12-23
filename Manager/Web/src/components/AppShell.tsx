import { useEffect, useState, type ReactNode } from 'react';
import { useLocation, useNavigate } from 'react-router-dom';
import { Badge, Button, Dropdown, Flex, Layout, Tooltip, Typography, theme as antTheme } from 'antd';
import {
  AuditOutlined,
  ClearOutlined,
  DownOutlined,
  KeyOutlined,
  LogoutOutlined,
  MoonOutlined,
  SunOutlined,
  TableOutlined,
  TeamOutlined,
} from '@ant-design/icons';
import { getUserName, removeToken, useAuth } from '../auth';
import { useAppVersion } from '../version/useAppVersion';
import ChangePasswordModal from '../views/UserManagement/ChangePasswordModal';
import { usePendingDeletion } from '../views/PendingDeletion/usePendingDeletion';
import type { ThemeMode } from '../views/FeatureMatrix/theme';
import { surfacesFor } from '../theme/appTheme';
import { BrandMark } from './BrandMark';

const PRODUCT_NAME = 'Feature Switcher';

const { Header, Content } = Layout;
const { Text, Title } = Typography;

interface AppShellProps {
  /** Page title shown above the content. */
  title: string;
  /** One line under the title saying what the page is for. */
  subtitle?: ReactNode;
  /** Buttons on the right of the page title, such as "Add user". */
  actions?: ReactNode;
  themeMode: ThemeMode;
  onToggleTheme: () => void;
  /**
   * Items waiting on the Cleanup page, shown as a badge on its tab. Pages that load them anyway pass the
   * count; on the others the shell loads it itself, so the badge stays the same on every page.
   */
  cleanupCount?: number;
  children: ReactNode;
}

interface NavItem {
  path: string;
  label: string;
  icon: ReactNode;
  badge?: number;
}

/**
 * The frame of every signed-in page: a top bar with the product name, the admin navigation, the theme switch
 * and the user menu, then the page title and its content. Keeping it in one place keeps the pages consistent.
 */
export function AppShell({ title, subtitle, actions, themeMode, onToggleTheme, cleanupCount, children }: AppShellProps) {
  const navigate = useNavigate();
  const location = useLocation();
  const { isAdmin } = useAuth();
  const appVersion = useAppVersion();
  const { token } = antTheme.useToken();
  const [passwordModalOpen, setPasswordModalOpen] = useState(false);
  const isDark = themeMode === 'dark';
  const surfaces = surfacesFor(isDark);
  const userName = getUserName() ?? 'Account';
  const ownPending = usePendingDeletion(isAdmin && cleanupCount === undefined);
  const pendingCount = cleanupCount ?? ownPending.totalCount;

  // The browser tab names the page first, then the product, so several open tabs stay tellable apart.
  useEffect(() => {
    document.title = `${title} · ${PRODUCT_NAME}`;
  }, [title]);

  const navItems: NavItem[] = isAdmin
    ? [
        { path: '/', label: 'Features', icon: <TableOutlined /> },
        { path: '/cleanup', label: 'Cleanup', icon: <ClearOutlined />, badge: pendingCount },
        { path: '/audit-log', label: 'Audit log', icon: <AuditOutlined /> },
        { path: '/users', label: 'Users', icon: <TeamOutlined /> },
      ]
    : [];

  return (
    <Layout style={{ minHeight: '100vh' }}>
      <Header
        style={{
          position: 'sticky',
          top: 0,
          zIndex: 20,
          display: 'flex',
          alignItems: 'center',
          gap: 24,
          borderBottom: `1px solid ${surfaces.border}`,
          backdropFilter: 'saturate(180%) blur(12px)',
          WebkitBackdropFilter: 'saturate(180%) blur(12px)',
          lineHeight: 'normal',
        }}
      >
        <Flex
          align="center"
          gap={10}
          style={{ cursor: 'pointer', flexShrink: 0 }}
          onClick={() => navigate('/')}
          aria-label="Feature Switcher home"
        >
          <BrandMark size={28} />
          <Text strong style={{ fontSize: 15, letterSpacing: -0.2 }}>{PRODUCT_NAME}</Text>
          {appVersion && appVersion !== 'unknown' && (
            <Text type="secondary" className="version-chip">v{appVersion}</Text>
          )}
        </Flex>

        <nav className="app-nav" aria-label="Main">
          {navItems.map((item) => {
            const active = location.pathname === item.path;
            return (
              <button
                key={item.path}
                type="button"
                className={`app-nav-item${active ? ' active' : ''}`}
                aria-current={active ? 'page' : undefined}
                onClick={() => navigate(item.path)}
              >
                {item.icon}
                <span>{item.label}</span>
                {item.badge ? <Badge count={item.badge} size="small" color={token.colorWarning} /> : null}
              </button>
            );
          })}
        </nav>

        <Flex align="center" gap={4} style={{ marginLeft: 'auto' }}>
          <Tooltip title={isDark ? 'Switch to light mode' : 'Switch to dark mode'}>
            <Button
              type="text"
              shape="circle"
              icon={isDark ? <SunOutlined /> : <MoonOutlined />}
              onClick={onToggleTheme}
              aria-label={isDark ? 'Switch to light mode' : 'Switch to dark mode'}
            />
          </Tooltip>
          <Dropdown
            trigger={['click']}
            placement="bottomRight"
            menu={{
              items: [
                { key: 'who', label: <Text type="secondary">Signed in as <Text strong>{userName}</Text></Text>, disabled: true },
                { type: 'divider' },
                { key: 'password', icon: <KeyOutlined />, label: 'Change password' },
                { key: 'logout', icon: <LogoutOutlined />, label: 'Sign out', danger: true },
              ],
              onClick: ({ key }) => {
                if (key === 'password') setPasswordModalOpen(true);
                if (key === 'logout') {
                  removeToken();
                  window.location.href = '/login';
                }
              },
            }}
          >
            <Button type="text" className="user-button" aria-label="Account menu">
              <span className="user-avatar" aria-hidden>{userName.slice(0, 1).toUpperCase()}</span>
              <span className="user-name">{userName}</span>
              <DownOutlined style={{ fontSize: 10, opacity: 0.6 }} />
            </Button>
          </Dropdown>
        </Flex>
      </Header>

      <Content style={{ padding: '28px 32px 40px' }}>
        <Flex justify="space-between" align="flex-end" gap={16} wrap="wrap" style={{ marginBottom: 20 }}>
          <div>
            <Title level={3} style={{ margin: 0, letterSpacing: -0.4 }}>{title}</Title>
            {subtitle && <Text type="secondary">{subtitle}</Text>}
          </div>
          {actions && <Flex gap={8} wrap="wrap">{actions}</Flex>}
        </Flex>
        {children}
      </Content>

      <ChangePasswordModal open={passwordModalOpen} onClose={() => setPasswordModalOpen(false)} />

      <style>{`
        .surface-card { box-shadow: ${token.boxShadowTertiary}; }
        .count-chip {
          display: inline-flex; align-items: center; height: 20px; padding: 0 8px; border-radius: 999px;
          font-size: 12px; font-weight: 500; color: ${token.colorTextSecondary};
          background: ${token.colorFillSecondary};
        }
        .small-tag { margin: 0 !important; border-radius: 999px !important; font-size: 11px; line-height: 18px; padding: 0 8px; }
        /* Flag state pills and the Shared tag, used by the matrix and the details drawer. */
        .state-pill {
          margin: 0 !important; min-width: 58px; justify-content: center; display: inline-flex !important;
          align-items: center; border-radius: 999px !important; font-weight: 600; font-size: 12px;
          letter-spacing: 0.3px; transition: transform 0.12s ease, box-shadow 0.12s ease, filter 0.12s ease;
        }
        .state-pill.state-on {
          color: ${isDark ? '#4ade80' : '#0f8a43'}; background: ${isDark ? 'rgba(74, 222, 128, 0.14)' : 'rgba(18, 161, 80, 0.10)'};
        }
        .state-pill.state-off {
          color: ${isDark ? '#ff8589' : '#d1343a'}; background: ${isDark ? 'rgba(255, 99, 105, 0.14)' : 'rgba(229, 72, 77, 0.09)'};
        }
        .state-pill.state-na { color: ${token.colorTextTertiary}; }
        .shared-tag {
          color: ${isDark ? '#93a8ff' : token.colorPrimary} !important;
          background: ${isDark ? 'rgba(59, 91, 253, 0.22)' : token.colorPrimaryBg} !important;
        }
        .state-pill.clickable { cursor: pointer; }
        .state-pill.clickable:hover { transform: translateY(-1px); box-shadow: 0 2px 6px rgba(0, 0, 0, 0.12); filter: saturate(1.2); }
        .state-pill.unread { opacity: 0.5; outline: 1px dashed currentColor; outline-offset: -1px; }
        .version-chip {
          font-size: 11px; padding: 1px 6px; border-radius: 999px;
          border: 1px solid ${surfaces.border};
        }
        .app-nav { display: flex; gap: 2px; height: 56px; align-items: stretch; }
        .app-nav-item {
          display: inline-flex; align-items: center; gap: 8px; padding: 0 12px;
          background: none; border: none; cursor: pointer; font: inherit; font-size: 14px;
          color: ${token.colorTextSecondary}; position: relative; transition: color 0.15s ease;
        }
        .app-nav-item:hover { color: ${token.colorText}; }
        .app-nav-item.active { color: ${token.colorText}; font-weight: 500; }
        .app-nav-item.active::after {
          content: ''; position: absolute; left: 10px; right: 10px; bottom: -1px; height: 2px;
          border-radius: 2px; background: ${token.colorPrimary};
        }
        .app-nav-item:focus-visible { outline: 2px solid ${token.colorPrimary}; outline-offset: -4px; border-radius: 6px; }
        .user-avatar {
          display: inline-flex; align-items: center; justify-content: center; width: 26px; height: 26px;
          border-radius: 50%; font-size: 12px; font-weight: 600; color: #fff; background: ${token.colorPrimary};
        }
        .user-button { display: inline-flex !important; align-items: center; gap: 8px; padding: 0 8px !important; height: 36px !important; }
        @media (max-width: 900px) {
          .app-nav-item span:not(.ant-badge):not(.anticon) { display: none; }
          .user-name, .version-chip { display: none; }
        }
      `}</style>
    </Layout>
  );
}
