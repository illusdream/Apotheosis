import { useMemo, useState } from 'react';
import { ActionIcon, Button, ScrollArea, Text, TextInput, Tooltip } from '@mantine/core';
import {
  Bone, ChevronDown, ChevronRight, Diamond, Eye, EyeOff, GitBranchPlus, Pencil, Plus, Search, Trash2, X,
} from 'lucide-react';
import { useEditorStore } from '../../store/editorStore';
import type { SkeletonBoneData, SkeletonData, SkeletonSocketData } from '../../types/assets';
import {
  addBoneNode, addSocketNode, deleteSelectedNode, nodeVisKey, renameSkeletonNode,
  useSkeletonStore, type SkeletonNodeRef,
} from './skeletonStore';

interface BoneTreeItem { bone: SkeletonBoneData; children: BoneTreeItem[]; sockets: SkeletonSocketData[]; }

const INDENT_PX = 14;

function buildHierarchy(skel: SkeletonData): { roots: BoneTreeItem[]; orphanSockets: SkeletonSocketData[] } {
  const items = new Map<string, BoneTreeItem>((skel.Bones ?? []).map((bone) => [bone.Name, { bone, children: [], sockets: [] }]));
  const roots: BoneTreeItem[] = [];
  const orphanSockets: SkeletonSocketData[] = [];
  for (const item of items.values()) {
    const p = item.bone.Parent ? items.get(item.bone.Parent) : undefined;
    if (p && p !== item) p.children.push(item); else roots.push(item);
  }
  for (const sock of skel.Sockets ?? []) {
    const host = items.get(sock.Bone);
    if (host) host.sockets.push(sock); else orphanSockets.push(sock);
  }
  return { roots, orphanSockets };
}

function filterTree(items: BoneTreeItem[], q: string): BoneTreeItem[] {
  if (!q) return items;
  const out: BoneTreeItem[] = [];
  for (const item of items) {
    const selfMatch = item.bone.Name.toLowerCase().includes(q);
    const children = filterTree(item.children, q);
    const sockets = selfMatch ? item.sockets : item.sockets.filter((s) => s.Name.toLowerCase().includes(q));
    if (selfMatch || children.length > 0 || sockets.length > 0) {
      out.push({ bone: item.bone, children: selfMatch ? item.children : children, sockets });
    }
  }
  return out;
}

