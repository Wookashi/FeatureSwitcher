import { useMemo, useState } from 'react';
import { useNavigate } from 'react-router-dom';
import {
  Badge,
  ConfigProvider,
  Layout,
  Table,
  Tag,
  Input,
  Button,
  Switch,
  Space,
  Tooltip,
  Alert,
  Spin,
  Typography,
  Card,
  Row,
  Col,
  Statistic,
  Divider,
  Flex,
  Modal,
  Popconfirm,
  Dropdown,
  Popover,
  Checkbox,
  theme as antTheme,
} from 'antd';
import {
  CheckOutlined,
  CloseOutlined,
  QuestionOutlined,
  ReloadOutlined,
  SunOutlined,
  MoonOutlined,
  LoadingOutlined,
  AppstoreOutlined,
  FlagOutlined,
  CloudServerOutlined,
  SearchOutlined,
  FilterOutlined,
  DisconnectOutlined,
  LockOutlined,
  UnlockOutlined,
  LogoutOutlined,
  TeamOutlined,
  KeyOutlined,
  DeleteOutlined,
  ExclamationCircleOutlined,
  AuditOutlined,
  LeftOutlined,
  RightOutlined,
  FileUnknownOutlined,
  EyeOutlined,
  EyeInvisibleOutlined,
} from '@ant-design/icons';
import type { ColumnsType } from 'antd/es/table';

import { makeApplicationRowKey, useFeatureMatrix } from './useFeatureMatrix';
import { useTheme } from './theme';
import { useColumnOrder } from './useColumnOrder';
import { useHiddenNodes } from './useHiddenNodes';
import { removeToken, useAuth } from '../../auth';
import { ChangePasswordModal } from '../UserManagement';
import { PendingDeletionModal, usePendingDeletion } from '../PendingDeletion';
import { useAppVersion } from '../../version/useAppVersion';
import type { FeatureMatrixRow, CellState, NodeDto, NodeStateDto } from './types';
import { FeatureDetailsDrawer, type FeatureDetailsTarget } from './FeatureDetailsDrawer';
import {
  describeReads,
  formatRelativeTime,
  isUnreadOnAnyNode,
  readStatus,
  rowDetails,
  lacksDescription,
  sameStateEverywhere,
} from './featureInsights';
import { useUiSettings } from './useUiSettings';

const { Header, Content } = Layout;
const { Title, Text } = Typography;

// Horizontal space taken in a feature row before its name: the table's tree indent, the placeholder
// for the expand icon (16 px icon + the 8 px margin set in the page styles) and the name's own margin.
// The name box may use the rest of the column, so a long name wraps inside it.
const TREE_INDENT_PX = 24;
const EXPAND_ICON_SPACE_PX = 16 + 8;
const FEATURE_NAME_MARGIN_PX = 8;
const FEATURE_NAME_OFFSET_PX = TREE_INDENT_PX + EXPAND_ICON_SPACE_PX + FEATURE_NAME_MARGIN_PX;

// Tree data structure for the table
interface TreeRow {
  key: string;
  name: string;
  isApplication: boolean;
  application: string;
  feature: string;
  cells: Record<string, CellState>;
  children?: TreeRow[];
}

interface SharedFeatureInfo {
  apps: string[];
  nodes: string[];
}

interface CellRendererProps {
  state: CellState | undefined;
  onClick?: () => void;
  warnAfterDays: number | null;
}


function CellRenderer({ state, onClick, warnAfterDays }: CellRendererProps) {
  if (!state || state.kind === 'loading') {
    return (
      <Flex justify="center" align="center" style={{ minHeight: 32 }}>
        <Spin size="small" indicator={<LoadingOutlined spin />} />
      </Flex>
    );
  }

  if (state.kind === 'unknown') {
    return (
      <Flex justify="center">
        <Tooltip title={state.reason || 'Unknown state'}>
          <Tag
            color="default"
            icon={<QuestionOutlined />}
            style={{ margin: 0, borderRadius: 6 }}
          >
            N/A
          </Tag>
        </Tooltip>
      </Flex>
    );
  }

  const isEnabled = state.value;
  const action = onClick ? (isEnabled ? 'Click to disable' : 'Click to enable') : 'View only';
  const status = readStatus(state, warnAfterDays);
  const reads = describeReads(state, warnAfterDays);
  const tooltip = (
    <div style={{ minWidth: 180 }}>
      <div>{action}</div>
      {reads ? (
        <div style={{ marginTop: 4, opacity: 0.85 }}>{reads}</div>
      ) : state.lastUsedAt && (
        // Older nodes don't report reads; fall back to the last registration or read.
        <div style={{ marginTop: 4, opacity: 0.85 }}>
          Last used: {formatRelativeTime(state.lastUsedAt)}
        </div>
      )}
      {typeof state.usesLast7Days === 'number' && (
        <div style={{ opacity: 0.85 }}>
          Reads (7d): {state.usesLast7Days.toLocaleString()}
        </div>
      )}
      {status === 'unread' && (
        <div style={{ marginTop: 6, opacity: 0.85, maxWidth: 240 }}>
          The application registers this flag, but no code has read it for {warnAfterDays} days. It may be safe to remove.
        </div>
      )}
    </div>
  );

  return (
    <Flex justify="center">
      <Tooltip title={tooltip}>
        <Tag
          color={isEnabled ? 'success' : 'error'}
          icon={isEnabled ? <CheckOutlined /> : <CloseOutlined />}
          onClick={onClick}
          style={{
            margin: 0,
            cursor: onClick ? 'pointer' : 'default',
            borderRadius: 6,
            fontWeight: 500,
            transition: 'all 0.2s ease',
            ...(status === 'unread' ? { opacity: 0.45, borderStyle: 'dashed' } : {}),
          }}
        >
          {isEnabled ? 'ON' : 'OFF'}
        </Tag>
      </Tooltip>
    </Flex>
  );
}

