import { useEffect, useState, useCallback } from 'react';
import {
  Card,
  Table,
  Tag,
  Button,
  Space,
  Tooltip,
  Typography,
  Modal,
  Form,
  Input,
  Select,
  Popconfirm,
  message,
  Switch,
  Flex,
} from 'antd';
import {
  UserAddOutlined,
  EditOutlined,
  DeleteOutlined,
} from '@ant-design/icons';
import type { ColumnsType } from 'antd/es/table';

import { authFetch, useAuth } from '../../auth';
import { useTheme } from '../FeatureMatrix/theme';
import { AppShell } from '../../components/AppShell';

const { Text } = Typography;

const ROLE_DESCRIPTIONS: Record<string, string> = {
  Admin: 'Full access — manages users and nodes, can view and toggle every feature flag on every node.',
  Editor: 'Can view and toggle feature flags on this node.',
  Viewer: 'Read-only access to feature flags on this node. Cannot toggle flags.',
};

const NODE_ROLE_OPTIONS = [
  { value: 'Viewer', label: 'Viewer' },
  { value: 'Editor', label: 'Editor' },
];

function RoleOptionLabel({ role }: { role: string }) {
  return (
    <div style={{ padding: '2px 0' }}>
      <div>{role}</div>
      <Text type="secondary" style={{ fontSize: 12, whiteSpace: 'normal' }}>
        {ROLE_DESCRIPTIONS[role]}
      </Text>
    </div>
  );
}

interface NodeAccessRecord {
  nodeId: number;
  role: string;
}

interface UserRecord {
  id: number;
  username: string;
  isSystemAdmin: boolean;
  createdAt: string;
  updatedAt: string;
  nodeAccess: NodeAccessRecord[];
}

interface NodeRecord {
  id: number;
  name: string;
  address: string;
}

interface NodeAccessFormValue {
  nodeId: number;
  role?: 'Viewer' | 'Editor';
}

interface CreateFormValues {
  username: string;
  password: string;
  isSystemAdmin: boolean;
  nodeAccess: NodeAccessFormValue[];
}

interface EditFormValues {
  isSystemAdmin: boolean;
  nodeAccess: NodeAccessFormValue[];
}

function NodeAccessEditor({ nodes, disabled }: { nodes: NodeRecord[]; disabled: boolean }) {
  if (disabled) {
    return <Text type="secondary">System admins have access to all nodes.</Text>;
  }
  if (nodes.length === 0) {
    return <Text type="secondary">No nodes registered yet.</Text>;
  }
  return (
    <Form.List name="nodeAccess">
      {(fields) => (
        <Space direction="vertical" style={{ width: '100%' }}>
          {fields.map((field) => {
            const node = nodes[field.name];
            return (
              <Flex key={field.key} align="center" gap={12} justify="space-between">
                <Text>{node?.name}</Text>
                <Form.Item name={[field.name, 'role']} noStyle>
                  <Select
                    allowClear
                    placeholder="No access"
                    style={{ width: 220 }}
                    options={NODE_ROLE_OPTIONS}
                    optionRender={(option) => <RoleOptionLabel role={option.data.value as string} />}
                  />
                </Form.Item>
                <Form.Item name={[field.name, 'nodeId']} noStyle hidden>
                  <Input type="hidden" />
                </Form.Item>
              </Flex>
            );
          })}
        </Space>
      )}
    </Form.List>
  );
}

