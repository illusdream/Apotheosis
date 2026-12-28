import { useMemo, useState } from 'react';
import {
  ActionIcon, Button, Checkbox, Divider, Group, Menu, Modal, Popover, Portal, ScrollArea, Select, Stack, Text, TextInput, Tooltip,
} from '@mantine/core';
import {
  ChevronDown, ChevronRight, Filter, Folder, FolderOpen, MoreHorizontal,
  Pencil, Plus, RefreshCw, Search, Trash2, X,
} from 'lucide-react';
import { useEditorStore } from '../store/editorStore';
import { inferAssetKind, type AssetKind, type AssetTemplate, type AssetTreeNode } from '../types/assets';
import { AssetKindIcon } from './AssetKindIcon';

interface ContextMenuState { x: number; y: number; node: AssetTreeNode | null; }
type ModalState =
  | { mode: 'create'; dirPath: string; kind: AssetKind; name: string; template: AssetTemplate }
  | { mode: 'rename'; node: AssetTreeNode; nextName: string }
  | { mode: 'delete'; node: AssetTreeNode };

const ASSET_FILTER_ITEMS: readonly { kind: AssetKind; label: string }[] = [
  { kind: 'skel', label: '骨骼 (.skel)' },
  { kind: 'anim', label: '动画 (.anim)' },
  { kind: 'timeline', label: '时间轴 (.timeline)' },
];

const KIND_OPTIONS = [
  { value: 'skel', label: '骨架 (.skel)' },
  { value: 'anim', label: '动画 (.anim)' },
  { value: 'timeline', label: '时间轴 (.timeline)' },
];

const TEMPLATE_OPTIONS = [
  { value: 'empty', label: '空白模板' },
  { value: 'vanillaPlayer', label: 'VanillaPlayer 标准模板' },
];

const INDENT_PX = 14;

function filterNodes(nodes: AssetTreeNode[], q: string, activeKinds: ReadonlySet<AssetKind> | null): AssetTreeNode[] {
  if (!q && !activeKinds) return nodes;
  const out: AssetTreeNode[] = [];
  for (const n of nodes) {
    if (n.isDir) {
      const children = filterNodes(n.children ?? [], q, activeKinds);
      // Hide empty folders automatically whenever a subset of asset types is selected.
      if (children.length > 0 || (!activeKinds && q && n.name.toLowerCase().includes(q))) {
        out.push({ ...n, children });
      }
    } else {
      const nodeKind = n.kind ?? inferAssetKind(n.path);
      if (activeKinds && (!nodeKind || !activeKinds.has(nodeKind))) continue;
      if (q && !n.name.toLowerCase().includes(q) && !n.path.toLowerCase().includes(q)) continue;
      out.push(n);
    }
  }
  return out;
}

function parentDirOf(path: string): string {
  const idx = Math.max(path.lastIndexOf('/'), path.lastIndexOf('\\'));
  return idx >= 0 ? path.slice(0, idx) : '';
}

function AssetIcon({ node, open }: { node: AssetTreeNode; open: boolean }) {
  if (node.isDir) return open ? <FolderOpen size={14} color="#78909C" style={{ flexShrink: 0 }} /> : <Folder size={14} color="#78909C" style={{ flexShrink: 0 }} />;
  return <AssetKindIcon kind={node.kind} size={14} />;
}