const NO_DESCRIPTION_HINT =
  'No description: what the flag does and what happens when it is off is not explained. Ask the developers of this application to add one: it can have several paragraphs and bullet lists, plus links such as a ticket, documentation or a runbook.';

// 'unread' and 'uniform' are the cleanup candidates: features not read for the warning period, and
// features with the same state on every node (fully rolled out or abandoned).
// 'undescribed' lists features without a description on any node.
type DiffMode = 'off' | 'value' | 'all' | 'unread' | 'uniform' | 'undescribed';

function hasDifferences(row: FeatureMatrixRow, nodeNames: string[], mode: DiffMode): boolean {
  // Each comparable cell is reduced to a state token. In 'value' mode only
  // on/off cells count (N/A is ignored). In 'all' mode N/A becomes its own
  // state, so a feature that is present on some nodes but missing on others
  // counts as a difference too. A node renders "N/A" both for an explicit
  // `unknown` cell and for a missing cell entry (see the column render), so
  // both must map to the same 'na' token here to mirror what the user sees.
  const states: string[] = [];
  for (const nodeName of nodeNames) {
    const cell = row.cells[nodeName];
    if (cell?.kind === 'value') {
      states.push(cell.value ? 'on' : 'off');
    } else if (cell?.kind === 'loading') {
      // Still loading — don't let a transient state register as a difference.
      continue;
    } else if (mode === 'all') {
      // `unknown` cell or no cell at all → rendered as N/A.
      states.push('na');
    }
  }
  if (states.length < 2) return false;
  return states.some((s) => s !== states[0]);
}

/**
 * Why a node accepts Manager requests without the Manager's signature, or null when it requires the
 * signature (or its state is not known yet). Only a node that answered its health check is judged.
 */
function unsignedNodeReason(state: NodeStateDto | undefined): 'setting' | 'oldVersion' | null {
  if (!state?.version || state.managerSignatureRequired === true) {
    return null;
  }
  return state.managerSignatureRequired === false ? 'setting' : 'oldVersion';
}

function unsignedNodeHint(state: NodeStateDto | undefined): string | null {
  switch (unsignedNodeReason(state)) {
    case 'setting':
      return 'Unsigned: ManagerSettings__AllowUnsignedRequestsUntilManagerSigns is on for this node, so anyone who can reach it can change its flags. Turn it off once the Manager is upgraded.';
    case 'oldVersion':
      return 'Unsigned: this node version does not check that requests come from this Manager, so anyone who can reach it can change its flags. Upgrade the node.';
    default:
      return null;
  }
}

