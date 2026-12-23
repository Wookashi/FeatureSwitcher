import { Fragment, useCallback, useEffect, useMemo, useState } from 'react';
import {
  Alert,
  Button,
  Collapse,
  Empty,
  Flex,
  Modal,
  Space,
  Spin,
  Table,
  Tag,
  Typography,
  notification,
} from 'antd';
import {
  AppstoreOutlined,
  CloudServerOutlined,
  DeleteOutlined,
  FlagOutlined,
  ReloadOutlined,
} from '@ant-design/icons';
import type {
  PendingApplicationItem,
  PendingFeatureItem,
} from './types';
import type { usePendingDeletion } from './usePendingDeletion';

const { Text, Title } = Typography;

type PendingState = ReturnType<typeof usePendingDeletion>;

interface PendingDeletionPanelProps {
  pending: PendingState;
}

interface NodeGroup {
  nodeId: number;
  nodeName: string;
  features: PendingFeatureItem[];
  applications: PendingApplicationItem[];
}

export function formatDateTime(value: string): string {
  const d = new Date(value);
  if (Number.isNaN(d.getTime())) return value;
  return d.toLocaleString();
}

// Long feature names (e.g. NewParallelCommissionCalculationWithOldCommissionTable)
// must not wrap mid-word. <wbr> at camelCase and separator boundaries lets the
// browser break only between words; copying the text is unaffected.
export function FeatureName({ name }: { name: string }) {
  const parts = name.split(/(?<=[a-z0-9])(?=[A-Z])|(?<=[._-])/);
  return (
    <Text code className="feature-name-wrap">
      {parts.map((part, i) => (
        <Fragment key={i}>
          {i > 0 && <wbr />}
          {part}
        </Fragment>
      ))}
    </Text>
  );
}

// Dates stay on one line, so "6:34:28 AM" never splits into two rows.
const dateColumnStyle = { whiteSpace: 'nowrap' as const };

function featureKey(f: PendingFeatureItem): string {
  return `${f.applicationName}::${f.featureName}`;
}