export default function UserManagementPage() {
  const [themeMode, toggleTheme] = useTheme();
  const { isAdmin } = useAuth();

  const [users, setUsers] = useState<UserRecord[]>([]);
  const [nodes, setNodes] = useState<NodeRecord[]>([]);
  const [loading, setLoading] = useState(true);

  const [createOpen, setCreateOpen] = useState(false);
  const [editOpen, setEditOpen] = useState(false);
  const [editingUser, setEditingUser] = useState<UserRecord | null>(null);

  const [createForm] = Form.useForm<CreateFormValues>();
  const [editForm] = Form.useForm<EditFormValues>();
  const [createLoading, setCreateLoading] = useState(false);
  const [editLoading, setEditLoading] = useState(false);


  const fetchData = useCallback(async () => {
    setLoading(true);
    try {
      const [usersRes, nodesRes] = await Promise.all([
        authFetch('/api/users'),
        authFetch('/api/nodes'),
      ]);
      if (usersRes.ok) setUsers(await usersRes.json());
      if (nodesRes.ok) setNodes(await nodesRes.json());
    } catch {
      message.error('Failed to load data');
    } finally {
      setLoading(false);
    }
  }, []);

  useEffect(() => { fetchData(); }, [fetchData]);

  const toNodeAccessPayload = (nodeAccess: NodeAccessFormValue[]) =>
    nodeAccess
      .filter((a): a is Required<NodeAccessFormValue> => Boolean(a.role))
      .map((a) => ({ nodeId: a.nodeId, role: a.role }));

  const handleCreate = async () => {
    try {
      const values = await createForm.validateFields();
      setCreateLoading(true);

      const response = await authFetch('/api/users', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({
          username: values.username,
          password: values.password,
          isSystemAdmin: values.isSystemAdmin,
          nodeAccess: toNodeAccessPayload(values.nodeAccess ?? []),
        }),
      });

      if (!response.ok) {
        const data = await response.json().catch(() => null);
        message.error(data?.error ?? 'Failed to create user');
        return;
      }

      message.success('User created');
      createForm.resetFields();
      setCreateOpen(false);
      fetchData();
    } catch {
      // validation
    } finally {
      setCreateLoading(false);
    }
  };

  const handleEdit = async () => {
    if (!editingUser) return;
    try {
      const values = await editForm.validateFields();
      setEditLoading(true);

      const response = await authFetch(`/api/users/${editingUser.id}`, {
        method: 'PUT',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({
          isSystemAdmin: values.isSystemAdmin,
          nodeAccess: toNodeAccessPayload(values.nodeAccess ?? []),
        }),
      });

      if (!response.ok) {
        const data = await response.json().catch(() => null);
        message.error(data?.error ?? 'Failed to update user');
        return;
      }

      message.success('User updated');
      editForm.resetFields();
      setEditOpen(false);
      setEditingUser(null);
      fetchData();
    } catch {
      // validation
    } finally {
      setEditLoading(false);
    }
  };

  const handleDelete = async (id: number) => {
    const response = await authFetch(`/api/users/${id}`, { method: 'DELETE' });
    if (!response.ok) {
      const data = await response.json().catch(() => null);
      message.error(data?.error ?? 'Failed to delete user');
      return;
    }
    message.success('User deleted');
    fetchData();
  };

  const nodeAccessForNodes = (existing: NodeAccessRecord[]): NodeAccessFormValue[] =>
    nodes.map((n) => ({
      nodeId: n.id,
      role: existing.find((a) => a.nodeId === n.id)?.role as 'Viewer' | 'Editor' | undefined,
    }));

  const openCreate = () => {
    createForm.resetFields();
    createForm.setFieldsValue({ isSystemAdmin: false, nodeAccess: nodeAccessForNodes([]) });
    setCreateOpen(true);
  };

  const openEdit = (record: UserRecord) => {
    setEditingUser(record);
    editForm.setFieldsValue({
      isSystemAdmin: record.isSystemAdmin,
      nodeAccess: nodeAccessForNodes(record.nodeAccess),
    });
    setEditOpen(true);
  };

  const nodeMap = new Map(nodes.map((n) => [n.id, n.name]));

  const currentUserId = (() => {
    try {
      const token = localStorage.getItem('jwt_token');
      if (!token) return 0;
      const payload = JSON.parse(atob(token.split('.')[1]));
      const claim = payload['http://schemas.xmlsoap.org/ws/2005/05/identity/claims/nameidentifier'];
      return parseInt(claim, 10) || 0;
    } catch {
      return 0;
    }
  })();

  const nodeRoleColor = (role: string) => (role === 'Editor' ? 'blue' : 'green');

  const columns: ColumnsType<UserRecord> = [
    {
      title: 'Username',
      dataIndex: 'username',
      key: 'username',
      render: (text: string, record: UserRecord) => (
        <Space>
          <Text strong>{text}</Text>
          {record.id === currentUserId && <Tag color="purple">you</Tag>}
        </Space>
      ),
    },
    {
      title: 'Role',
      dataIndex: 'isSystemAdmin',
      key: 'role',
      width: 120,
      render: (isSystemAdmin: boolean) =>
        isSystemAdmin ? <Tag color="red">Admin</Tag> : <Text type="secondary">—</Text>,
    },
    {
      title: 'Node Access',
      dataIndex: 'nodeAccess',
      key: 'nodeAccess',
      render: (nodeAccess: NodeAccessRecord[], record: UserRecord) => {
        if (record.isSystemAdmin) return <Text type="secondary">All nodes</Text>;
        if (nodeAccess.length === 0) return <Text type="secondary">None</Text>;
        return (
          <Space wrap>
            {nodeAccess.map((a) => (
              <Tag key={a.nodeId} color={nodeRoleColor(a.role)}>
                {nodeMap.get(a.nodeId) ?? `Node #${a.nodeId}`}: {a.role}
              </Tag>
            ))}
          </Space>
        );
      },
    },
    {
      title: 'Created',
      dataIndex: 'createdAt',
      key: 'createdAt',
      width: 180,
      render: (val: string) => new Date(val).toLocaleString(),
    },
    {
      title: 'Actions',
      key: 'actions',
      width: 120,
      render: (_: unknown, record: UserRecord) => (
        <Space>
          <Tooltip title="Edit">
            <Button
              type="text"
              size="small"
              icon={<EditOutlined />}
              onClick={() => openEdit(record)}
            />
          </Tooltip>
          {record.id !== currentUserId && (
            <Popconfirm
              title="Delete this user?"
              description={`Are you sure you want to delete "${record.username}"?`}
              onConfirm={() => handleDelete(record.id)}
              okText="Delete"
              okType="danger"
            >
              <Tooltip title="Delete">
                <Button type="text" size="small" danger icon={<DeleteOutlined />} />
              </Tooltip>
            </Popconfirm>
          )}
        </Space>
      ),
    },
  ];

  if (!isAdmin) {
    return null;
  }

  return (
    <AppShell
      title="Users"
      subtitle="Who can sign in, and what they can see and change on each node."
      themeMode={themeMode}
      onToggleTheme={toggleTheme}
      actions={
        <Button type="primary" icon={<UserAddOutlined />} onClick={openCreate}>
          Add user
        </Button>
      }
    >
      <Card variant="borderless" className="surface-card" styles={{ body: { padding: 0 } }}>
        <Table<UserRecord>
          columns={columns}
          dataSource={users}
          rowKey="id"
          loading={loading}
          pagination={false}
        />
      </Card>

      {/* Create User Modal */}
      <Modal
        title="Add User"
        open={createOpen}
        onOk={handleCreate}
        onCancel={() => { createForm.resetFields(); setCreateOpen(false); }}
        confirmLoading={createLoading}
        okText="Create"
        destroyOnHidden
      >
        <Form form={createForm} layout="vertical" style={{ marginTop: 16 }}>
          <Form.Item
            name="username"
            label="Username"
            rules={[{ required: true, message: 'Required' }]}
          >
            <Input placeholder="Username" />
          </Form.Item>
          <Form.Item
            name="password"
            label="Password"
            rules={[{ required: true, message: 'Required' }]}
          >
            <Input.Password placeholder="Password" />
          </Form.Item>
          <Form.Item name="isSystemAdmin" label="System Admin" valuePropName="checked">
            <Switch />
          </Form.Item>
          <Text type="secondary" style={{ fontSize: 12, display: 'block', marginTop: -12, marginBottom: 16 }}>
            {ROLE_DESCRIPTIONS.Admin}
          </Text>
          <Form.Item label="Node Access">
            <Form.Item noStyle shouldUpdate={(prev, cur) => prev.isSystemAdmin !== cur.isSystemAdmin}>
              {({ getFieldValue }) => (
                <NodeAccessEditor nodes={nodes} disabled={Boolean(getFieldValue('isSystemAdmin'))} />
              )}
            </Form.Item>
          </Form.Item>
        </Form>
      </Modal>

      {/* Edit User Modal */}
      <Modal
        title={`Edit User: ${editingUser?.username ?? ''}`}
        open={editOpen}
        onOk={handleEdit}
        onCancel={() => { editForm.resetFields(); setEditOpen(false); setEditingUser(null); }}
        confirmLoading={editLoading}
        okText="Save"
        destroyOnHidden
      >
        <Form form={editForm} layout="vertical" style={{ marginTop: 16 }}>
          <Form.Item name="isSystemAdmin" label="System Admin" valuePropName="checked">
            <Switch />
          </Form.Item>
          <Text type="secondary" style={{ fontSize: 12, display: 'block', marginTop: -12, marginBottom: 16 }}>
            {ROLE_DESCRIPTIONS.Admin}
          </Text>
          <Form.Item label="Node Access">
            <Form.Item noStyle shouldUpdate={(prev, cur) => prev.isSystemAdmin !== cur.isSystemAdmin}>
              {({ getFieldValue }) => (
                <NodeAccessEditor nodes={nodes} disabled={Boolean(getFieldValue('isSystemAdmin'))} />
              )}
            </Form.Item>
          </Form.Item>
        </Form>
      </Modal>
    </AppShell>
  );
}
