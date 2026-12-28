import { useState } from 'react';
import { ActionIcon, Badge, Button, Divider, Group, Menu, Modal, Select, Stack, Text, TextInput, Tooltip } from '@mantine/core';
import { Check, ChevronDown, LayoutGrid, Plus, Redo2, RotateCcw, Save, Sparkles, Undo2, WifiOff } from 'lucide-react';
import { canonicalDocKey, tabHasUnsavedChanges, useEditorStore, type EditorPanelId } from '../store/editorStore';
import type { AssetKind, AssetTemplate } from '../types/assets';
import { AssetKindIcon } from './AssetKindIcon';

export type WorkspaceLayoutKey = AssetKind | 'empty';
export interface WorkspacePanelDef { id: EditorPanelId; title: string; }

export const WORKSPACE_PANELS: Record<WorkspaceLayoutKey, readonly WorkspacePanelDef[]> = {
  empty: [
    { id: 'assets', title: '资产' },
    { id: 'viewport', title: '视口' },
    { id: 'detail', title: 'Detail 属性' },
    { id: 'livelink', title: 'Live Link' },
  ],
  skel: [
    { id: 'assets', title: '资产' },
    { id: 'outline', title: '骨骼层级' },
    { id: 'viewport', title: '视口' },
    { id: 'detail', title: 'Detail 属性' },
    { id: 'livelink', title: 'Live Link' },
  ],
  anim: [
    { id: 'assets', title: '资产' },
    { id: 'viewport', title: '视口' },
    { id: 'timeline', title: '关键帧 / 曲线' },
    { id: 'detail', title: 'Detail 属性' },
    { id: 'livelink', title: 'Live Link' },
  ],
  timeline: [
    { id: 'assets', title: '资产' },
    { id: 'viewport', title: '视口' },
    { id: 'timeline', title: '时间轴 / 轨道' },
    { id: 'detail', title: 'Detail 属性' },
    { id: 'livelink', title: 'Live Link' },
  ],
};

export function getWorkspaceLayoutKey(kind: AssetKind | null): WorkspaceLayoutKey {
  return kind ?? 'empty';
}

export function getPanelsForKind(kind: AssetKind | null): readonly WorkspacePanelDef[] {
  return WORKSPACE_PANELS[getWorkspaceLayoutKey(kind)];
}

export function getPanelTitle(layoutKey: WorkspaceLayoutKey, panelId: string): string {
  return WORKSPACE_PANELS[layoutKey].find((p) => p.id === panelId)?.title ?? panelId;
}

interface CreateDialogState { kind: AssetKind; name: string; template: AssetTemplate; }

const DEFAULT_DIRS: Record<AssetKind, string> = {
  skel: 'Animation/Skeletons',
  anim: 'Animation/Clips',
  timeline: 'Animation/Timelines',
};

const KIND_OPTIONS = [
  { value: 'skel', label: '骨架 (.skel)' },
  { value: 'anim', label: '动画 (.anim)' },
  { value: 'timeline', label: '时间轴 (.timeline)' },
];

const TEMPLATE_OPTIONS = [
  { value: 'empty', label: '空白模板' },
  { value: 'vanillaPlayer', label: 'VanillaPlayer 标准模板' },
];

