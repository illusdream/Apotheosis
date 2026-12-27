import { useMemo } from 'react';
import { Badge, Checkbox, Stack, Tooltip } from '@mantine/core';
import { ChevronDown, ChevronRight, Folder, FolderOpen, Layers } from 'lucide-react';
import type { KnownValueType, TimelinePropertyHostSchema } from '../types/assets';

export interface PropertySelectionValue {
  property: string;
  valueType: KnownValueType;
}

export interface PropertyPickerItem {
  key: string;
  property: string;
  valueType: KnownValueType;
  declaringType?: string;
}

export interface PropertyHostEntry {
  key: string;
  fullTypeName: string;
  typeName: string;
  category: string;
  isSlotMatched: boolean;
  items: PropertyPickerItem[];
}

export interface PropertyFolderNode {
  key: string;
  label: string;
  hasSlotMatched: boolean;
  subfolders: PropertyFolderNode[];
  hosts: PropertyHostEntry[];
  hostCount: number;
}

export function propertySelectionKey(hostFullTypeName: string, propertyName: string): string {
  return `${hostFullTypeName}:${propertyName}`;
}

export function shortPropertyTypeLabel(vt: KnownValueType): string {
  return vt === 'CompositeArmStretchAmount' ? 'stretch' : vt;
}

export function defaultPropertyTypeColor(vt: KnownValueType): string {
  switch (vt) {
    case 'float': case 'double': return '#3F51B5';
    case 'angle': return '#009688';
    case 'vec2': case 'vec3': case 'vec4': return '#0288D1';
    case 'quat': case 'transform3d': return '#7E57C2';
    case 'color': return '#E91E63';
    case 'bool': case 'int': return '#F57C00';
    default: return '#546E7A';
  }
}

export function formatSchemaIsoTime(iso: string | null | undefined): string {
  if (!iso) return '已加载主 Mod 运行时反射 Schema';
  try { return `Schema 加载时间：${new Date(iso).toLocaleString()}`; }
  catch { return '已加载主 Mod 运行时反射 Schema'; }
}

export function buildPropertyHostEntries(
  hosts: readonly TimelinePropertyHostSchema[],
  matchTarget?: { matchedFullType?: string | null; rawTarget?: string | null },
): PropertyHostEntry[] {
  const matchedFull = matchTarget?.matchedFullType ?? null;
  const rawTarget = (matchTarget?.rawTarget ?? '').trim();
  const out: PropertyHostEntry[] = [];

  for (const host of hosts) {
    const fullTypeName = host.fullTypeName || host.typeName;
    const seen = new Set<string>();
    const writable: PropertyPickerItem[] = [];
    for (const p of host.properties ?? []) {
      if (p.canWrite === false || seen.has(p.name)) continue;
      seen.add(p.name);
      writable.push({
        key: propertySelectionKey(fullTypeName, p.name),
        property: p.name,
        valueType: p.valueType as KnownValueType,
        declaringType: p.declaringType,
      });
    }
    if (writable.length === 0) continue;

    const isSlotMatched = Boolean(
      (matchedFull && fullTypeName === matchedFull)
      || (rawTarget && (host.typeName === rawTarget || fullTypeName === rawTarget)),
    );
    const category = (host.category ?? '').trim() || 'Other';
    out.push({
      key: `class:${fullTypeName}`,
      fullTypeName,
      typeName: host.typeName,
      category,
      isSlotMatched,
      items: writable,
    });
  }

  return out.sort((a, b) => Number(b.isSlotMatched) - Number(a.isSlotMatched) || a.fullTypeName.localeCompare(b.fullTypeName));
}

