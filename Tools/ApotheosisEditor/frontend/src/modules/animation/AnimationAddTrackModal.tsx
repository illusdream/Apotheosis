import { useEffect, useMemo, useState } from 'react';
import {
  ActionIcon, Alert, Badge, Button, Checkbox, Collapse, Divider, Group, Modal, ScrollArea, Select, Stack, Text, TextInput, Tooltip,
} from '@mantine/core';
import { Bone, ChevronDown, ChevronRight, Layers, Plus, Search, Sliders, X } from 'lucide-react';
import { selectEffectiveSchemas, useEditorStore } from '../../store/editorStore';
import type { AnimationTrackData, KnownValueType, SkeletonData } from '../../types/assets';
import type { LiveLinkTypeSchema } from '../../types/livelink';
import { trackColor } from './animationEval';

export const VALUE_TYPES: readonly KnownValueType[] = [
  'float', 'angle', 'vec2', 'vec3', 'quat', 'color', 'bool', 'int', 'CompositeArmStretchAmount', 'string',
];

export const QUICK_MENU_PRESETS: Array<{ property: string; type: KnownValueType }> = [
  { property: 'FrontArm.Rotation', type: 'quat' },
  { property: 'Body.Rotation', type: 'quat' },
  { property: 'Head.Rotation', type: 'quat' },
  { property: 'Root.Scale', type: 'vec3' },
  { property: 'FrontArmStretch', type: 'CompositeArmStretchAmount' },
];

export interface TrackAddRequest {
  property: string;
  type: KnownValueType;
}

interface TrackCandidateItem {
  property: string;
  type: KnownValueType;
  displayName?: string;
}

interface TrackGroupEntry {
  key: string;
  label: string;
  subtitle?: string;
  items: TrackCandidateItem[];
}

const BONE_CHANNELS: readonly { suffix: string; type: KnownValueType }[] = [
  { suffix: 'Position', type: 'vec3' },
  { suffix: 'Rotation', type: 'quat' },
  { suffix: 'Scale', type: 'vec3' },
];

// Fallback binding catalog used only when Live Link has never connected and local cache is empty.
const FALLBACK_VANILLA_PLAYER_SCHEMA: LiveLinkTypeSchema = {
  type: 'Apotheosis.Runtime.Animation.Skeleton.Adapters.VanillaPlayerRig',
  name: 'VanillaPlayerRig',
  properties: [
    { id: 'FrontArmStretch', valueType: 'CompositeArmStretchAmount', canRead: true, canWrite: true },
    { id: 'BackArmStretch', valueType: 'CompositeArmStretchAmount', canRead: true, canWrite: true },
    { id: 'LegFrame', valueType: 'int', canRead: true, canWrite: true },
    { id: 'BodyFrame', valueType: 'int', canRead: true, canWrite: true },
    { id: 'Direction', valueType: 'int', canRead: true, canWrite: true },
  ],
};

export function shortTypeLabel(type: KnownValueType): string {
  return type === 'CompositeArmStretchAmount' ? 'stretch' : type;
}

function formatCacheTime(ts: number | null): string {
  if (!ts) return '已使用本地缓存 Schema';
  try {
    return `缓存时间：${new Date(ts).toLocaleString()}`;
  } catch {
    return '已使用本地缓存 Schema';
  }
}

interface AnimationAddTrackModalProps {
  opened: boolean;
  tracks: readonly AnimationTrackData[];
  skelData: SkeletonData | null;
  onClose: () => void;
  onAddTracks: (items: readonly TrackAddRequest[]) => string | null;
}

