import { useMemo } from 'react';
import { Alert, Button, Empty, Flex, Table, Tag, Typography } from 'antd';
import { CheckOutlined, CloseOutlined, ReloadOutlined } from '@ant-design/icons';
import type { ColumnsType } from 'antd/es/table';

import { FeatureName, formatDateTime } from '../PendingDeletion';
import type { NotInCodeFeature, useNotInCode } from './useNotInCode';

const { Text } = Typography;

const dateColumnStyle = { whiteSpace: 'nowrap' as const };

function byText<T>(get: (row: T) => string) {
  return (a: T, b: T) => get(a).localeCompare(get(b));
}

function distinctFilters(values: string[]) {
  return [...new Set(values)].sort((a, b) => a.localeCompare(b)).map((v) => ({ text: v, value: v }));
}

interface NotInCodePanelProps {
  notInCode: ReturnType<typeof useNotInCode>;
}

/** Read-only list of features hidden because their application registered without them (ADR 0011). */
export function NotInCodePanel({ notInCode }: NotInCodePanelProps) {
  const { features, unsupportedNodes, problems, error, isLoading, refresh } = notInCode;

  const columns: ColumnsType<NotInCodeFeature> = useMemo(() => [
    {
      title: 'Node', dataIndex: 'nodeName', key: 'node',
      sorter: byText((r) => r.nodeName),
      filters: distinctFilters(features.map((f) => f.nodeName)),
      onFilter: (value, r) => r.nodeName === value,
    },
    {
      title: 'Application', dataIndex: 'applicationName', key: 'app',
      sorter: byText((r) => r.applicationName),
      filters: distinctFilters(features.map((f) => f.applicationName)),
      onFilter: (value, r) => r.applicationName === value,
    },
    {
      title: 'Feature', dataIndex: 'featureName', key: 'feature',
      sorter: byText((r) => r.featureName),
      render: (text: string) => <FeatureName name={text} />,
    },
    {
      title: 'State', key: 'state', align: 'center',
      render: (_, r) => (
        <Tag color={r.state ? 'success' : 'error'} icon={r.state ? <CheckOutlined /> : <CloseOutlined />}
          style={{ margin: 0, borderRadius: 6, fontWeight: 500 }}>
          {r.state ? 'ON' : 'OFF'}
        </Tag>
      ),
    },
    {
      title: 'Not in code since', key: 'since', onCell: () => ({ style: dateColumnStyle }),
      sorter: byText((r) => r.notInCodeSince),
      defaultSortOrder: 'descend',
      render: (_, r) => formatDateTime(r.notInCodeSince),
    },
    {
      title: 'Last read', key: 'lastRead', onCell: () => ({ style: dateColumnStyle }),
      render: (_, r) => r.lastReadAt
        ? new Date(r.lastReadAt).toLocaleDateString()
        : <Text type="secondary">No reads recorded</Text>,
    },
  ], [features]);

  return (
    <>
      <Flex justify="space-between" align="center" style={{ marginBottom: 12 }}>
        <Button icon={<ReloadOutlined spin={isLoading} />} onClick={refresh}>
          Refresh
        </Button>
      </Flex>

      {error && <Alert type="error" showIcon style={{ marginBottom: 12 }} message={error} />}
      {problems.map((p) => (
        <Alert key={p.nodeName} type="warning" showIcon style={{ marginBottom: 12 }}
          message={`${p.nodeName}: the list could not be read`} description={p.message} />
      ))}
      {unsupportedNodes.length > 0 && (
        <Alert type="info" showIcon style={{ marginBottom: 12 }}
          message={`${unsupportedNodes.join(', ')} ${unsupportedNodes.length === 1 ? 'does' : 'do'} not report features that are no longer in the code`}
          description="This needs Node 1.4.0 or later." />
      )}

      <Text type="secondary" style={{ display: 'block', marginBottom: 12 }}>
        The application registered without these features, so they are hidden from the feature view and their state
        is fixed. Nothing is deleted: an instance that still reads a feature, or a registration with it (for example
        after a downgrade), shows it again. A feature not used for the node's stale period (30 days by default) moves
        to Pending deletion.
      </Text>

      {!isLoading && features.length === 0 ? (
        <Empty image={Empty.PRESENTED_IMAGE_SIMPLE} description="No features removed from code" />
      ) : (
        <Table<NotInCodeFeature>
          size="small"
          columns={columns}
          dataSource={features}
          loading={isLoading}
          rowKey={(r) => `${r.nodeId}::${r.applicationName}::${r.featureName}`}
          pagination={{ pageSize: 50, hideOnSinglePage: true }}
        />
      )}
    </>
  );
}
