import { useSearchParams } from 'react-router-dom';
import { Card, Space, Tabs } from 'antd';

import { useTheme } from '../FeatureMatrix/theme';
import { AppShell } from '../../components/AppShell';
import { PendingDeletionPanel, usePendingDeletion } from '../PendingDeletion';
import { NotInCodePanel } from './NotInCodePanel';
import { useNotInCode } from './useNotInCode';

type CleanupTab = 'not-in-code' | 'pending-deletion';

/** Admin page with the features hidden from the feature view: not in code, and pending deletion. */
export default function CleanupPage() {
  const [themeMode, toggleTheme] = useTheme();
  const [searchParams, setSearchParams] = useSearchParams();
  const activeTab: CleanupTab = searchParams.get('tab') === 'pending-deletion' ? 'pending-deletion' : 'not-in-code';

  const notInCode = useNotInCode();
  const pendingDeletion = usePendingDeletion(true);
  const tabLabel = (label: string, count: number) => (
    <Space size={6}>
      {label}
      {count > 0 && <span className="count-chip">{count}</span>}
    </Space>
  );

  return (
    <AppShell
      title="Cleanup"
      subtitle="Features hidden from the feature view: removed from the code, or unused long enough to delete."
      themeMode={themeMode}
      onToggleTheme={toggleTheme}
      cleanupCount={pendingDeletion.totalCount}
    >
      <Card variant="borderless" className="surface-card">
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
    </AppShell>
  );
}
