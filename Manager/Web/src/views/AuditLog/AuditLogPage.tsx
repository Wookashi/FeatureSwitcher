import { useCallback, useEffect, useMemo, useState } from 'react';
import { Button, Card, Flex, Pagination, Select, Table, Tag, Typography } from 'antd';
import { ReloadOutlined } from '@ant-design/icons';
import type { ColumnsType } from 'antd/es/table';

import { authFetch } from '../../auth';
import { useTheme } from '../FeatureMatrix/theme';
import { AppShell } from '../../components/AppShell';

const { Text } = Typography;

interface AuditEntry {
  id: number;
  username: string;
  action: string;
  details: string | null;
  timestamp: string;
}

const ACTION_COLORS: Record<string, string> = {
  ToggleFeature: 'blue',
  FeaturePermanentlyDeleted: 'red',
  ApplicationPermanentlyDeleted: 'volcano',
};

const PAGE_SIZE = 50;

export default function AuditLogPage() {
  const [themeMode, toggleTheme] = useTheme();

  const [entries, setEntries] = useState<AuditEntry[]>([]);
  const [actions, setActions] = useState<string[]>([]);
  const [offset, setOffset] = useState(0);
  const [isLoading, setIsLoading] = useState(false);
  const [actionFilter, setActionFilter] = useState<string | undefined>(undefined);

  const fetchPage = useCallback(async (nextOffset: number, filter: string | undefined) => {
    setIsLoading(true);
    try {
      const url = new URL('/api/audit-log', window.location.origin);
      url.searchParams.set('count', String(PAGE_SIZE));
      url.searchParams.set('offset', String(nextOffset));
      if (filter) url.searchParams.set('action', filter);
      const resp = await authFetch(url.toString().replace(window.location.origin, ''));
      if (!resp.ok) {
        throw new Error(`HTTP ${resp.status}`);
      }
      const data: AuditEntry[] = await resp.json();
      setEntries(data);
    } finally {
      setIsLoading(false);
    }
  }, []);

  const fetchActions = useCallback(async () => {
    const resp = await authFetch('/api/audit-log/actions');
    if (!resp.ok) return;
    const list: string[] = await resp.json();
    setActions(list);
  }, []);

  // Fetch the distinct-actions list once on mount; the dropdown stays stable across pagination.
  useEffect(() => {
    void fetchActions();
  }, [fetchActions]);

  // Refetch whenever offset or filter changes.
  useEffect(() => {
    void fetchPage(offset, actionFilter);
  }, [fetchPage, offset, actionFilter]);

  const handleFilterChange = (value: string | undefined) => {
    setOffset(0); // reset paging when filter changes — old offset is meaningless against new result set
    setActionFilter(value);
  };

  const columns: ColumnsType<AuditEntry> = useMemo(() => [
    {
      title: 'Timestamp',
      dataIndex: 'timestamp',
      key: 'timestamp',
      width: 200,
      render: (v: string) => <Text type="secondary" style={{ whiteSpace: 'nowrap' }}>{new Date(v).toLocaleString()}</Text>,
      sorter: (a, b) => new Date(a.timestamp).getTime() - new Date(b.timestamp).getTime(),
      defaultSortOrder: 'descend',
    },
    {
      title: 'User',
      dataIndex: 'username',
      key: 'username',
      width: 160,
      render: (v: string) => <Text strong={v !== 'system'} type={v === 'system' ? 'secondary' : undefined}>{v}</Text>,
    },
    {
      title: 'Action',
      dataIndex: 'action',
      key: 'action',
      width: 220,
      render: (v: string) => <Tag variant="filled" color={ACTION_COLORS[v] ?? 'default'} className="small-tag">{v}</Tag>,
    },
    {
      title: 'Details',
      dataIndex: 'details',
      key: 'details',
      render: (v: string | null) =>
        v ? <Text style={{ whiteSpace: 'pre-wrap' }}>{v}</Text> : <Text type="secondary">—</Text>,
    },
  ], []);

  return (
    <AppShell
      title="Audit log"
      subtitle="Every change made through the Manager, newest first."
      themeMode={themeMode}
      onToggleTheme={toggleTheme}
      actions={
        <>
          <Select
            allowClear
            placeholder="All actions"
            style={{ width: 240 }}
            value={actionFilter}
            onChange={handleFilterChange}
            options={actions.map((a) => ({ label: a, value: a }))}
          />
          <Button icon={<ReloadOutlined spin={isLoading} />} onClick={() => fetchPage(offset, actionFilter)}>
            Refresh
          </Button>
        </>
      }
    >
      <Card variant="borderless" className="surface-card" styles={{ body: { padding: 0 } }}>
        <Table<AuditEntry>
          columns={columns}
          dataSource={entries}
          rowKey="id"
          loading={isLoading}
          size="middle"
          pagination={false}
        />
      </Card>

      <Flex justify="end" style={{ marginTop: 16 }}>
        <Pagination
          current={Math.floor(offset / PAGE_SIZE) + 1}
          pageSize={PAGE_SIZE}
          showSizeChanger={false}
          // The API returns up to PAGE_SIZE per request without a total count, so we drive
          // pagination heuristically: there is a next page only when we got a full page back.
          total={offset + entries.length + (entries.length === PAGE_SIZE ? PAGE_SIZE : 0)}
          onChange={(page) => setOffset((page - 1) * PAGE_SIZE)}
        />
      </Flex>
    </AppShell>
  );
}