export function SkeletonTreePanel() {
  const activeKind = useEditorStore((s) => s.activeKind);
  const document = useEditorStore((s) => s.document);
  const selected = useSkeletonStore((s) => s.selected);
  const hiddenKeys = useSkeletonStore((s) => s.hiddenKeys);
  const selectNode = useSkeletonStore((s) => s.selectNode);
  const setHovered = useSkeletonStore((s) => s.setHovered);
  const toggleHidden = useSkeletonStore((s) => s.toggleHidden);

  const [query, setQuery] = useState('');
  const [collapsed, setCollapsed] = useState<Record<string, boolean>>({});
  const [editing, setEditing] = useState<{ ref: SkeletonNodeRef; draft: string } | null>(null);

  const skel = activeKind === 'skel' && document ? (document as SkeletonData) : null;
  const q = query.trim().toLowerCase();
  const { visibleRoots, visibleOrphans } = useMemo(() => {
    if (!skel) return { visibleRoots: [] as BoneTreeItem[], visibleOrphans: [] as SkeletonSocketData[] };
    const { roots, orphanSockets } = buildHierarchy(skel);
    return {
      visibleRoots: filterTree(roots, q),
      visibleOrphans: q ? orphanSockets.filter((s) => s.Name.toLowerCase().includes(q)) : orphanSockets,
    };
  }, [skel, q]);

  if (!skel) {
    return (
      <div className="panel">
        <div className="panel-empty">
          <Text size="xs" c="dimmed">请先打开一个 .skel 骨架资产</Text>
        </div>
      </div>
    );
  }

  const selectedBoneName = selected?.kind === 'bone' ? selected.name
    : selected?.kind === 'socket' ? (skel.Sockets ?? []).find((s) => s.Name === selected.name)?.Bone ?? null : null;

  const commitRename = () => {
    if (!editing) return;
    renameSkeletonNode(editing.ref, editing.draft);
    setEditing(null);
  };

  const renderRow = (ref: SkeletonNodeRef, depth: number, hasKids: boolean, isOpen: boolean, onToggle?: () => void) => {
    const isSel = selected?.kind === ref.kind && selected.name === ref.name;
    const isHidden = !!hiddenKeys[nodeVisKey(ref.kind, ref.name)];
    const isEditing = editing?.ref.kind === ref.kind && editing.ref.name === ref.name;

    return (
      <div
        key={`${ref.kind}:${ref.name}`}
        className={`tree-row${isSel ? ' active' : ''}`}
        style={{ paddingLeft: 6 + depth * INDENT_PX, opacity: isHidden ? 0.45 : 1, transition: 'opacity 120ms ease' }}
        onClick={(e) => { e.stopPropagation(); selectNode(ref); }}
        onDoubleClick={(e) => { e.stopPropagation(); setEditing({ ref, draft: ref.name }); }}
        onMouseEnter={() => setHovered(ref)}
        onMouseLeave={() => setHovered(null)}
        title={ref.kind === 'bone' ? `骨骼: ${ref.name}` : `挂点: ${ref.name}`}
      >
        {Array.from({ length: depth }, (_, i) => (
          <span key={i} className="tree-guide" style={{ left: 12 + i * INDENT_PX }} />
        ))}
        <span
          style={{ width: 14, display: 'inline-flex', justifyContent: 'center', flexShrink: 0 }}
          onClick={(e) => { if (hasKids && onToggle) { e.stopPropagation(); onToggle(); } }}
        >
          {hasKids ? (isOpen ? <ChevronDown size={12} /> : <ChevronRight size={12} />) : null}
        </span>
        {ref.kind === 'bone'
          ? <Bone size={13} color="#3F51B5" style={{ flexShrink: 0 }} />
          : <Diamond size={12} color="#009688" style={{ flexShrink: 0 }} />}
        {isEditing ? (
          <TextInput
            autoFocus
            style={{ flex: 1, minWidth: 0 }}
            styles={{ input: { height: 20, minHeight: 20, fontSize: 11.5, padding: '0 5px' } }}
            value={editing.draft}
            onClick={(e) => e.stopPropagation()}
            onChange={(e) => setEditing({ ...editing, draft: e.currentTarget.value })}
            onBlur={commitRename}
            onKeyDown={(e) => {
              if (e.key === 'Enter') commitRename();
              else if (e.key === 'Escape') setEditing(null);
            }}
          />
        ) : (
          <span className="tree-label" style={{ color: isSel ? '#1A237E' : undefined, fontWeight: isSel ? 600 : undefined }}>
            {ref.name}
          </span>
        )}
        <span className="tree-actions" onClick={(e) => e.stopPropagation()}>
          <Tooltip label="重命名">
            <ActionIcon variant="subtle" color="gray" w={18} h={18} onClick={() => setEditing({ ref, draft: ref.name })} aria-label="重命名">
              <Pencil size={11} />
            </ActionIcon>
          </Tooltip>
          <Tooltip label="删除">
            <ActionIcon variant="subtle" color="red" w={18} h={18} onClick={() => deleteSelectedNode(ref)} aria-label="删除">
              <Trash2 size={11} />
            </ActionIcon>
          </Tooltip>
        </span>
        <Tooltip label={isHidden ? '显示节点' : '隐藏节点'}>
          <ActionIcon
            variant="subtle"
            color={isHidden ? 'gray' : 'indigo'}
            w={20}
            h={20}
            style={{ flexShrink: 0 }}
            onClick={(e) => { e.stopPropagation(); toggleHidden(ref.kind, ref.name); }}
            aria-label={isHidden ? '显示节点' : '隐藏节点'}
          >
            {isHidden ? <EyeOff size={12} /> : <Eye size={12} />}
          </ActionIcon>
        </Tooltip>
      </div>
    );
  };

  const renderBoneItems = (items: BoneTreeItem[], depth: number) =>
    items.map((item) => {
      const hasKids = item.children.length > 0 || item.sockets.length > 0;
      const isOpen = q ? true : !collapsed[item.bone.Name];
      return (
        <div key={item.bone.Name}>
          {renderRow(
            { kind: 'bone', name: item.bone.Name },
            depth,
            hasKids,
            isOpen,
            () => setCollapsed((p) => ({ ...p, [item.bone.Name]: !p[item.bone.Name] })),
          )}
          {isOpen && (
            <>
              {renderBoneItems(item.children, depth + 1)}
              {item.sockets.map((s) => renderRow({ kind: 'socket', name: s.Name }, depth + 1, false, false))}
            </>
          )}
        </div>
      );
    });

  return (
    <div className="panel" onClick={() => selectNode(null)}>
      <div className="panel-toolbar" onClick={(e) => e.stopPropagation()}>
        <TextInput
          style={{ flex: 1, minWidth: 0 }}
          placeholder="搜索骨骼 / 挂点..."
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
        <Tooltip label="新建根骨骼">
          <ActionIcon variant="default" onClick={() => addBoneNode(null)} aria-label="新建根骨骼">
            <Plus size={12} color="#3F51B5" />
          </ActionIcon>
        </Tooltip>
        <Tooltip label={selectedBoneName ? `在 ${selectedBoneName} 下新建子骨骼` : '新建子骨骼（请先选中骨骼）'}>
          <ActionIcon variant="default" disabled={!selectedBoneName} onClick={() => selectedBoneName && addBoneNode(selectedBoneName)} aria-label="新建子骨骼">
            <GitBranchPlus size={12} color={selectedBoneName ? '#3F51B5' : undefined} />
          </ActionIcon>
        </Tooltip>
        <Tooltip label={selectedBoneName ? `在 ${selectedBoneName} 上新建挂点` : '新建挂点'}>
          <ActionIcon variant="default" disabled={!skel.Bones?.length} onClick={() => addSocketNode(selectedBoneName)} aria-label="新建挂点">
            <Diamond size={12} color={skel.Bones?.length ? '#009688' : undefined} />
          </ActionIcon>
        </Tooltip>
        <Tooltip label="删除选中节点">
          <ActionIcon
            variant={selected ? 'light' : 'default'}
            color={selected ? 'red' : undefined}
            disabled={!selected}
            onClick={() => selected && deleteSelectedNode(selected)}
            aria-label="删除选中节点"
          >
            <Trash2 size={12} />
          </ActionIcon>
        </Tooltip>
      </div>

      <ScrollArea style={{ flex: 1, minHeight: 0 }} offsetScrollbars={false}>
        <div style={{ padding: '4px 0', minWidth: 0 }}>
          {visibleRoots.length === 0 && visibleOrphans.length === 0 ? (
            <div className="panel-empty">
              <Text size="xs" c="dimmed">{q ? '无匹配骨骼或挂点' : '当前骨架暂无骨骼'}</Text>
              {!q && (
                <Button variant="filled" color="indigo" leftSection={<Plus size={12} />} onClick={(e) => { e.stopPropagation(); addBoneNode(null); }}>
                  新建根骨骼
                </Button>
              )}
            </div>
          ) : (
            <>
              {renderBoneItems(visibleRoots, 0)}
              {visibleOrphans.map((s) => renderRow({ kind: 'socket', name: s.Name }, 0, false, false))}
            </>
          )}
        </div>
      </ScrollArea>
    </div>
  );
}
