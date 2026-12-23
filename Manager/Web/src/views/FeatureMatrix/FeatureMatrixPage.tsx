import { useMemo, useState } from 'react';
import {
  Badge,
  Table,
  Tag,
  Input,
  Button,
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
  LoadingOutlined,
  AppstoreOutlined,
  FlagOutlined,
  CloudServerOutlined,
  SearchOutlined,
  FilterOutlined,
  DisconnectOutlined,
  LockOutlined,
  UnlockOutlined,
  DeleteOutlined,
  MoreOutlined,
  LeftOutlined,
  RightOutlined,
  FileUnknownOutlined,
  EyeOutlined,
  EyeInvisibleOutlined,
  ShareAltOutlined,
} from '@ant-design/icons';
import type { ColumnsType } from 'antd/es/table';

import { makeApplicationRowKey, useFeatureMatrix } from './useFeatureMatrix';
import { useTheme } from './theme';
import { useColumnOrder } from './useColumnOrder';
import { useHiddenNodes } from './useHiddenNodes';
import { useAuth } from '../../auth';
import { AppShell } from '../../components/AppShell';
import { usePendingDeletion } from '../PendingDeletion';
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

const { Text } = Typography;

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
          <Tag variant="filled" className="state-pill state-na" icon={<QuestionOutlined />}>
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
          variant="filled"
          icon={isEnabled ? <CheckOutlined /> : <CloseOutlined />}
          onClick={onClick}
          className={`state-pill ${isEnabled ? 'state-on' : 'state-off'}${onClick ? ' clickable' : ''}${status === 'unread' ? ' unread' : ''}`}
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
  const { isAdmin } = useAuth();
  const { nodes, rows, errors, unreachableNodes, nodeStates, isLoadingNodes, isLoading, refresh, toggleFeatureState, deleteNode } = useFeatureMatrix();
  const { unreadWarningAfterDays } = useUiSettings();

  const [searchText, setSearchText] = useState('');
  const [diffMode, setDiffMode] = useState<DiffMode>('off');
  const [detailsTarget, setDetailsTarget] = useState<FeatureDetailsTarget | null>(null);
  const pendingDeletion = usePendingDeletion(isAdmin);

  const { token } = antTheme.useToken();
  // Hook-based dialogs follow the page theme (the static Modal.confirm is always light).
  const [modal, modalContextHolder] = Modal.useModal();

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
                <AppstoreOutlined style={{ color: token.colorTextSecondary }} />
                <Text strong>{text}</Text>
                <span className="count-chip">{record.children?.length || 0}</span>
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
                  <code className="feature-name">{text}</code>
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
                  <Tag variant="filled" className="small-tag shared-tag">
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
                ? <LockOutlined style={{ color: token.colorError }} />
                : <DisconnectOutlined style={{ color: token.colorError }} />}
              <span className="node-name" style={{ color: token.colorError }}>{node.name}</span>
            </Space>
          </Tooltip>
        ) : (
          <Space size={4}>
            <Tooltip title={tooltipContent}>
              <Space size={6}>
                <span className="node-dot" />
                <span className="node-name">{node.name}</span>
              </Space>
            </Tooltip>
            {unsignedNodeHint(state) && (
              <Tooltip title={unsignedNodeHint(state)}>
                <UnlockOutlined style={{ color: token.colorWarning }} aria-label="Unsigned node" />
              </Tooltip>
            )}
          </Space>
        );
        const leftCanMove = canMoveLeft(node.name);
        const rightCanMove = canMoveRight(node.name);
        const menuItems = [
          { key: 'left', icon: <LeftOutlined />, label: 'Move left', disabled: !leftCanMove },
          { key: 'right', icon: <RightOutlined />, label: 'Move right', disabled: !rightCanMove },
          {
            key: 'hide',
            icon: <EyeInvisibleOutlined />,
            label: visibleNames.length > 1 ? 'Hide from table and comparisons' : 'The last visible node cannot be hidden',
            disabled: visibleNames.length <= 1,
          },
          ...(isAdmin
            ? [
                { type: 'divider' as const },
                { key: 'delete', icon: <DeleteOutlined />, label: 'Delete node', danger: true },
              ]
            : []),
        ];
        return (
          <Flex align="center" justify="center" gap={2} className="node-col-head">
            {nodeLabel}
            <Dropdown
              trigger={['click']}
              placement="bottomRight"
              menu={{
                items: menuItems,
                onClick: ({ key, domEvent }) => {
                  domEvent.stopPropagation();
                  if (key === 'left') moveLeft(node.name);
                  if (key === 'right') moveRight(node.name);
                  if (key === 'hide') setHidden(node.name, true);
                  if (key === 'delete') {
                    modal.confirm({
                      centered: true,
                      title: `Delete node "${node.name}"?`,
                      content: 'This permanently removes the node from the Manager, with all its access records. The node itself keeps running.',
                      okText: 'Delete',
                      okButtonProps: { danger: true },
                      cancelText: 'Cancel',
                      onOk: () => deleteNode(node.id),
                    });
                  }
                },
              }}
            >
              <Button
                type="text"
                size="small"
                className="node-col-menu"
                icon={<MoreOutlined />}
                aria-label={`Actions for ${node.name}`}
                onClick={(e) => e.stopPropagation()}
              />
            </Dropdown>
          </Flex>
        );
      })(),
      key: node.name,
      width: 160,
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

              modal.confirm({
                centered: true,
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
  }, [hiddenNodes, visibleNames, setHidden, orderedNodes, nodes, unreachableNodes, nodeStates, isLoading, toggleFeatureState, isAdmin, deleteNode, moveLeft, moveRight, canMoveLeft, canMoveRight, sharedFeatureInfo, token, modal, orderedNames, unreadWarningAfterDays]);

  const isDark = themeMode === 'dark';

  return (
    <>
      <AppShell
        title="Features"
        subtitle="Flag states of every application, side by side across your environments."
        themeMode={themeMode}
        onToggleTheme={toggleTheme}
        cleanupCount={isAdmin ? pendingDeletion.totalCount : undefined}
      >
          {/* Stats */}
          <Row gutter={[16, 16]} style={{ marginBottom: 20 }}>
            {[
              { label: 'Nodes', value: stats.nodes, icon: <CloudServerOutlined />, color: token.colorPrimary, loading: isLoadingNodes },
              { label: 'Applications', value: stats.applications, icon: <AppstoreOutlined />, color: '#7c5cff', loading: isLoading },
              { label: 'Features', value: rows.length, icon: <FlagOutlined />, color: '#0ea5a4', loading: isLoading },
              { label: 'Shared flags', value: stats.shared, icon: <ShareAltOutlined />, color: '#f59e0b', loading: isLoading },
            ].map((stat) => (
              <Col key={stat.label} xs={12} lg={6}>
                <Card variant="borderless" className="surface-card">
                  <Flex align="center" gap={14}>
                    <span className="stat-icon" style={{ color: stat.color, background: `${stat.color}1a` }}>
                      {stat.icon}
                    </span>
                    <div>
                      <div className="stat-label">{stat.label}</div>
                      <div className="stat-value">{stat.loading && !stat.value ? <Spin size="small" /> : stat.value}</div>
                    </div>
                  </Flex>
                </Card>
              </Col>
            ))}
          </Row>

          {/* Nodes that accept unsigned requests: the only state in which the request signature protects nothing */}
          {unsignedNodes.length > 0 && (
            <Alert
              type="warning"
              showIcon
              icon={<UnlockOutlined />}
              style={{ marginBottom: 16 }}
              title={`${unsignedNodes.length} node${unsignedNodes.length !== 1 ? 's accept' : ' accepts'} requests without the Manager's signature`}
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
              title={`${errors.length} error${errors.length !== 1 ? 's' : ''} occurred`}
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
            className="surface-card"
            title={
              <Flex justify="space-between" align="center" wrap="wrap" gap={12}>
                <Space size={8}>
                  <Text strong style={{ fontSize: 15 }}>Feature matrix</Text>
                  <span className="count-chip">{filteredRows.length === rows.length ? rows.length : `${filteredRows.length} of ${rows.length}`}</span>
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
            <Flex gap={20} wrap="wrap" align="center" className="legend">
              <span><Tag variant="filled" className="state-pill state-on" icon={<CheckOutlined />}>ON</Tag> Enabled</span>
              <span><Tag variant="filled" className="state-pill state-off" icon={<CloseOutlined />}>OFF</Tag> Disabled</span>
              <span><Tag variant="filled" className="state-pill state-na" icon={<QuestionOutlined />}>N/A</Tag> Not on this node</span>
              <span><Tag variant="filled" className="small-tag shared-tag">Shared</Tag> Used by several applications</span>
              <span><FileUnknownOutlined /> No description</span>
              {isAdmin || nodes.some((n) => n.role === 'Editor')
                ? <span className="legend-hint">Click a state to change it</span>
                : null}
            </Flex>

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
      </AppShell>


      {modalContextHolder}

      <FeatureDetailsDrawer
        target={detailsTarget}
        nodes={orderedNodes}
        rows={rows}
        onClose={() => setDetailsTarget(null)}
        warnAfterDays={unreadWarningAfterDays}
      />

      <style>{`
        .stat-icon {
          display: inline-flex; align-items: center; justify-content: center;
          width: 40px; height: 40px; border-radius: 10px; font-size: 18px;
        }
        .stat-label { font-size: 13px; color: ${token.colorTextSecondary}; }
        .stat-value { font-size: 22px; font-weight: 600; line-height: 1.25; letter-spacing: -0.4px; }
        .legend { margin-bottom: 14px; font-size: 12px; color: ${token.colorTextSecondary}; }
        .legend .ant-tag { margin-right: 4px; }
        .legend .state-pill { min-width: 0; }
        .legend-hint { margin-left: auto; color: ${token.colorTextTertiary}; }
        .node-col-head { white-space: nowrap; }
        .node-name { font-weight: 600; }
        .node-dot { display: inline-block; width: 7px; height: 7px; border-radius: 50%; background: ${token.colorSuccess}; box-shadow: 0 0 0 3px ${token.colorSuccess}22; }
        .node-col-menu { opacity: 0.45; }
        .ant-table-thead > tr > th:hover .node-col-menu, .node-col-menu:focus-visible, .node-col-menu.ant-dropdown-open { opacity: 1; }
        .app-row > td {
          background: ${isDark ? 'rgba(255, 255, 255, 0.025)' : '#fbfbfc'} !important;
        }
        .app-row:hover > td { background: ${token.colorFillTertiary} !important; }
        .ant-table-row:hover > td .ant-typography { color: inherit !important; }
        .feature-name-link { cursor: pointer; }
        .feature-name {
          font-family: ${token.fontFamilyCode}; font-size: 13px; padding: 1px 6px; border-radius: 6px;
          color: ${token.colorText}; background: ${token.colorFillTertiary};
          transition: color 0.15s ease, background-color 0.15s ease;
        }
        .feature-name-link:hover .feature-name { color: ${token.colorPrimary}; background: ${token.colorPrimaryBg}; }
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
        .ant-table-row-expand-icon {
          margin-right: 8px !important;
        }
      `}</style>
    </>
  );
}