export default function FeatureMatrixPage() {
  const [themeMode, toggleTheme] = useTheme();
  const navigate = useNavigate();
  const { isAdmin } = useAuth();
  const appVersion = useAppVersion();
  const { nodes, rows, errors, unreachableNodes, nodeStates, isLoadingNodes, isLoading, refresh, toggleFeatureState, deleteNode } = useFeatureMatrix();
  const { unreadWarningAfterDays } = useUiSettings();

  const [searchText, setSearchText] = useState('');
  const [diffMode, setDiffMode] = useState<DiffMode>('off');
  const [passwordModalOpen, setPasswordModalOpen] = useState(false);
  const [pendingDeletionOpen, setPendingDeletionOpen] = useState(false);
  const [detailsTarget, setDetailsTarget] = useState<FeatureDetailsTarget | null>(null);
  const pendingDeletion = usePendingDeletion(isAdmin);

  const { token } = antTheme.useToken();

  const nodeNames = useMemo(() => nodes.map((n) => n.name), [nodes]);
  const { hidden: hiddenNodes, isHidden, setHidden, showAll: showAllNodes } = useHiddenNodes(nodeNames);
  const { orderedNames, moveLeft, moveRight, canMoveLeft, canMoveRight } = useColumnOrder(nodeNames, isHidden);
  // Hidden nodes are left out of the table and of every comparison; the unsigned-node warning and the
  // details drawer still cover all nodes.
  const visibleNames = useMemo(() => orderedNames.filter((n) => !hiddenNodes.has(n)), [orderedNames, hiddenNodes]);

  const orderedNodes = useMemo(() => {
    const byName = new Map(nodes.map((n) => [n.name, n]));
    return orderedNames
      .map((name) => byName.get(name))
      .filter((n): n is NodeDto => Boolean(n));
  }, [nodes, orderedNames]);

  const unsignedNodes = useMemo(
    () =>
      orderedNodes.flatMap((node) => {
        const reason = unsignedNodeReason(nodeStates.get(node.name));
        return reason ? [{ name: node.name, reason }] : [];
      }),
    [orderedNodes, nodeStates]
  );

  const stats = useMemo(() => {
    const applications = new Set(rows.map((r) => r.application));
    const sharedFeatures = new Set<string>();
    const appsByFeatureAndNode = new Map<string, Map<string, Set<string>>>();

    rows.forEach((row) => {
      Object.entries(row.cells).forEach(([nodeName, cell]) => {
        if (cell?.kind === 'value') {
          if (!appsByFeatureAndNode.has(row.feature)) {
            appsByFeatureAndNode.set(row.feature, new Map());
          }
          const nodeApps = appsByFeatureAndNode.get(row.feature)!;
          if (!nodeApps.has(nodeName)) {
            nodeApps.set(nodeName, new Set());
          }
          nodeApps.get(nodeName)!.add(row.application);
        }
      });
    });

    appsByFeatureAndNode.forEach((nodeApps, feature) => {
      if (Array.from(nodeApps.values()).some((apps) => apps.size > 1)) {
        sharedFeatures.add(feature);
      }
    });

    return {
      nodes: nodes.length,
      applications: applications.size,
      features: rows.length,
      shared: sharedFeatures.size,
    };
  }, [nodes, rows]);

  const sharedFeatureInfo = useMemo(() => {
    const byFeature = new Map<string, Map<string, Set<string>>>();

    rows.forEach((row) => {
      Object.entries(row.cells).forEach(([nodeName, cell]) => {
        if (cell?.kind !== 'value') {
          return;
        }

        if (!byFeature.has(row.feature)) {
          byFeature.set(row.feature, new Map());
        }
        const nodeApps = byFeature.get(row.feature)!;
        if (!nodeApps.has(nodeName)) {
          nodeApps.set(nodeName, new Set());
        }
        nodeApps.get(nodeName)!.add(row.application);
      });
    });

    const result = new Map<string, SharedFeatureInfo>();
    byFeature.forEach((nodeApps, feature) => {
      const sharedNodes = Array.from(nodeApps.entries())
        .filter(([, apps]) => apps.size > 1);

      if (sharedNodes.length === 0) {
        return;
      }

      const apps = new Set<string>();
      sharedNodes.forEach(([, nodeAppSet]) => {
        nodeAppSet.forEach((app) => apps.add(app));
      });

      result.set(feature, {
        apps: Array.from(apps).sort((a, b) => a.localeCompare(b)),
        nodes: sharedNodes.map(([nodeName]) => nodeName).sort((a, b) => a.localeCompare(b)),
      });
    });

    return result;
  }, [rows]);

  const filteredRows = useMemo(() => {
    // A feature registered only on hidden nodes has nothing to show.
    let result = rows.filter(
      (row) => hiddenNodes.size === 0 || visibleNames.some((n) => row.cells[n] !== undefined)
    );

    if (searchText) {
      const lower = searchText.toLowerCase();
      result = result.filter(
        (row) =>
          row.application.toLowerCase().includes(lower) ||
          row.feature.toLowerCase().includes(lower)
      );
    }

    if (diffMode === 'unread') {
      result = result.filter((row) => isUnreadOnAnyNode(row, visibleNames, unreadWarningAfterDays));
    } else if (diffMode === 'uniform') {
      result = result.filter((row) => sameStateEverywhere(row, visibleNames) !== null);
    } else if (diffMode === 'undescribed') {
      result = result.filter((row) => lacksDescription(row, visibleNames));
    } else if (diffMode !== 'off') {
      result = result.filter((row) => hasDifferences(row, visibleNames, diffMode));
    }

    return result;
  }, [rows, searchText, diffMode, visibleNames, hiddenNodes, unreadWarningAfterDays]);

  // Convert flat rows to tree structure grouped by application
  const treeData = useMemo(() => {
    const appMap = new Map<string, TreeRow>();

    filteredRows.forEach((row) => {
      if (!appMap.has(row.application)) {
        appMap.set(row.application, {
          key: makeApplicationRowKey(row.application),
          name: row.application,
          isApplication: true,
          application: row.application,
          feature: '',
          cells: {},
          children: [],
        });
      }

      const appRow = appMap.get(row.application)!;
      appRow.children!.push({
        key: row.key,
        name: row.feature,
        isApplication: false,
        application: row.application,
        feature: row.feature,
        cells: row.cells,
      });
    });

    return Array.from(appMap.values()).sort((a, b) => a.name.localeCompare(b.name));
  }, [filteredRows]);

  const columns: ColumnsType<TreeRow> = useMemo(() => {
    const nodeMap = new Map<string, NodeDto>(nodes.map((n) => [n.name, n]));

    const baseColumns: ColumnsType<TreeRow> = [
      {
        title: (
          <Space>
            <AppstoreOutlined />
            <span>Application / Feature</span>
          </Space>
        ),
        dataIndex: 'name',
        key: 'name',
        fixed: 'left',
        width: 280,
        render: (text: string, record: TreeRow) => {
          if (record.isApplication) {
            return (
              <Space>
                <AppstoreOutlined style={{ color: '#722ed1' }} />
                <Text strong>{text}</Text>
                <Tag color="purple" style={{ borderRadius: 10, marginLeft: 4 }}>
                  {record.children?.length || 0}
                </Tag>
              </Space>
            );
          }
          const details = rowDetails(record, orderedNames);
          return (
            <Space size={6} className="feature-name-cell" style={{ marginLeft: FEATURE_NAME_MARGIN_PX }}>
              <Tooltip title={details?.description ? details.description.split('\n')[0] : 'Show details'}>
                <span
                  className="feature-name-link"
                  onClick={() => setDetailsTarget({ application: record.application, feature: record.feature })}
                >
                  <Text code style={{ fontSize: 13 }}>{text}</Text>
                </span>
              </Tooltip>
              {lacksDescription(record, orderedNames) && (
                <Tooltip title={NO_DESCRIPTION_HINT}>
                  <Text type="secondary"><FileUnknownOutlined aria-label="No description" /></Text>
                </Tooltip>
              )}
              {sharedFeatureInfo.has(record.feature) && (
                <Tooltip
                  title={`Shared by ${sharedFeatureInfo.get(record.feature)!.apps.join(', ')}`}
                >
                  <Tag color="blue" style={{ borderRadius: 6, margin: 0 }}>
                    Shared
                  </Tag>
                </Tooltip>
              )}
            </Space>
          );
        },
      },
    ];

    const nodeColumns: ColumnsType<TreeRow> = orderedNodes.filter((node) => !hiddenNodes.has(node.name)).map((node) => ({
      title: (() => {
        const problem = unreachableNodes.get(node.name);
        const state = nodeStates.get(node.name);
        const tooltipContent = (
          <div>
            <div>Address: {nodeMap.get(node.name)?.address}</div>
            {state?.version && <div>Version: v{state.version}</div>}
            {state?.status && <div>Status: {state.status}</div>}
            {problem && (
              <div>{problem.signatureRejected ? 'Signature rejected' : 'Unreachable'}: {problem.message}</div>
            )}
          </div>
        );
        const nodeLabel = problem ? (
          <Tooltip title={tooltipContent}>
            <Space size={4}>
              {problem.signatureRejected
                ? <LockOutlined style={{ color: '#ff4d4f' }} />
                : <DisconnectOutlined style={{ color: '#ff4d4f' }} />}
              <span style={{ color: '#ff4d4f' }}>{node.name}</span>
            </Space>
          </Tooltip>
        ) : (
          <Space size={4}>
            <Tooltip title={tooltipContent}>
              <Space size={4}>
                <CloudServerOutlined />
                <span>{node.name}</span>
              </Space>
            </Tooltip>
            {unsignedNodeHint(state) && (
              <Tooltip title={unsignedNodeHint(state)}>
                <UnlockOutlined style={{ color: '#faad14' }} aria-label="Unsigned node" />
              </Tooltip>
            )}
          </Space>
        );
        const leftCanMove = canMoveLeft(node.name);
        const rightCanMove = canMoveRight(node.name);
        const reorderButtons = (
          <Space size={0}>
            <Tooltip title="Move column left">
              <Button
                type="text"
                size="small"
                disabled={!leftCanMove}
                icon={<LeftOutlined />}
                onClick={(e) => {
                  e.stopPropagation();
                  moveLeft(node.name);
                }}
              />
            </Tooltip>
            <Tooltip title="Move column right">
              <Button
                type="text"
                size="small"
                disabled={!rightCanMove}
                icon={<RightOutlined />}
                onClick={(e) => {
                  e.stopPropagation();
                  moveRight(node.name);
                }}
              />
            </Tooltip>
            <Tooltip title={visibleNames.length > 1 ? 'Hide this node from the table and comparisons' : 'The last visible node cannot be hidden'}>
              <Button
                type="text"
                size="small"
                disabled={visibleNames.length <= 1}
                icon={<EyeInvisibleOutlined />}
                aria-label={`Hide ${node.name}`}
                onClick={(e) => {
                  e.stopPropagation();
                  setHidden(node.name, true);
                }}
              />
            </Tooltip>
          </Space>
        );
        return (
          <Flex align="center" justify="space-between" gap={4}>
            {reorderButtons}
            {nodeLabel}
            {isAdmin ? (
              <Popconfirm
                title={`Delete node "${node.name}"?`}
                description="This will permanently remove the node and all its access records."
                onConfirm={() => deleteNode(node.id)}
                okText="Delete"
                okButtonProps={{ danger: true }}
                cancelText="Cancel"
              >
                <Tooltip title="Delete node">
                  <Button
                    type="text"
                    size="small"
                    danger
                    icon={<DeleteOutlined />}
                    onClick={(e) => e.stopPropagation()}
                  />
                </Tooltip>
              </Popconfirm>
            ) : (
              <span style={{ width: 24 }} />
            )}
          </Flex>
        );
      })(),
      key: node.name,
      width: 180,
      align: 'center' as const,
      render: (_: unknown, record: TreeRow) => {
        if (record.isApplication) {
          return null; // No state shown for application rows
        }
        const cellState = record.cells[node.name];
        // If no cell state and loading is done, show N/A
        if (!cellState && !isLoading) {
          const problem = unreachableNodes.get(node.name);
          const reason = !problem
            ? 'Feature not present on this node'
            : problem.signatureRejected
              ? problem.message
              : `Node unreachable: ${problem.message}`;
          return <CellRenderer state={{ kind: 'unknown', reason }} warnAfterDays={unreadWarningAfterDays} />;
        }
        const canToggleNode = isAdmin || node.role === 'Editor';
        const handleClick = (cellState?.kind === 'value' && canToggleNode)
          ? () => {
              const sharedInfo = sharedFeatureInfo.get(record.feature);
              const isShared = Boolean(sharedInfo && sharedInfo.nodes.includes(node.name));
              const actionLabel = cellState.value ? 'disable' : 'enable';

              Modal.confirm({
                title: isShared
                  ? `Change shared feature "${record.feature}"?`
                  : `${cellState.value ? 'Disable' : 'Enable'} "${record.feature}"?`,
                content: isShared ? (
                  <div>
                    <div>
                      Are you sure you want to {actionLabel} <Text code>{record.feature}</Text> on node "{node.name}"?
                    </div>
                    <div style={{ marginTop: 8 }}>This feature is used by: {sharedInfo!.apps.join(', ')}.</div>
                    <div style={{ marginTop: 8 }}>Changing it here updates the same flag for all linked applications on this node.</div>
                  </div>
                ) : (
                  <div>
                    Are you sure you want to {actionLabel} <Text code>{record.feature}</Text> for{' '}
                    <Text strong>{record.application}</Text> on node "{node.name}"?
                  </div>
                ),
                okText: cellState.value ? 'Disable' : 'Enable',
                okButtonProps: { danger: cellState.value },
                cancelText: 'Cancel',
                onOk: () => toggleFeatureState(node.id, node.name, record.application, record.feature, cellState.value),
              });
            }
          : undefined;
        return (
          <CellRenderer
            state={cellState}
            onClick={handleClick}
            warnAfterDays={unreadWarningAfterDays}
          />
        );
      },
    }));

    return [...baseColumns, ...nodeColumns];
  }, [hiddenNodes, visibleNames, setHidden, orderedNodes, nodes, unreachableNodes, nodeStates, isLoading, toggleFeatureState, isAdmin, deleteNode, moveLeft, moveRight, canMoveLeft, canMoveRight, sharedFeatureInfo, token, orderedNames, unreadWarningAfterDays]);

  const isDark = themeMode === 'dark';

  return (
    <ConfigProvider
      theme={{
        algorithm: isDark ? antTheme.darkAlgorithm : antTheme.defaultAlgorithm,
        token: {
          colorPrimary: '#1677ff',
          borderRadius: 6,
        },
      }}
    >
      <Layout style={{ minHeight: '100vh' }}>
        {/* Header */}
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
            <FlagOutlined style={{ fontSize: 24, color: token.colorPrimary }} />
            <div>
              <Flex align="baseline" gap={8}>
                <Title level={4} style={{ margin: 0, marginTop: 4, lineHeight: 1.2 }}>
                  Feature States
                </Title>
                {appVersion && (
                  <Text type="secondary" style={{ fontSize: 11 }}>
                    v{appVersion}
                  </Text>
                )}
              </Flex>
              <Text type="secondary" style={{ fontSize: 12 }}>
                Manage feature flags across environments
              </Text>
            </div>
          </Flex>
          <Space size="middle">
            {isAdmin && (
              <Tooltip title={
                pendingDeletion.totalCount > 0
                  ? `${pendingDeletion.totalCount} item${pendingDeletion.totalCount === 1 ? '' : 's'} pending permanent deletion`
                  : 'No flags pending deletion'
              }>
                <Badge count={pendingDeletion.totalCount} size="small" offset={[-2, 2]}>
                  <Button
                    type="text"
                    icon={
                      <ExclamationCircleOutlined
                        style={pendingDeletion.totalCount > 0 ? { color: '#faad14' } : undefined}
                      />
                    }
                    onClick={() => setPendingDeletionOpen(true)}
                  />
                </Badge>
              </Tooltip>
            )}
            {isAdmin && (
              <Tooltip title="Manage Users">
                <Button
                  type="text"
                  icon={<TeamOutlined />}
                  onClick={() => navigate('/users')}
                />
              </Tooltip>
            )}
            {isAdmin && (
              <Tooltip title="Audit Log">
                <Button
                  type="text"
                  icon={<AuditOutlined />}
                  onClick={() => navigate('/audit-log')}
                />
              </Tooltip>
            )}
            <Tooltip title="Change Password">
              <Button
                type="text"
                icon={<KeyOutlined />}
                onClick={() => setPasswordModalOpen(true)}
              />
            </Tooltip>
            <Tooltip title={isDark ? 'Switch to light mode' : 'Switch to dark mode'}>
              <Switch
                checked={isDark}
                onChange={toggleTheme}
                checkedChildren={<MoonOutlined />}
                unCheckedChildren={<SunOutlined />}
              />
            </Tooltip>
            <Tooltip title="Sign out">
              <Button
                type="text"
                icon={<LogoutOutlined />}
                onClick={() => {
                  removeToken();
                  window.location.href = '/login';
                }}
              />
            </Tooltip>
          </Space>
        </Header>

        <Content
          style={{
            padding: '32px 24px 24px 24px',
            background: isDark ? '#000' : '#f5f5f5',
          }}
        >
          {/* Stats Cards */}
          <Row gutter={[16, 16]} style={{ marginBottom: 24 }}>
            <Col xs={24} sm={8} lg={8}>
              <Card variant="borderless" size="small">
                <Statistic
                  title={<Text type="secondary">Nodes</Text>}
                  value={stats.nodes}
                  prefix={<CloudServerOutlined style={{ color: token.colorPrimary }} />}
                  loading={isLoadingNodes}
                />
              </Card>
            </Col>
            <Col xs={24} sm={8} lg={8}>
              <Card variant="borderless" size="small">
                <Statistic
                  title={<Text type="secondary">Applications</Text>}
                  value={stats.applications}
                  prefix={<AppstoreOutlined style={{ color: '#722ed1' }} />}
                  loading={isLoading}
                />
              </Card>
            </Col>
            <Col xs={24} sm={8} lg={8}>
              <Card variant="borderless" size="small">
                <Statistic
                  title={<Text type="secondary">Shared</Text>}
                  value={stats.shared}
                  prefix={<FlagOutlined style={{ color: token.colorPrimary }} />}
                  loading={isLoading}
                />
              </Card>
            </Col>
          </Row>

          {/* Nodes that accept unsigned requests: the only state in which the request signature protects nothing */}
          {unsignedNodes.length > 0 && (
            <Alert
              type="warning"
              showIcon
              icon={<UnlockOutlined />}
              style={{ marginBottom: 16 }}
              message={`${unsignedNodes.length} node${unsignedNodes.length !== 1 ? 's accept' : ' accepts'} requests without the Manager's signature`}
              description={
                <>
                  <div>Anyone who can reach {unsignedNodes.length !== 1 ? 'these nodes' : 'this node'} can change {unsignedNodes.length !== 1 ? 'their' : 'its'} flags.</div>
                  <ul style={{ margin: '8px 0 0 0', paddingLeft: 20 }}>
                    {unsignedNodes.map(({ name, reason }) => (
                      <li key={name}>
                        <Text strong>{name}</Text>:{' '}
                        {reason === 'setting' ? (
                          <>turn off <Text code>ManagerSettings__AllowUnsignedRequestsUntilManagerSigns</Text> once the Manager is upgraded</>
                        ) : (
                          'upgrade the node'
                        )}
                      </li>
                    ))}
                  </ul>
                </>
              }
            />
          )}

          {/* Errors Alert */}
          {errors.length > 0 && (
            <Alert
              type="error"
              showIcon
              closable
              style={{ marginBottom: 16 }}
              message={`${errors.length} error${errors.length !== 1 ? 's' : ''} occurred`}
              description={
                <ul style={{ margin: '8px 0 0 0', paddingLeft: 20 }}>
                  {errors.slice(0, 3).map((err) => (
                    <li key={err.id}>
                      <Text type="secondary">[{err.timestamp.toLocaleTimeString()}]</Text>{' '}
                      <Text code>{err.endpoint}</Text>: {err.message}
                    </li>
                  ))}
                  {errors.length > 3 && (
                    <li><Text type="secondary">...and {errors.length - 3} more</Text></li>
                  )}
                </ul>
              }
            />
          )}

          {/* Main Table Card */}
          <Card
            variant="borderless"
            title={
              <Flex justify="space-between" align="center" wrap="wrap" gap={12}>
                <Space size="middle">
                  <Text strong style={{ fontSize: 16 }}>Features</Text>
                  <Tag color="blue" style={{ borderRadius: 10, marginLeft: 4 }}>{rows.length}</Tag>
                </Space>
                <Flex gap={12} wrap="wrap">
                  <Input
                    placeholder="Search applications or features..."
                    prefix={<SearchOutlined style={{ color: token.colorTextPlaceholder }} />}
                    allowClear
                    style={{ width: 280 }}
                    value={searchText}
                    onChange={(e) => setSearchText(e.target.value)}
                  />
                  <Popover
                    trigger="click"
                    placement="bottomRight"
                    title="Nodes in the table and comparisons"
                    content={
                      <Flex vertical gap={4} style={{ minWidth: 220 }}>
                        {orderedNames.map((name) => {
                          const visible = !hiddenNodes.has(name);
                          return (
                            <Checkbox
                              key={name}
                              checked={visible}
                              // The last visible node stays.
                              disabled={visible && visibleNames.length <= 1}
                              onChange={(e) => setHidden(name, !e.target.checked)}
                            >
                              {name}
                            </Checkbox>
                          );
                        })}
                        <Divider style={{ margin: '4px 0' }} />
                        <Button size="small" type="link" style={{ padding: 0, alignSelf: 'flex-start' }}
                          disabled={hiddenNodes.size === 0} onClick={showAllNodes}>
                          Show all nodes
                        </Button>
                      </Flex>
                    }
                  >
                    <Tooltip title="Choose the nodes shown in the table and compared by the filters">
                      <Button
                        icon={hiddenNodes.size > 0 ? <EyeInvisibleOutlined /> : <EyeOutlined />}
                        type={hiddenNodes.size > 0 ? 'primary' : 'default'}
                        ghost={hiddenNodes.size > 0}
                      >
                        {hiddenNodes.size > 0 ? `Nodes: ${visibleNames.length} of ${orderedNames.length}` : 'Nodes'}
                      </Button>
                    </Tooltip>
                  </Popover>
                  <Dropdown
                    trigger={['click']}
                    menu={{
                      selectable: true,
                      selectedKeys: [diffMode],
                      items: [
                        { key: 'off', label: 'Show all features' },
                        { key: 'value', label: 'Differences (On/Off only)' },
                        { key: 'all', label: 'Differences (including N/A)' },
                        { type: 'group', label: 'Cleanup candidates', children: [
                          // Hidden when the unread warning is disabled in the Manager configuration.
                          ...(unreadWarningAfterDays !== null
                            ? [{ key: 'unread', label: `Not read in ${unreadWarningAfterDays} days` }]
                            : []),
                          { key: 'uniform', label: 'Same state on all nodes' },
                        ] },
                        { type: 'group', label: 'Documentation', children: [
                          { key: 'undescribed', label: 'Without description' },
                        ] },
                      ],
                      onClick: ({ key }) => setDiffMode(key as DiffMode),
                    }}
                  >
                    <Tooltip title="Filter features by state across nodes, by usage or by missing description">
                      <Button
                        icon={<FilterOutlined />}
                        type={diffMode !== 'off' ? 'primary' : 'default'}
                      >
                        {{
                          off: 'Filter',
                          value: 'Differences',
                          all: 'Differences (incl. N/A)',
                          unread: `Not read in ${unreadWarningAfterDays} days`,
                          uniform: 'Same state everywhere',
                          undescribed: 'Without description',
                        }[diffMode]}
                      </Button>
                    </Tooltip>
                  </Dropdown>
                  <Button
                    type="primary"
                    icon={<ReloadOutlined spin={isLoading} />}
                    onClick={refresh}
                    loading={isLoading}
                  >
                    Refresh
                  </Button>
                </Flex>
              </Flex>
            }
          >
            {/* Legend */}
            <Flex gap={24} style={{ marginBottom: 16 }} wrap="wrap">
              <Text type="secondary">Legend:</Text>
              <Space size="large">
                <Space size={4}>
                  <Tag color="success" style={{ borderRadius: 6 }}>ON</Tag>
                  <Text type="secondary">Enabled</Text>
                </Space>
                <Space size={4}>
                  <Tag color="error" style={{ borderRadius: 6 }}>OFF</Tag>
                  <Text type="secondary">Disabled</Text>
                </Space>
                <Space size={4}>
                  <Tag color="default" style={{ borderRadius: 6 }}>N/A</Tag>
                  <Text type="secondary">Not available</Text>
                </Space>
                <Space size={4}>
                  <Tag color="blue" style={{ borderRadius: 6 }}>Shared</Tag>
                  <Text type="secondary">Used by multiple applications</Text>
                </Space>
                <Space size={4}>
                  <Text type="secondary"><FileUnknownOutlined /> No description</Text>
                </Space>
              </Space>
            </Flex>

            <Divider style={{ margin: '0 0 16px 0' }} />

            {/* Table */}
            <Table<TreeRow>
              columns={columns}
              dataSource={treeData}
              rowKey="key"
              loading={isLoadingNodes}
              size="middle"
              sticky
              scroll={{ x: 'max-content' }}
              expandable={{
                defaultExpandAllRows: true,
                indentSize: TREE_INDENT_PX,
              }}
              pagination={false}
              locale={{
                emptyText: isLoading ? (
                  <Flex vertical align="center" gap={16} style={{ padding: 48 }}>
                    <Spin size="large" />
                    <Text type="secondary">Loading features...</Text>
                  </Flex>
                ) : (
                  <Flex vertical align="center" gap={8} style={{ padding: 48 }}>
                    <FlagOutlined style={{ fontSize: 48, color: token.colorTextDisabled }} />
                    <Text type="secondary">No features found</Text>
                    <Text type="secondary" style={{ fontSize: 12 }}>
                      Register applications with features to see them here
                    </Text>
                  </Flex>
                ),
              }}
              rowClassName={(record) => record.isApplication ? 'app-row' : 'feature-row'}
            />
          </Card>
        </Content>
      </Layout>

      <ChangePasswordModal
        open={passwordModalOpen}
        onClose={() => setPasswordModalOpen(false)}
      />

      <PendingDeletionModal
        open={pendingDeletionOpen}
        onClose={() => setPendingDeletionOpen(false)}
        pending={pendingDeletion}
      />

      <FeatureDetailsDrawer
        target={detailsTarget}
        nodes={orderedNodes}
        rows={rows}
        onClose={() => setDetailsTarget(null)}
        warnAfterDays={unreadWarningAfterDays}
      />

      <style>{`
        .app-row > td {
          background: ${isDark ? 'rgba(114, 46, 209, 0.08)' : 'rgba(114, 46, 209, 0.04)'} !important;
          font-weight: 500;
        }
        .app-row:hover > td {
          background: ${isDark ? 'rgba(114, 46, 209, 0.15)' : 'rgba(114, 46, 209, 0.08)'} !important;
        }
        .feature-row:hover > td {
          background: ${isDark ? 'rgba(22, 119, 255, 0.15)' : 'rgba(22, 119, 255, 0.08)'} !important;
        }
        .ant-table-row:hover > td .ant-typography {
          color: inherit !important;
        }
        .ant-tag {
          transition: transform 0.15s ease, box-shadow 0.15s ease;
        }
        .ant-tag[style*="cursor: pointer"]:hover {
          transform: scale(1.08);
          box-shadow: 0 2px 8px rgba(0,0,0,0.15);
        }
        .ant-table-thead > tr > th {
          background: ${isDark ? '#1f1f1f' : '#fafafa'} !important;
        }
        .feature-name-link {
          cursor: pointer;
        }
        /* A long feature name wraps inside its own box, next to the row indent. Without this the
           whole name dropped below the indent: it started at the left edge of the column, under an
           empty first line, and the list looked misaligned. */
        .ant-table-row-level-1 > td:first-child {
          white-space: nowrap;
        }
        .feature-name-cell {
          display: inline-flex !important;
          white-space: normal;
          max-width: calc(100% - ${FEATURE_NAME_OFFSET_PX}px);
          vertical-align: top;
        }
        .feature-name-cell .ant-space-item {
          min-width: 0;
        }
        .feature-name-cell code {
          display: inline-block;
          word-break: break-word;
        }
        .feature-name-link code {
          transition: color 0.2s ease, border-color 0.2s ease, background-color 0.2s ease;
        }
        .feature-name-link:hover code {
          color: ${token.colorPrimary};
          border-color: ${isDark ? 'rgba(22, 119, 255, 0.5)' : token.colorPrimaryBorder};
          background: ${isDark ? 'rgba(22, 119, 255, 0.15)' : token.colorPrimaryBg};
        }
        .ant-table-row-expand-icon {
          margin-right: 8px !important;
        }
      `}</style>
    </ConfigProvider>
  );
}