export function TopBar() {
  const rpcConnected = useEditorStore((s) => s.rpcConnected);
  const activeAssetPath = useEditorStore((s) => s.activeAssetPath);
  const activeKind = useEditorStore((s) => s.activeKind);
  const hasUnsaved = useEditorStore((s) => {
    if (!s.activeAssetPath) return false;
    const activeKey = canonicalDocKey(s.activeAssetPath);
    const activeTab = s.openTabs.find((t) => canonicalDocKey(t.path) === activeKey);
    return tabHasUnsavedChanges(s, activeTab);
  });
  const canUndo = useEditorStore((s) => s.canUndo);
  const canRedo = useEditorStore((s) => s.canRedo);
  const statusMessage = useEditorStore((s) => s.statusMessage);
  const liveLink = useEditorStore((s) => s.liveLink);
  const saveAsset = useEditorStore((s) => s.saveAsset);
  const undo = useEditorStore((s) => s.undo);
  const redo = useEditorStore((s) => s.redo);
  const createAsset = useEditorStore((s) => s.createAsset);
  const resetLayout = useEditorStore((s) => s.resetLayout);
  const focusPanel = useEditorStore((s) => s.focusPanel);
  const togglePanel = useEditorStore((s) => s.togglePanel);
  const openPanelIds = useEditorStore((s) => s.openPanelIds);

  const [dialog, setDialog] = useState<CreateDialogState | null>(null);

  const isConn = liveLink.connectionState === 'connected';
  const isSync = isConn && (liveLink.syncAnimEnabled || liveLink.syncTimelineEnabled || (liveLink.activePreview && liveLink.activePreview.mode !== 'none'));
  const dotState = liveLink.connectionState === 'error' ? 'error' : isSync ? 'syncing' : isConn ? 'connected' : '';
  const llColor = liveLink.connectionState === 'error' ? 'red' : isSync ? 'indigo' : isConn ? 'teal' : 'gray';
  const llText = liveLink.connectionState === 'error' ? 'Live Link 错误' : isSync ? 'Live Link 同步中' : isConn ? 'Live Link 已连接' : 'Live Link';

  const openCreate = (kind: AssetKind) => setDialog({ kind, name: `New_${kind}`, template: 'empty' });

  const submitCreate = async () => {
    if (!dialog) return;
    const clean = dialog.name.trim().replace(/\.[^.]+$/, '');
    if (!clean) return;
    const target = dialog;
    setDialog(null);
    await createAsset(`${DEFAULT_DIRS[target.kind]}/${clean}.${target.kind}`, target.kind, target.kind === 'timeline' ? 'empty' : target.template);
  };

  return (
    <header className="topbar">
      <Group gap={10} wrap="nowrap" miw={0} style={{ flexShrink: 0 }}>
        <Group gap={6} wrap="nowrap">
          <Sparkles size={15} color="#3F51B5" />
          <Text size="xs" fw={700} style={{ color: 'var(--text)', whiteSpace: 'nowrap', letterSpacing: '0.01em' }}>
            Apotheosis Editor
          </Text>
        </Group>
        <Divider orientation="vertical" h={16} my="auto" />
        <Group gap={4} wrap="nowrap">
          <Tooltip label="保存 (Ctrl+S)">
            <Button variant={hasUnsaved ? 'filled' : 'light'} color="indigo" disabled={!activeAssetPath || !hasUnsaved} onClick={() => void saveAsset()} leftSection={<Save size={13} />}>
              保存
            </Button>
          </Tooltip>
          <Tooltip label="撤销 (Ctrl+Z)">
            <ActionIcon variant="default" disabled={!canUndo} onClick={undo} aria-label="撤销">
              <Undo2 size={13} />
            </ActionIcon>
          </Tooltip>
          <Tooltip label="重做 (Ctrl+Y)">
            <ActionIcon variant="default" disabled={!canRedo} onClick={redo} aria-label="重做">
              <Redo2 size={13} />
            </ActionIcon>
          </Tooltip>
          <Divider orientation="vertical" h={16} my="auto" mx={2} />
          <Menu position="bottom-start" offset={4} width={186}>
            <Menu.Target>
              <Button variant="default" leftSection={<Plus size={13} />} rightSection={<ChevronDown size={11} />}>
                新建
              </Button>
            </Menu.Target>
            <Menu.Dropdown>
              <Menu.Item leftSection={<AssetKindIcon kind="skel" size={14} />} onClick={() => openCreate('skel')}>新建骨架 (.skel)</Menu.Item>
              <Menu.Item leftSection={<AssetKindIcon kind="anim" size={14} />} onClick={() => openCreate('anim')}>新建动画 (.anim)</Menu.Item>
              <Menu.Item leftSection={<AssetKindIcon kind="timeline" size={14} />} onClick={() => openCreate('timeline')}>新建时间轴 (.timeline)</Menu.Item>
            </Menu.Dropdown>
          </Menu>
          <Menu position="bottom-start" offset={4} width={196}>
            <Menu.Target>
              <Button variant="default" leftSection={<LayoutGrid size={13} />} rightSection={<ChevronDown size={11} />}>
                窗口
              </Button>
            </Menu.Target>
            <Menu.Dropdown>
              <Menu.Label>工作区面板</Menu.Label>
              {getPanelsForKind(activeKind).map((panel) => {
                const visible = openPanelIds.includes(panel.id);
                return (
                  <Menu.Item
                    key={panel.id}
                    leftSection={visible ? <Check size={13} color="#3F51B5" /> : <span style={{ display: 'inline-block', width: 13 }} />}
                    onClick={() => togglePanel(panel.id)}
                  >
                    {panel.title}
                  </Menu.Item>
                );
              })}
              <Menu.Divider />
              <Menu.Item leftSection={<RotateCcw size={13} />} onClick={resetLayout}>
                重置当前布局
              </Menu.Item>
            </Menu.Dropdown>
          </Menu>
        </Group>
      </Group>

      <Group gap={6} wrap="nowrap" miw={0} style={{ flexShrink: 0 }}>
        {statusMessage && (
          <Tooltip label={statusMessage}>
            <Text size="xs" c="dimmed" maw={260} truncate>{statusMessage}</Text>
          </Tooltip>
        )}
        {!rpcConnected && (
          <Tooltip label="未连接到编辑器后端 WebSocket RPC">
            <Badge color="orange" variant="light" leftSection={<WifiOff size={11} />}>离线</Badge>
          </Tooltip>
        )}
        <Tooltip label="打开 / 聚焦 Live Link 面板">
          <Button
            variant={dotState ? 'light' : 'default'}
            color={llColor}
            radius="xl"
            px={10}
            leftSection={<span className={`ll-status-dot${dotState ? ` ${dotState}` : ''}`} />}
            onClick={() => focusPanel('livelink')}
          >
            {llText}
          </Button>
        </Tooltip>
      </Group>

      <Modal opened={dialog !== null} onClose={() => setDialog(null)} title={dialog ? `新建 .${dialog.kind} 资产` : '新建资产'} size={360}>
        {dialog && (
          <Stack gap="sm">
            <Select
              label="资产类型"
              data={KIND_OPTIONS}
              allowDeselect={false}
              value={dialog.kind}
              onChange={(val) => {
                if (!val) return;
                const nextKind = val as AssetKind;
                setDialog((prev) => prev ? {
                  ...prev,
                  kind: nextKind,
                  name: prev.name === `New_${prev.kind}` ? `New_${nextKind}` : prev.name,
                  template: 'empty',
                } : null);
              }}
            />
            <TextInput
              label={`文件名（保存至 ${DEFAULT_DIRS[dialog.kind]}/）`}
              data-autofocus
              value={dialog.name}
              onChange={(e) => setDialog({ ...dialog, name: e.currentTarget.value })}
              onKeyDown={(e) => { if (e.key === 'Enter') void submitCreate(); }}
              rightSection={<Text size="xs" ff="monospace" c="dimmed" pr={6}>.{dialog.kind}</Text>}
              rightSectionWidth={64}
            />
            {dialog.kind !== 'timeline' && (
              <Select
                label="初始模板"
                data={TEMPLATE_OPTIONS}
                allowDeselect={false}
                value={dialog.template}
                onChange={(val) => { if (val) setDialog({ ...dialog, template: val as AssetTemplate }); }}
              />
            )}
            <Group justify="flex-end" gap={6} mt={4}>
              <Button variant="default" onClick={() => setDialog(null)}>取消</Button>
              <Button variant="filled" color="indigo" disabled={!dialog.name.trim()} onClick={() => void submitCreate()}>创建</Button>
            </Group>
          </Stack>
        )}
      </Modal>
    </header>
  );
}