export function PendingDeletionPanel({ pending }: PendingDeletionPanelProps) {
  const { features, applications, totalCount, isLoading, error, refresh, deleteBatch } = pending;

  const [selectedFeatureKeys, setSelectedFeatureKeys] = useState<Record<number, React.Key[]>>({});
  const [selectedApplicationKeys, setSelectedApplicationKeys] = useState<Record<number, React.Key[]>>({});
  const [isDeleting, setIsDeleting] = useState(false);

  // Refresh once when the panel is shown; the hook itself only polls hourly.
  useEffect(() => {
    void refresh();
  }, [refresh]);

  const grouped: NodeGroup[] = useMemo(() => {
    const map = new Map<number, NodeGroup>();
    for (const f of features) {
      if (!map.has(f.nodeId)) {
        map.set(f.nodeId, { nodeId: f.nodeId, nodeName: f.nodeName, features: [], applications: [] });
      }
      map.get(f.nodeId)!.features.push(f);
    }
    for (const a of applications) {
      if (!map.has(a.nodeId)) {
        map.set(a.nodeId, { nodeId: a.nodeId, nodeName: a.nodeName, features: [], applications: [] });
      }
      map.get(a.nodeId)!.applications.push(a);
    }
    return Array.from(map.values()).sort((x, y) => x.nodeName.localeCompare(y.nodeName));
  }, [features, applications]);

  const [modal, modalContextHolder] = Modal.useModal();

  const selectedApplications = useMemo(() => {
    return applications.filter((a) =>
      (selectedApplicationKeys[a.nodeId] ?? []).includes(a.applicationName));
  }, [applications, selectedApplicationKeys]);

  // Deleting an application deletes its features too, so they are shown selected (and locked) with it.
  const isDeletedWithApplication = useCallback(
    (f: PendingFeatureItem) => selectedApplications.some(
      (a) => a.nodeId === f.nodeId && a.applicationName === f.applicationName),
    [selectedApplications]);

  const featuresOfSelectedApplications = useMemo(
    () => features.filter(isDeletedWithApplication), [features, isDeletedWithApplication]);

  // Features selected on their own; those of a selected application are deleted with it.
  const separateFeatures = useMemo(() => {
    return features.filter((f) => !isDeletedWithApplication(f)
      && (selectedFeatureKeys[f.nodeId] ?? []).includes(featureKey(f)));
  }, [features, selectedFeatureKeys, isDeletedWithApplication]);

  const selectedCount = selectedApplications.length + featuresOfSelectedApplications.length + separateFeatures.length;

  const handleConfirmDelete = async () => {
    setIsDeleting(true);
    try {
      const summary = await deleteBatch(separateFeatures, selectedApplications);
      const restoredCount = summary.failures.filter((f) => f.reason === 'restored').length;
      const errorCount = summary.failures.filter((f) => f.reason !== 'restored').length;

      // An application counts with the features deleted with it.
      const failedApplications = new Set(summary.failures.filter((f) => !f.featureName).map((f) => `${f.nodeName}::${f.applicationName}`));
      const deletedWithApplications = featuresOfSelectedApplications
        .filter((f) => !failedApplications.has(`${f.nodeName}::${f.applicationName}`)).length;
      const deletedCount = summary.successCount + deletedWithApplications;
      if (deletedCount > 0) {
        notification.success({
          message: `Deleted ${deletedCount} item${deletedCount === 1 ? '' : 's'}`,
        });
      }
      if (restoredCount > 0) {
        notification.info({
          message: `${restoredCount} item${restoredCount === 1 ? ' was' : 's were'} restored`,
          description: 'These items were used between view and confirmation, so they were skipped.',
        });
      }
      if (errorCount > 0) {
        notification.error({
          message: `${errorCount} deletion${errorCount === 1 ? '' : 's'} failed`,
          description: summary.failures
            .filter((f) => f.reason !== 'restored')
            .slice(0, 3)
            .map((f) => `${f.applicationName}${f.featureName ? `/${f.featureName}` : ''}: ${f.message ?? f.reason}`)
            .join('\n'),
        });
      }

      setSelectedFeatureKeys({});
      setSelectedApplicationKeys({});
    } finally {
      setIsDeleting(false);
    }
  };

  const confirmDelete = () => {
    modal.confirm({
      centered: true,
      width: 560,
      title: `Permanently delete ${selectedCount} item${selectedCount === 1 ? '' : 's'}?`,
      content: (
        <div style={{ maxHeight: '50vh', overflowY: 'auto' }}>
          {selectedApplications.map((a) => {
            const own = features.filter((f) => f.nodeId === a.nodeId && f.applicationName === a.applicationName);
            return (
              <div key={`app-${a.nodeId}-${a.applicationName}`} style={{ marginBottom: 8 }}>
                <Text strong><AppstoreOutlined /> {a.applicationName}</Text>
                <Text type="secondary"> on {a.nodeName}</Text>
                {own.length > 0 && (
                  <div style={{ marginLeft: 20 }}>
                    <Text type="warning">
                      Also deletes its {own.length} feature{own.length === 1 ? '' : 's'}:
                    </Text>{' '}
                    <Text>{own.map((f) => f.featureName).join(', ')}</Text>
                  </div>
                )}
              </div>
            );
          })}
          {separateFeatures.map((f) => (
            <div key={`feature-${f.nodeId}-${featureKey(f)}`} style={{ marginBottom: 4 }}>
              <Text><FlagOutlined /> {f.applicationName} / {f.featureName}</Text>
              <Text type="secondary"> on {f.nodeName}</Text>
            </div>
          ))}
          <Text type="secondary" style={{ display: 'block', marginTop: 8 }}>
            This cannot be undone. All usage history will be removed. A flag still used by another application is kept
            for that application.
          </Text>
        </div>
      ),
      okText: 'Delete',
      okButtonProps: { danger: true },
      cancelText: 'Cancel',
      onOk: handleConfirmDelete,
    });
  };

  return (
    <>
      <Flex justify="space-between" align="center" style={{ marginBottom: 12 }}>
        <Space>
          <Button icon={<ReloadOutlined spin={isLoading} />} onClick={refresh}>
            Refresh
          </Button>
          <Text type="secondary">{selectedCount} selected</Text>
        </Space>
        <Button
          type="primary"
          danger
          icon={<DeleteOutlined />}
          disabled={selectedCount === 0}
          loading={isDeleting}
          onClick={confirmDelete}
        >
          Delete {selectedCount > 0 ? `(${selectedCount})` : ''}
        </Button>
      </Flex>
      {modalContextHolder}

      {error && (
        <Alert type="error" showIcon style={{ marginBottom: 12 }} message={error} />
      )}

      <Text type="secondary" style={{ display: 'block', marginBottom: 12 }}>
        These application-feature links and applications have not been registered or read for the node's stale period
        (30 days by default). Reading a feature again from its application, or registering it, restores it automatically.
      </Text>

      {isLoading && totalCount === 0 ? (
        <Flex justify="center" align="center" style={{ padding: 48 }}>
          <Spin />
        </Flex>
      ) : totalCount === 0 ? (
        <Empty
          image={Empty.PRESENTED_IMAGE_SIMPLE}
          description="Nothing pending deletion"
        />
      ) : (
        <Collapse
          defaultActiveKey={grouped.map((g) => `node-${g.nodeId}`)}
          items={grouped.map((g) => ({
            key: `node-${g.nodeId}`,
            label: (
              <Space>
                <CloudServerOutlined />
                <Text strong>{g.nodeName}</Text>
                <Tag>{g.features.length + g.applications.length}</Tag>
              </Space>
            ),
            children: (
              <Space direction="vertical" size="middle" style={{ width: '100%' }}>
                {g.applications.length > 0 && (
                  <div>
                    <Title level={5} style={{ marginTop: 0 }}>
                      <Space><AppstoreOutlined /> Applications</Space>
                    </Title>
                    <Table<PendingApplicationItem>
                      size="small"
                      dataSource={g.applications}
                      rowKey={(r) => r.applicationName}
                      pagination={false}
                      rowSelection={{
                        selectedRowKeys: selectedApplicationKeys[g.nodeId] ?? [],
                        onChange: (keys) =>
                          setSelectedApplicationKeys((prev) => ({ ...prev, [g.nodeId]: keys })),
                      }}
                      columns={[
                        { title: 'Application', dataIndex: 'applicationName', key: 'app' },
                        { title: 'Last Used', key: 'lastUsed', onCell: () => ({ style: dateColumnStyle }),
                          render: (_, r) => formatDateTime(r.lastUsedAt) },
                        { title: 'Pending Since', key: 'since', onCell: () => ({ style: dateColumnStyle }),
                          render: (_, r) => formatDateTime(r.pendingDeletionSince) },
                      ]}
                    />
                  </div>
                )}
                {g.features.length > 0 && (
                  <div>
                    <Title level={5} style={{ marginTop: 0 }}>
                      <Space><FlagOutlined /> Application features</Space>
                    </Title>
                    <Table<PendingFeatureItem>
                      size="small"
                      dataSource={g.features}
                      rowKey={featureKey}
                      pagination={false}
                      rowSelection={{
                        selectedRowKeys: [
                          ...(selectedFeatureKeys[g.nodeId] ?? []),
                          ...g.features.filter(isDeletedWithApplication).map(featureKey),
                        ],
                        // Keys of features deleted with their application are shown, not stored: they
                        // clear themselves when the application is unselected.
                        onChange: (keys) =>
                          setSelectedFeatureKeys((prev) => ({
                            ...prev,
                            [g.nodeId]: keys.filter((k) => !g.features.some(
                              (f) => featureKey(f) === k && isDeletedWithApplication(f))),
                          })),
                        getCheckboxProps: (r) => ({
                          disabled: isDeletedWithApplication(r),
                          title: isDeletedWithApplication(r)
                            ? `Deleted with application ${r.applicationName}`
                            : undefined,
                        }),
                      }}
                      columns={[
                        { title: 'Application', dataIndex: 'applicationName', key: 'app' },
                        { title: 'Feature', dataIndex: 'featureName', key: 'feature',
                          render: (text: string) => <FeatureName name={text} /> },
                        { title: 'Last Used', key: 'lastUsed', onCell: () => ({ style: dateColumnStyle }),
                          render: (_, r) => formatDateTime(r.lastUsedAt) },
                        { title: 'Pending Since', key: 'since', onCell: () => ({ style: dateColumnStyle }),
                          render: (_, r) => formatDateTime(r.pendingDeletionSince) },
                      ]}
                    />
                  </div>
                )}
              </Space>
            ),
          }))}
        />
      )}
    </>
  );
}