export function AnimationAddTrackModal({ opened, tracks, skelData, onClose, onAddTracks }: AnimationAddTrackModalProps) {
  const liveConnState = useEditorStore((s) => s.liveLink.connectionState);
  const liveSchemas = useEditorStore((s) => s.liveLink.schemas);
  const cachedSchemas = useEditorStore((s) => s.cachedSchemas);
  const cachedSchemasAt = useEditorStore((s) => s.cachedSchemasAt);

  const [search, setSearch] = useState('');
  const [selected, setSelected] = useState<Map<string, KnownValueType>>(() => new Map());
  const [collapsedGroups, setCollapsedGroups] = useState<Record<string, boolean>>({});
  const [customOpen, setCustomOpen] = useState(false);
  const [customProp, setCustomProp] = useState('');
  const [customType, setCustomType] = useState<KnownValueType>('float');
  const [customErr, setCustomErr] = useState<string | null>(null);
  const [customNotice, setCustomNotice] = useState<string | null>(null);

  useEffect(() => {
    if (!opened) return;
    setSearch('');
    setSelected(new Map());
    setCollapsedGroups({});
    setCustomOpen(false);
    setCustomProp('');
    setCustomType('float');
    setCustomErr(null);
    setCustomNotice(null);
  }, [opened]);

  const existingSet = useMemo(() => new Set(tracks.map((t) => t.property)), [tracks]);

  const effectiveSchemaInfo = useMemo(
    () => selectEffectiveSchemas({
      liveLink: { connectionState: liveConnState, schemas: liveSchemas },
      cachedSchemas,
      cachedSchemasAt,
    }),
    [liveConnState, liveSchemas, cachedSchemas, cachedSchemasAt],
  );

  const normalizedQuery = search.trim().toLowerCase();

  // Group 1: Skeleton bones (.skel) -> 3 channels per bone.
  const boneGroups = useMemo<TrackGroupEntry[]>(() => {
    if (!skelData?.Bones?.length) return [];
    const skelNameMatch = Boolean(normalizedQuery && skelData.Name.toLowerCase().includes(normalizedQuery));
    const out: TrackGroupEntry[] = [];
    for (const bone of skelData.Bones) {
      const allChannels: TrackCandidateItem[] = BONE_CHANNELS.map((ch) => ({
        property: `${bone.Name}.${ch.suffix}`,
        type: ch.type,
      }));
      if (!normalizedQuery || skelNameMatch || bone.Name.toLowerCase().includes(normalizedQuery)) {
        out.push({ key: `bone:${bone.Name}`, label: bone.Name, items: allChannels });
      } else {
        const matched = allChannels.filter(
          (ch) => ch.property.toLowerCase().includes(normalizedQuery) || ch.type.toLowerCase().includes(normalizedQuery),
        );
        if (matched.length > 0) out.push({ key: `bone:${bone.Name}`, label: bone.Name, items: matched });
      }
    }
    return out;
  }, [skelData, normalizedQuery]);

  // Group 2: Binding classes from online schemas, offline cached schemas, or VanillaPlayerRig fallback.
  const bindingGroups = useMemo<TrackGroupEntry[]>(() => {
    const rawSchemas = effectiveSchemaInfo.schemas.length > 0 ? effectiveSchemaInfo.schemas : [FALLBACK_VANILLA_PLAYER_SCHEMA];
    const out: TrackGroupEntry[] = [];
    for (const schema of rawSchemas) {
      const seenProps = new Set<string>();
      const writable: TrackCandidateItem[] = [];
      for (const p of schema.properties) {
        if (p.canWrite === false || seenProps.has(p.id)) continue;
        seenProps.add(p.id);
        writable.push({ property: p.id, type: p.valueType as KnownValueType });
      }
      if (writable.length === 0) continue;

      const classMatch = Boolean(
        normalizedQuery
        && (schema.name.toLowerCase().includes(normalizedQuery) || schema.type.toLowerCase().includes(normalizedQuery)),
      );
      if (!normalizedQuery || classMatch) {
        out.push({ key: `class:${schema.type || schema.name}`, label: schema.name, subtitle: schema.type, items: writable });
      } else {
        const matched = writable.filter(
          (p) => p.property.toLowerCase().includes(normalizedQuery) || p.type.toLowerCase().includes(normalizedQuery),
        );
        if (matched.length > 0) {
          out.push({ key: `class:${schema.type || schema.name}`, label: schema.name, subtitle: schema.type, items: matched });
        }
      }
    }
    return out;
  }, [effectiveSchemaInfo.schemas, normalizedQuery]);

  const toggleItem = (property: string, type: KnownValueType) => {
    if (existingSet.has(property)) return;
    setSelected((prev) => {
      const next = new Map(prev);
      if (next.has(property)) next.delete(property);
      else next.set(property, type);
      return next;
    });
  };

  const toggleGroupSelection = (items: readonly TrackCandidateItem[]) => {
    const selectable = items.filter((it) => !existingSet.has(it.property));
    if (selectable.length === 0) return;
    setSelected((prev) => {
      const allSelected = selectable.every((it) => prev.has(it.property));
      const next = new Map(prev);
      if (allSelected) {
        for (const it of selectable) next.delete(it.property);
      } else {
        for (const it of selectable) next.set(it.property, it.type);
      }
      return next;
    });
  };

  const toggleCollapse = (groupKey: string) => {
    setCollapsedGroups((prev) => ({ ...prev, [groupKey]: !prev[groupKey] }));
  };

  const submitBatch = () => {
    if (selected.size === 0) return;
    const list: TrackAddRequest[] = [];
    for (const [property, type] of selected.entries()) {
      if (!existingSet.has(property)) list.push({ property, type });
    }
    if (list.length === 0) return;
    const err = onAddTracks(list);
    if (!err) onClose();
  };

  const submitCustomSingle = () => {
    const clean = customProp.trim();
    if (!clean) {
      setCustomErr('请输入属性 ID');
      return;
    }
    if (existingSet.has(clean)) {
      setCustomErr(`轨道 ${clean} 已存在`);
      return;
    }
    const err = onAddTracks([{ property: clean, type: customType }]);
    if (err) {
      setCustomErr(err);
      return;
    }
    setCustomProp('');
    setCustomErr(null);
    if (selected.size === 0) {
      onClose();
    } else {
      setSelected((prev) => {
        if (!prev.has(clean)) return prev;
        const next = new Map(prev);
        next.delete(clean);
        return next;
      });
      setCustomNotice(`已添加 ${clean}`);
    }
  };

  const renderGroup = (group: TrackGroupEntry, icon: 'bone' | 'class') => {
    const isCollapsed = normalizedQuery ? false : Boolean(collapsedGroups[group.key]);
    const selectable = group.items.filter((it) => !existingSet.has(it.property));
    const allExisting = selectable.length === 0;
    const selectedInGroup = selectable.filter((it) => selected.has(it.property)).length;
    const allChecked = allExisting || (selectable.length > 0 && selectedInGroup === selectable.length);
    const indeterminate = !allExisting && selectedInGroup > 0 && selectedInGroup < selectable.length;

    return (
      <div key={group.key} className="add-track-group">
        <div className="add-track-group-head" onClick={() => toggleCollapse(group.key)}>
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
              onChange={() => toggleGroupSelection(group.items)}
              aria-label={`全选 ${group.label}`}
            />
          </span>
          {icon === 'bone'
            ? <Bone size={12} color="#3F51B5" style={{ flexShrink: 0 }} />
            : <Layers size={12} color="#009688" style={{ flexShrink: 0 }} />}
          <span className="add-track-group-name" title={group.subtitle || group.label}>
            {group.label}
          </span>
          <span className="add-track-group-meta">
            {allExisting
              ? '已全部添加'
              : selectedInGroup > 0
                ? `已选 ${selectedInGroup}/${selectable.length}`
                : `${group.items.length} 项`}
          </span>
        </div>

        {!isCollapsed && (
          <div className="add-track-group-body">
            {group.items.map((item) => {
              const exists = existingSet.has(item.property);
              const checked = exists || selected.has(item.property);
              return (
                <button
                  key={item.property}
                  type="button"
                  className="add-track-row"
                  data-existing={exists ? 'true' : undefined}
                  data-selected={!exists && checked ? 'true' : undefined}
                  disabled={exists}
                  onClick={() => toggleItem(item.property, item.type)}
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
                  <span
                    className="add-track-dot"
                    style={{ background: trackColor(item.type) }}
                  />
                  <span className="add-track-prop" title={item.property}>
                    {item.property}
                  </span>
                  {exists && <span className="add-track-added-tag">已添加</span>}
                  <span className="add-track-type-pill" title={item.type}>
                    {shortTypeLabel(item.type)}
                  </span>
                </button>
              );
            })}
          </div>
        )}
      </div>
    );
  };

  const selectedCount = selected.size;
  const schemaBadge = effectiveSchemaInfo.source === 'online'
    ? (
      <Tooltip label="已连接 Live Link，当前展示实时 Schema">
        <Badge size="xs" variant="light" color="teal">在线 Schema</Badge>
      </Tooltip>
    )
    : effectiveSchemaInfo.source === 'cache'
      ? (
        <Tooltip label={formatCacheTime(effectiveSchemaInfo.cachedAt)}>
          <Badge size="xs" variant="light" color="indigo">离线缓存</Badge>
        </Tooltip>
      )
      : (
        <Tooltip label="尚未连接过游戏且无本地缓存，提供 VanillaPlayerRig 5 项离散属性保底">
          <Badge size="xs" variant="light" color="gray">离线保底</Badge>
        </Tooltip>
      );

  const hasAnyMatches = boneGroups.length > 0 || bindingGroups.length > 0;

  return (
    <Modal
      opened={opened}
      onClose={onClose}
      title={(
        <Group gap={8} align="center" wrap="nowrap">
          <span>添加动画属性轨道</span>
          {schemaBadge}
        </Group>
      )}
      size={520}
    >
      <Stack gap={8}>
        <TextInput
          placeholder="搜索类名、骨骼名或属性名..."
          data-autofocus
          value={search}
          onChange={(e) => setSearch(e.currentTarget.value)}
          leftSection={<Search size={12} color="var(--text-dim)" />}
          leftSectionWidth={26}
          rightSection={search ? (
            <ActionIcon variant="subtle" color="gray" w={18} h={18} onClick={() => setSearch('')} aria-label="清除搜索">
              <X size={11} />
            </ActionIcon>
          ) : null}
          rightSectionWidth={22}
        />

        <ScrollArea.Autosize mah={360} type="auto" offsetScrollbars>
          <Stack gap={10} pr={2}>
            {/* Group 1: Associated Skeleton (.skel) */}
            {skelData && skelData.Bones.length > 0 && boneGroups.length > 0 && (
              <div className="add-track-section">
                <div className="add-track-section-head">
                  <Group gap={5} wrap="nowrap">
                    <Bone size={12} color="#3F51B5" />
                    <Text size="xs" fw={600} c="dimmed">当前关联骨架 ({skelData.Name})</Text>
                  </Group>
                  <Text size="xs" ff="monospace" c="dimmed" style={{ fontSize: 10.5 }}>
                    {boneGroups.length} 根骨骼
                  </Text>
                </div>
                <Stack gap={4}>
                  {boneGroups.map((g) => renderGroup(g, 'bone'))}
                </Stack>
              </div>
            )}

            {/* Group 2: Binding Class Directory */}
            {bindingGroups.length > 0 && (
              <div className="add-track-section">
                <div className="add-track-section-head">
                  <Group gap={6} wrap="nowrap">
                    <Layers size={12} color="#009688" />
                    <Text size="xs" fw={600} c="dimmed">Binding 类目录</Text>
                  </Group>
                  <Text size="xs" ff="monospace" c="dimmed" style={{ fontSize: 10.5 }}>
                    {bindingGroups.length} 个类
                  </Text>
                </div>
                <Stack gap={4}>
                  {bindingGroups.map((g) => renderGroup(g, 'class'))}
                </Stack>
              </div>
            )}

            {!hasAnyMatches && (
              <div className="panel-empty" style={{ padding: '24px 12px' }}>
                <Text size="xs" c="dimmed">无匹配「{search}」的骨骼或属性</Text>
                <Button variant="default" size="xs" onClick={() => setSearch('')}>清除搜索</Button>
              </div>
            )}
          </Stack>
        </ScrollArea.Autosize>

        <Divider />

        {/* Group 3: Collapsible Custom Manual Entry */}
        <div className="add-track-custom">
          <button
            type="button"
            className="add-track-custom-toggle"
            onClick={() => setCustomOpen((o) => !o)}
          >
            {customOpen ? <ChevronDown size={12} /> : <ChevronRight size={12} />}
            <Sliders size={11.5} color="var(--text-muted)" />
            <span>自定义手填属性</span>
            <span className="add-track-custom-hint">动态材质参数等非预注册属性</span>
          </button>

          <Collapse in={customOpen}>
            <Stack gap={6} pt={6}>
              <Group gap={6} wrap="nowrap" align="center">
                <TextInput
                  style={{ flex: 1, minWidth: 0 }}
                  placeholder="属性 ID，例如 Mat.GlowIntensity"
                  value={customProp}
                  styles={{ input: { fontFamily: 'var(--font-mono)' } }}
                  onChange={(e) => { setCustomProp(e.currentTarget.value); setCustomErr(null); setCustomNotice(null); }}
                  onKeyDown={(e) => { if (e.key === 'Enter') submitCustomSingle(); }}
                />
                <Select
                  w={144}
                  allowDeselect={false}
                  data={VALUE_TYPES.map((vt) => ({ value: vt, label: shortTypeLabel(vt) }))}
                  value={customType}
                  styles={{ input: { fontFamily: 'var(--font-mono)' } }}
                  comboboxProps={{ zIndex: 1400 }}
                  onChange={(val) => { if (val) setCustomType(val as KnownValueType); }}
                />
                <Button
                  variant="light"
                  color="indigo"
                  leftSection={<Plus size={12} />}
                  onClick={submitCustomSingle}
                >
                  添加
                </Button>
              </Group>
              {customErr && (
                <Alert color="red" variant="light" py={4} px={8}>
                  <Text size="xs" c="red.8">{customErr}</Text>
                </Alert>
              )}
              {customNotice && (
                <Text size="xs" c="teal.7" ff="monospace">{customNotice}</Text>
              )}
            </Stack>
          </Collapse>
        </div>

        <Group justify="space-between" align="center" pt={4}>
          <div>
            {selectedCount > 0 && (
              <Button variant="subtle" color="gray" size="xs" px={6} onClick={() => setSelected(new Map())}>
                清空已选 ({selectedCount})
              </Button>
            )}
          </div>
          <Group gap={6}>
            <Button variant="default" onClick={onClose}>取消</Button>
            <Button variant="filled" color="indigo" disabled={selectedCount === 0} onClick={submitBatch}>
              加入选中 ({selectedCount} 条)
            </Button>
          </Group>
        </Group>
      </Stack>
    </Modal>
  );
}