export function AssetTreePanel() {
  const assetTree = useEditorStore((s) => s.assetTree);
  const treeLoading = useEditorStore((s) => s.treeLoading);
  const activeAssetPath = useEditorStore((s) => s.activeAssetPath);
  const refreshTree = useEditorStore((s) => s.refreshTree);
  const openAsset = useEditorStore((s) => s.openAsset);
  const createAsset = useEditorStore((s) => s.createAsset);
  const deleteAsset = useEditorStore((s) => s.deleteAsset);
  const renameAsset = useEditorStore((s) => s.renameAsset);

  const [query, setQuery] = useState('');
  const [selectedKinds, setSelectedKinds] = useState<AssetKind[]>([]);
  const [filterOpen, setFilterOpen] = useState(false);
  const [expanded, setExpanded] = useState<Record<string, boolean>>({});
  const [ctxMenu, setCtxMenu] = useState<ContextMenuState | null>(null);
  const [modal, setModal] = useState<ModalState | null>(null);

  const normalizedQuery = query.trim().toLowerCase();
  // Empty selection or full selection means "show all asset types".
  const isKindFiltered = selectedKinds.length > 0 && selectedKinds.length < ASSET_FILTER_ITEMS.length;
  const activeKindSet = useMemo<ReadonlySet<AssetKind> | null>(
    () => (isKindFiltered ? new Set(selectedKinds) : null),
    [isKindFiltered, selectedKinds],
  );
  const visibleTree = useMemo(
    () => filterNodes(assetTree, normalizedQuery, activeKindSet),
    [assetTree, normalizedQuery, activeKindSet],
  );
  const defaultCreateKind: AssetKind = selectedKinds.length === 1 ? selectedKinds[0] : 'skel';
  const toggleKind = (kind: AssetKind) => setSelectedKinds((prev) => (
    prev.includes(kind) ? prev.filter((k) => k !== kind) : [...prev, kind]
  ));
  const toggleDir = (path: string) => setExpanded((prev) => ({ ...prev, [path]: !(prev[path] ?? true) }));

  const handleOpen = async (node: AssetTreeNode) => {
    if (node.isDir) { toggleDir(node.path); return; }
    if (node.path === activeAssetPath) return;
    await openAsset(node.path);
  };

  const startCreate = (dirPath: string, kind: AssetKind = 'skel') => {
    setCtxMenu(null);
    setModal({ mode: 'create', dirPath, kind, name: `New_${kind}`, template: 'empty' });
  };
  const startRename = (node: AssetTreeNode) => {
    setCtxMenu(null);
    setModal({ mode: 'rename', node, nextName: node.name });
  };
  const startDelete = (node: AssetTreeNode) => {
    setCtxMenu(null);
    setModal({ mode: 'delete', node });
  };

  const submitModal = async () => {
    if (!modal) return;
    const current = modal;
    if (current.mode === 'create') {
      const base = current.name.trim().replace(/\.[^.]+$/, '');
      if (!base) return;
      const prefix = current.dirPath ? `${current.dirPath.replace(/[\\/]+$/, '')}/` : 'Animation/';
      setModal(null);
      await createAsset(`${prefix}${base}.${current.kind}`, current.kind, current.kind === 'timeline' ? 'empty' : current.template);
    } else if (current.mode === 'rename') {
      const trimmed = current.nextName.trim();
      setModal(null);
      if (!trimmed || trimmed === current.node.name) return;
      const dir = parentDirOf(current.node.path);
      await renameAsset(current.node.path, dir ? `${dir}/${trimmed}` : trimmed);
    } else {
      setModal(null);
      await deleteAsset(current.node.path);
    }
  };

  const renderMenuItems = (node: AssetTreeNode | null, dirPath: string) => (
    <>
      <Menu.Label>在 {dirPath || '根目录'} 新建</Menu.Label>
      <Menu.Item leftSection={<AssetKindIcon kind="skel" size={13} />} onClick={() => startCreate(dirPath, 'skel')}>新建骨架 (.skel)</Menu.Item>
      <Menu.Item leftSection={<AssetKindIcon kind="anim" size={13} />} onClick={() => startCreate(dirPath, 'anim')}>新建动画 (.anim)</Menu.Item>
      <Menu.Item leftSection={<AssetKindIcon kind="timeline" size={13} />} onClick={() => startCreate(dirPath, 'timeline')}>新建时间轴 (.timeline)</Menu.Item>
      {node && !node.isDir && (
        <>
          <Menu.Divider />
          <Menu.Item leftSection={<Pencil size={13} />} onClick={() => startRename(node)}>重命名</Menu.Item>
          <Menu.Item color="red" leftSection={<Trash2 size={13} />} onClick={() => startDelete(node)}>删除</Menu.Item>
        </>
      )}
      <Menu.Divider />
      <Menu.Item leftSection={<RefreshCw size={13} />} onClick={() => { setCtxMenu(null); void refreshTree(); }}>刷新资产树</Menu.Item>
    </>
  );

  const renderNodes = (nodes: AssetTreeNode[], depth: number) =>
    nodes.map((node) => {
      const isOpen = normalizedQuery ? true : (expanded[node.path] ?? (isKindFiltered || depth < 2));
      const isActive = !node.isDir && node.path === activeAssetPath;
      const targetDir = node.isDir ? node.path : parentDirOf(node.path);

      return (
        <div key={node.path}>
          <div
            className={`tree-row${isActive ? ' active' : ''}`}
            style={{ paddingLeft: 6 + depth * INDENT_PX }}
            onClick={() => void handleOpen(node)}
            onContextMenu={(e) => { e.preventDefault(); e.stopPropagation(); setCtxMenu({ x: Math.max(1, e.clientX), y: Math.max(1, e.clientY), node }); }}
            title={node.path}
          >
            {Array.from({ length: depth }, (_, i) => (
              <span key={i} className="tree-guide" style={{ left: 12 + i * INDENT_PX }} />
            ))}
            <span style={{ width: 14, display: 'inline-flex', justifyContent: 'center', flexShrink: 0 }}>
              {node.isDir ? (isOpen ? <ChevronDown size={12} /> : <ChevronRight size={12} />) : null}
            </span>
            <AssetIcon node={node} open={isOpen} />
            <span className="tree-label">{node.name}</span>
            <span className="tree-actions" onClick={(e) => e.stopPropagation()}>
              <Menu position="bottom-end" offset={2} width={180}>
                <Menu.Target>
                  <ActionIcon variant="subtle" color="gray" w={18} h={18} aria-label="资产操作">
                    <MoreHorizontal size={12} />
                  </ActionIcon>
                </Menu.Target>
                <Menu.Dropdown>{renderMenuItems(node, targetDir)}</Menu.Dropdown>
              </Menu>
            </span>
          </div>
          {node.isDir && isOpen && node.children && renderNodes(node.children, depth + 1)}
        </div>
      );
    });

  const ctxDir = ctxMenu?.node ? (ctxMenu.node.isDir ? ctxMenu.node.path : parentDirOf(ctxMenu.node.path)) : 'Animation';

  return (
    <div className="panel" onContextMenu={(e) => { e.preventDefault(); setCtxMenu({ x: Math.max(1, e.clientX), y: Math.max(1, e.clientY), node: null }); }}>
      <div className="panel-toolbar">
        <TextInput
          style={{ flex: 1, minWidth: 0 }}
          placeholder="过滤资产..."
          value={query}
          onChange={(e) => setQuery(e.currentTarget.value)}
          leftSection={<Search size={12} color="var(--text-dim)" />}
          leftSectionWidth={26}
          rightSection={query ? (
            <ActionIcon variant="subtle" color="gray" w={18} h={18} onClick={() => setQuery('')} aria-label="清除搜索">
              <X size={11} />
            </ActionIcon>
          ) : null}
          rightSectionWidth={22}
        />
        <Popover opened={filterOpen} onChange={setFilterOpen} position="bottom-end" offset={4} width={196} shadow="sm" withinPortal>
          <Popover.Target>
            <Tooltip
              label={isKindFiltered ? `按资产类型过滤（已选 ${selectedKinds.length} 项）` : '按资产类型过滤（全部）'}
              disabled={filterOpen}
            >
              <ActionIcon
                variant={isKindFiltered ? 'light' : 'default'}
                color={isKindFiltered ? 'indigo' : undefined}
                className="asset-filter-btn"
                data-filtered={isKindFiltered ? 'true' : undefined}
                onClick={() => setFilterOpen((o) => !o)}
                aria-label="按资产类型过滤"
              >
                <Filter size={12} />
                {isKindFiltered && <span className="asset-filter-badge">{selectedKinds.length}</span>}
              </ActionIcon>
            </Tooltip>
          </Popover.Target>
          <Popover.Dropdown p={6}>
            <Stack gap={4}>
              <Group justify="space-between" align="center" px={4} gap={4}>
                <Text size="xs" fw={600} c="dimmed" style={{ fontSize: 11 }}>类型过滤</Text>
                <Group gap={2}>
                  <Button
                    variant="subtle"
                    color="indigo"
                    size="compact-xs"
                    px={5}
                    h={18}
                    styles={{ label: { fontSize: 10.5 } }}
                    disabled={selectedKinds.length === ASSET_FILTER_ITEMS.length}
                    onClick={() => setSelectedKinds(ASSET_FILTER_ITEMS.map((item) => item.kind))}
                  >
                    全选
                  </Button>
                  <Button
                    variant="subtle"
                    color="gray"
                    size="compact-xs"
                    px={5}
                    h={18}
                    styles={{ label: { fontSize: 10.5 } }}
                    disabled={selectedKinds.length === 0}
                    onClick={() => setSelectedKinds([])}
                  >
                    清空
                  </Button>
                </Group>
              </Group>
              <Divider />
              <Stack gap={2}>
                {ASSET_FILTER_ITEMS.map((item) => {
                  const checked = selectedKinds.includes(item.kind);
                  return (
                    <button
                      key={item.kind}
                      type="button"
                      className="asset-filter-item"
                      data-checked={checked ? 'true' : undefined}
                      onClick={() => toggleKind(item.kind)}
                    >
                      <Checkbox
                        size="xs"
                        color="indigo"
                        checked={checked}
                        onChange={() => {}}
                        tabIndex={-1}
                        style={{ pointerEvents: 'none' }}
                      />
                      <AssetKindIcon kind={item.kind} size={13} />
                      <span className="asset-filter-item-label">{item.label}</span>
                    </button>
                  );
                })}
              </Stack>
              <Text size="xs" c="dimmed" px={4} style={{ fontSize: 10 }}>
                {isKindFiltered ? `仅显示已选 ${selectedKinds.length} 类资产` : '未限定类型（显示全部）'}
              </Text>
            </Stack>
          </Popover.Dropdown>
        </Popover>
        <Tooltip label="新建资产">
          <ActionIcon variant="default" onClick={() => startCreate('Animation', defaultCreateKind)} aria-label="新建资产">
            <Plus size={13} />
          </ActionIcon>
        </Tooltip>
        <Tooltip label="刷新资产树">
          <ActionIcon variant="default" onClick={() => void refreshTree()} loading={treeLoading} aria-label="刷新资产树">
            <RefreshCw size={12} />
          </ActionIcon>
        </Tooltip>
      </div>

      <ScrollArea style={{ flex: 1, minHeight: 0 }} offsetScrollbars={false}>
        <div style={{ padding: '4px 0', minWidth: 0 }}>
          {visibleTree.length === 0 ? (
            <div className="panel-empty">
              <Text size="xs" c="dimmed">{treeLoading ? '加载中...' : '暂无匹配资产'}</Text>
              {!treeLoading && (
                <Group gap={6}>
                  {(query || isKindFiltered) && (
                    <Button variant="default" onClick={() => { setQuery(''); setSelectedKinds([]); }}>
                      重置过滤
                    </Button>
                  )}
                  <Button
                    variant="default"
                    leftSection={<Plus size={12} />}
                    onClick={() => startCreate('Animation', defaultCreateKind)}
                  >
                    新建资产
                  </Button>
                </Group>
              )}
            </div>
          ) : renderNodes(visibleTree, 0)}
        </div>
      </ScrollArea>

      {/* Mount context menu in body Portal so Dockview's contain: layout does not offset fixed anchor coordinates. */}
      <Portal>
        <Menu
          opened={ctxMenu !== null}
          onChange={(open) => { if (!open) setCtxMenu(null); }}
          position="bottom-start"
          offset={0}
          floatingStrategy="fixed"
          width={186}
          withinPortal
          zIndex={1400}
          middlewares={{ flip: true, shift: { crossAxis: true, padding: 8 } }}
        >
          <Menu.Target>
            <div style={{ position: 'fixed', left: ctxMenu?.x ?? -9999, top: ctxMenu?.y ?? -9999, width: 0, height: 0, pointerEvents: 'none' }} />
          </Menu.Target>
          <Menu.Dropdown>{renderMenuItems(ctxMenu?.node ?? null, ctxDir)}</Menu.Dropdown>
        </Menu>
      </Portal>

      <Modal
        opened={modal !== null}
        onClose={() => setModal(null)}
        title={modal?.mode === 'create' ? '新建资产' : modal?.mode === 'rename' ? '重命名资产' : '确认删除资产'}
        size={360}
      >
        {modal?.mode === 'create' && (
          <Stack gap="sm">
            <TextInput
              label="目标目录"
              styles={{ input: { fontFamily: 'var(--font-mono)' } }}
              value={modal.dirPath}
              onChange={(e) => setModal({ ...modal, dirPath: e.currentTarget.value })}
            />
            <Select
              label="资产类型"
              data={KIND_OPTIONS}
              allowDeselect={false}
              value={modal.kind}
              onChange={(val) => {
                if (!val) return;
                const nextKind = val as AssetKind;
                setModal((prev) => prev && prev.mode === 'create' ? {
                  ...prev,
                  kind: nextKind,
                  name: prev.name === `New_${prev.kind}` ? `New_${nextKind}` : prev.name,
                  template: 'empty',
                } : prev);
              }}
            />
            <TextInput
              label="文件名"
              data-autofocus
              value={modal.name}
              onChange={(e) => setModal({ ...modal, name: e.currentTarget.value })}
              onKeyDown={(e) => { if (e.key === 'Enter') void submitModal(); }}
              rightSection={<Text size="xs" ff="monospace" c="dimmed" pr={6}>.{modal.kind}</Text>}
              rightSectionWidth={64}
            />
            {modal.kind !== 'timeline' && (
              <Select
                label="模板"
                data={TEMPLATE_OPTIONS}
                allowDeselect={false}
                value={modal.template}
                onChange={(val) => { if (val) setModal({ ...modal, template: val as AssetTemplate }); }}
              />
            )}
            <Group justify="flex-end" gap={6} mt={4}>
              <Button variant="default" onClick={() => setModal(null)}>取消</Button>
              <Button variant="filled" color="indigo" disabled={!modal.name.trim()} onClick={() => void submitModal()}>创建</Button>
            </Group>
          </Stack>
        )}

        {modal?.mode === 'rename' && (
          <Stack gap="sm">
            <Text size="xs" c="dimmed">原路径：<Text span ff="monospace" fw={500} style={{ color: 'var(--text)' }}>{modal.node.path}</Text></Text>
            <TextInput
              label="新文件名"
              data-autofocus
              value={modal.nextName}
              onChange={(e) => setModal({ ...modal, nextName: e.currentTarget.value })}
              onKeyDown={(e) => { if (e.key === 'Enter') void submitModal(); }}
            />
            <Group justify="flex-end" gap={6} mt={4}>
              <Button variant="default" onClick={() => setModal(null)}>取消</Button>
              <Button variant="filled" color="indigo" disabled={!modal.nextName.trim()} onClick={() => void submitModal()}>确定</Button>
            </Group>
          </Stack>
        )}

        {modal?.mode === 'delete' && (
          <Stack gap="sm">
            <Text size="xs">确定要永久删除以下资产吗？此操作无法撤销。</Text>
            <Text size="xs" ff="monospace" c="red.7" p={8} style={{ background: '#FFEBEE', borderRadius: 4, border: '1px solid #EF9A9A', wordBreak: 'break-all' }}>
              {modal.node.path}
            </Text>
            <Group justify="flex-end" gap={6} mt={4}>
              <Button variant="default" onClick={() => setModal(null)}>取消</Button>
              <Button variant="filled" color="red" onClick={() => void submitModal()}>确认删除</Button>
            </Group>
          </Stack>
        )}
      </Modal>
    </div>
  );
}