export function filterPropertyHostEntries(
  hosts: readonly PropertyHostEntry[],
  normalizedQuery: string,
): PropertyHostEntry[] {
  if (!normalizedQuery) return hosts as PropertyHostEntry[];
  const out: PropertyHostEntry[] = [];
  for (const host of hosts) {
    const folderText = host.category.replace(/\//g, ' / ').toLowerCase();
    const classOrFolderMatch = folderText.includes(normalizedQuery)
      || host.category.toLowerCase().includes(normalizedQuery)
      || host.typeName.toLowerCase().includes(normalizedQuery)
      || host.fullTypeName.toLowerCase().includes(normalizedQuery);
    if (classOrFolderMatch) {
      out.push(host);
    } else {
      const matched = host.items.filter(
        (p) => p.property.toLowerCase().includes(normalizedQuery)
          || p.valueType.toLowerCase().includes(normalizedQuery)
          || (p.declaringType?.toLowerCase().includes(normalizedQuery) ?? false),
      );
      if (matched.length > 0) out.push({ ...host, items: matched });
    }
  }
  return out;
}

export interface CompressedCategoryFolder<T> {
  path: string;
  label: string;
  items: T[];
  subfolders: CompressedCategoryFolder<T>[];
}

interface RawCompressedFolder<T> {
  segment: string;
  path: string;
  children: Map<string, RawCompressedFolder<T>>;
  items: T[];
}

function finalizeCompressedFolder<T>(raw: RawCompressedFolder<T>): CompressedCategoryFolder<T> {
  // Compress single-child folder chains (e.g. Animation / Skeleton / Adapters) when intermediate levels hold no items.
  let cur = raw;
  const labels = [raw.segment];
  while (cur.items.length === 0 && cur.children.size === 1) {
    const onlyChild = cur.children.values().next().value as RawCompressedFolder<T>;
    labels.push(onlyChild.segment);
    cur = onlyChild;
  }

  return {
    path: cur.path,
    label: labels.join(' / '),
    items: cur.items,
    subfolders: Array.from(cur.children.values()).map(finalizeCompressedFolder),
  };
}

/** Group items by '/'-separated category path with single-child intermediate folder compression. */
export function buildCompressedCategoryTree<T>(
  items: readonly T[],
  getCategory: (item: T) => string | null | undefined,
): CompressedCategoryFolder<T>[] {
  const roots = new Map<string, RawCompressedFolder<T>>();
  for (const item of items) {
    const segments = (getCategory(item) ?? '').split('/').map((s) => s.trim()).filter(Boolean);
    const effectiveSegments = segments.length > 0 ? segments : ['Other'];
    let curMap = roots;
    let curNode: RawCompressedFolder<T> | null = null;
    let pathAcc = '';
    for (const seg of effectiveSegments) {
      pathAcc = pathAcc ? `${pathAcc}/${seg}` : seg;
      let next = curMap.get(seg);
      if (!next) {
        next = { segment: seg, path: pathAcc, children: new Map(), items: [] };
        curMap.set(seg, next);
      }
      curNode = next;
      curMap = next.children;
    }
    curNode!.items.push(item);
  }

  return Array.from(roots.values()).map(finalizeCompressedFolder);
}

function toPropertyFolderNode(node: CompressedCategoryFolder<PropertyHostEntry>): PropertyFolderNode {
  const subfolders = node.subfolders
    .map(toPropertyFolderNode)
    .sort((a, b) => Number(b.hasSlotMatched) - Number(a.hasSlotMatched) || a.label.localeCompare(b.label));
  const hosts = node.items.slice().sort(
    (a, b) => Number(b.isSlotMatched) - Number(a.isSlotMatched) || a.typeName.localeCompare(b.typeName),
  );
  const hasSlotMatched = hosts.some((h) => h.isSlotMatched) || subfolders.some((sf) => sf.hasSlotMatched);
  const hostCount = hosts.length + subfolders.reduce((acc, sf) => acc + sf.hostCount, 0);

  return {
    key: `folder:${node.path}`,
    label: node.label,
    hasSlotMatched,
    subfolders,
    hosts,
    hostCount,
  };
}

export function buildCategoryFolderTree(hosts: readonly PropertyHostEntry[]): PropertyFolderNode[] {
  return buildCompressedCategoryTree(hosts, (h) => h.category)
    .map(toPropertyFolderNode)
    .sort((a, b) => Number(b.hasSlotMatched) - Number(a.hasSlotMatched) || a.label.localeCompare(b.label));
}

export function renderSchemaStatusBadge(ready: boolean, loading: boolean, generatedAtUtc?: string | null) {
  if (ready) {
    return <Tooltip label={formatSchemaIsoTime(generatedAtUtc)}><Badge size="xs" variant="light" color="indigo">运行时 Schema</Badge></Tooltip>;
  }
  if (loading) {
    return <Tooltip label="正在加载主 Mod 运行时反射 Schema"><Badge size="xs" variant="light" color="gray">加载中...</Badge></Tooltip>;
  }
  return <Tooltip label="未能加载主 Mod 反射 Schema，请先构建主 Mod 后刷新"><Badge size="xs" variant="light" color="orange">Schema 未就绪</Badge></Tooltip>;
}

interface PropertyPickerTreeProps {
  hosts: readonly PropertyHostEntry[];
  existingSet: ReadonlySet<string>;
  selected: ReadonlyMap<string, PropertySelectionValue>;
  collapsedNodes: Readonly<Record<string, boolean>>;
  autoExpand: boolean;
  flatSingleHost?: boolean;
  colorForType?: (vt: KnownValueType) => string;
  onToggleCollapse: (nodeKey: string) => void;
  onToggleItem: (item: PropertyPickerItem) => void;
  onToggleHostSelection: (host: PropertyHostEntry) => void;
}

export function PropertyPickerTree({
  hosts,
  existingSet,
  selected,
  collapsedNodes,
  autoExpand,
  flatSingleHost = false,
  colorForType = defaultPropertyTypeColor,
  onToggleCollapse,
  onToggleItem,
  onToggleHostSelection,
}: PropertyPickerTreeProps) {
  const folders = useMemo(() => buildCategoryFolderTree(hosts), [hosts]);

  const renderHostCard = (host: PropertyHostEntry) => {
    const isCollapsed = autoExpand ? false : Boolean(collapsedNodes[host.key]);
    const selectable = host.items.filter((it) => !existingSet.has(it.property));
    const allExisting = selectable.length === 0;
    const selectedInHost = selectable.filter((it) => selected.has(it.key)).length;
    const allChecked = allExisting || (selectable.length > 0 && selectedInHost === selectable.length);
    const indeterminate = !allExisting && selectedInHost > 0 && selectedInHost < selectable.length;

    return (
      <div key={host.key} className="add-track-group">
        <div className="add-track-group-head" onClick={() => { if (!autoExpand) onToggleCollapse(host.key); }}>
          <span className="add-track-group-chev">
            {isCollapsed ? <ChevronRight size={12} /> : <ChevronDown size={12} />}
          </span>
          <span onClick={(e) => e.stopPropagation()} style={{ display: 'inline-flex', alignItems: 'center' }}>
            <Checkbox
              size="xs"
              color="indigo"
              checked={allChecked}
              indeterminate={indeterminate}
              disabled={allExisting}
              onChange={() => onToggleHostSelection(host)}
              aria-label={`全选 ${host.typeName}`}
            />
          </span>
          <Layers size={12} color="#009688" style={{ flexShrink: 0 }} />
          <span className="add-track-group-name" title={host.fullTypeName}>{host.typeName}</span>
          {host.isSlotMatched && (
            <Badge size="xs" variant="light" color="teal" px={5}>当前槽位</Badge>
          )}
          <span className="add-track-group-meta">
            {allExisting ? '已全部添加' : selectedInHost > 0 ? `已选 ${selectedInHost}/${selectable.length}` : `${host.items.length} 项`}
          </span>
        </div>

        {!isCollapsed && (
          <div className="add-track-group-body">
            {host.items.map((item) => {
              const exists = existingSet.has(item.property);
              const checked = exists || selected.has(item.key);
              const inheritedFrom = item.declaringType && item.declaringType !== host.typeName ? item.declaringType : null;
              return (
                <button
                  key={item.key}
                  type="button"
                  className="add-track-row"
                  data-existing={exists ? 'true' : undefined}
                  data-selected={!exists && checked ? 'true' : undefined}
                  disabled={exists}
                  onClick={() => onToggleItem(item)}
                >
                  <Checkbox
                    size="xs"
                    color="indigo"
                    checked={checked}
                    disabled={exists}
                    onChange={() => {}}
                    tabIndex={-1}
                    style={{ pointerEvents: 'none' }}
                  />
                  <span className="add-track-dot" style={{ background: colorForType(item.valueType) }} />
                  <span className="add-track-prop" title={item.property}>{item.property}</span>
                  {inheritedFrom && (
                    <span className="add-track-origin-tag" title={`继承自 ${inheritedFrom}`}>
                      ← {inheritedFrom}
                    </span>
                  )}
                  {exists && <span className="add-track-added-tag">已添加</span>}
                  <span className="add-track-type-pill" title={item.valueType}>
                    {shortPropertyTypeLabel(item.valueType)}
                  </span>
                </button>
              );
            })}
          </div>
        )}
      </div>
    );
  };

  const renderFolder = (folder: PropertyFolderNode) => {
    const isCollapsed = autoExpand ? false : Boolean(collapsedNodes[folder.key]);
    return (
      <div key={folder.key} className="add-track-folder">
        <div className="add-track-folder-head" onClick={() => { if (!autoExpand) onToggleCollapse(folder.key); }}>
          <span className="add-track-group-chev">
            {isCollapsed ? <ChevronRight size={12} /> : <ChevronDown size={12} />}
          </span>
          {isCollapsed
            ? <Folder size={12} color="#607D8B" style={{ flexShrink: 0 }} />
            : <FolderOpen size={12} color="#3F51B5" style={{ flexShrink: 0 }} />}
          <span className="add-track-folder-name" title={folder.label}>{folder.label}</span>
          <span className="add-track-group-meta">{folder.hostCount} 类</span>
        </div>

        {!isCollapsed && (
          <div className="add-track-folder-body">
            {folder.hosts.map(renderHostCard)}
            {folder.subfolders.map(renderFolder)}
          </div>
        )}
      </div>
    );
  };

  if (flatSingleHost && hosts.length === 1) {
    return <Stack gap={6}>{renderHostCard(hosts[0])}</Stack>;
  }

  return <Stack gap={6}>{folders.map(renderFolder)}</Stack>;
}
