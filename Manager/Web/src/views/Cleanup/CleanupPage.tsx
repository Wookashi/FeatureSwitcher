import { useSearchParams, useNavigate } from 'react-router-dom';
import {
  Badge,
  Button,
  Card,
  ConfigProvider,
  Flex,
  Layout,
  Space,
  Switch,
  Tabs,
  Tooltip,
  Typography,
  theme as antTheme,
} from 'antd';
import {
  ArrowLeftOutlined,
  ClearOutlined,
  FlagOutlined,
  MoonOutlined,
  SunOutlined,
} from '@ant-design/icons';

import { useTheme } from '../FeatureMatrix/theme';
import { useAppVersion } from '../../version/useAppVersion';
import { PendingDeletionPanel, usePendingDeletion } from '../PendingDeletion';
import { NotInCodePanel } from './NotInCodePanel';
import { useNotInCode } from './useNotInCode';

const { Header, Content } = Layout;
const { Title, Text } = Typography;

type CleanupTab = 'not-in-code' | 'pending-deletion';

/** Admin page with the features hidden from the feature view: not in code, and pending deletion. */
export default function CleanupPage() {
  const [themeMode, toggleTheme] = useTheme();
  const navigate = useNavigate();
  const appVersion = useAppVersion();
  const isDark = themeMode === 'dark';
  const [searchParams, setSearchParams] = useSearchParams();
  const activeTab: CleanupTab = searchParams.get('tab') === 'pending-deletion' ? 'pending-deletion' : 'not-in-code';

  const notInCode = useNotInCode();
  const pendingDeletion = usePendingDeletion(true);
  const { token } = antTheme.useToken();

  const tabLabel = (label: string, count: number) => (
    <Space size={6}>
      {label}
      <Badge count={count} showZero={false} size="small" color={isDark ? '#434343' : '#bfbfbf'} />
    </Space>
  );

  return (
    <ConfigProvider
      theme={{
        algorithm: isDark ? antTheme.darkAlgorithm : antTheme.defaultAlgorithm,
        token: { colorPrimary: '#1677ff', borderRadius: 6 },
      }}
    >
      <Layout style={{ minHeight: '100vh' }}>
        <Header
          style={{
            display: 'flex',
            alignItems: 'center',
            justifyContent: 'space-between',
            padding: '16px 24px',
            background: isDark ? '#141414' : '#fff',
            borderBottom: `1px solid ${isDark ? '#303030' : '#f0f0f0'}`,
            height: 'auto',
            lineHeight: 'normal',
          }}
        >
          <Flex align="center" gap={16}>
            <Tooltip title="Back to Feature Matrix">
              <Button icon={<ArrowLeftOutlined />} onClick={() => navigate('/')} />
            </Tooltip>
            <FlagOutlined style={{ fontSize: 24, color: token.colorPrimary }} />
            <div>
              <Flex align="baseline" gap={8}>
                <Title level={4} style={{ margin: 0, marginTop: 4, lineHeight: 1.2 }}>
                  <Space><ClearOutlined /> Cleanup</Space>
                </Title>
                {appVersion && <Text type="secondary" style={{ fontSize: 11 }}>v{appVersion}</Text>}
              </Flex>
              <Text type="secondary" style={{ fontSize: 12 }}>
                Features hidden from the feature view
              </Text>
            </div>
          </Flex>
          <Space size="middle">
            <Tooltip title={isDark ? 'Switch to light mode' : 'Switch to dark mode'}>
              <Switch
                checked={isDark}
                onChange={toggleTheme}
                checkedChildren={<MoonOutlined />}
                unCheckedChildren={<SunOutlined />}
              />
            </Tooltip>
          </Space>
        </Header>

        <Content style={{ padding: '24px', background: isDark ? '#000' : '#f5f5f5' }}>
          <Card>
            <Tabs
              activeKey={activeTab}
              onChange={(key) => setSearchParams(key === 'not-in-code' ? {} : { tab: key }, { replace: true })}
              items={[
                {
                  key: 'not-in-code',
                  label: tabLabel('Not in code', notInCode.features.length),
                  children: <NotInCodePanel notInCode={notInCode} />,
                },
                {
                  key: 'pending-deletion',
                  label: tabLabel('Pending deletion', pendingDeletion.totalCount),
                  children: <PendingDeletionPanel pending={pendingDeletion} />,
                },
              ]}
            />
          </Card>
        </Content>
      </Layout>
    </ConfigProvider>
  );
}
