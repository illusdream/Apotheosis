import { useEffect, useMemo, useState } from 'react';
import {
  ActionIcon, Alert, Button, Checkbox, Collapse, Divider, Group, Modal, ScrollArea, Select, Stack, Text, TextInput,
} from '@mantine/core';
import { Bone, ChevronDown, ChevronRight, Layers, Plus, Search, Sliders, X } from 'lucide-react';
import {
  buildPropertyHostEntries, filterPropertyHostEntries, PropertyPickerTree, renderSchemaStatusBadge,
  shortPropertyTypeLabel, type PropertyHostEntry, type PropertyPickerItem, type PropertySelectionValue,
} from '../../components/PropertyPickerTree';
import { useEditorStore } from '../../store/editorStore';
import type { AnimationTrackData, KnownValueType, SkeletonData } from '../../types/assets';
import { trackColor } from './animationEval';

export const VALUE_TYPES: readonly KnownValueType[] = [
  'float', 'angle', 'vec2', 'vec3', 'vec4', 'quat', 'color', 'bool', 'int', 'CompositeArmStretchAmount', 'string',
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

interface BoneGroupEntry {
  key: string;
  label: string;
  items: PropertyPickerItem[];
}

const BONE_CHANNELS: readonly { suffix: string; type: KnownValueType }[] = [
  { suffix: 'Position', type: 'vec3' },
  { suffix: 'Rotation', type: 'quat' },
  { suffix: 'Scale', type: 'vec3' },
];

interface AnimationAddTrackModalProps {
  opened: boolean;
  tracks: readonly AnimationTrackData[];
  skelData: SkeletonData | null;
  onClose: () => void;
  onAddTracks: (items: readonly TrackAddRequest[]) => string | null;
}

export function AnimationAddTrackModal({ opened, tracks, skelData, onClose, onAddTracks }: AnimationAddTrackModalProps) {
  const timelineSchemaSnap = useEditorStore((s) => s.timelineSchema.snapshot);
  const timelineSchemaLoading = useEditorStore((s) => s.timelineSchema.loading);
  const timelineSchemaError = useEditorStore((s) => s.timelineSchema.error);
  const editorSchema = timelineSchemaSnap?.status === 'ready' ? timelineSchemaSnap.schema : null;
  const isInitialLoading = !editorSchema && (timelineSchemaLoading || (!timelineSchemaSnap && !timelineSchemaError));

  const [search, setSearch] = useState('');
  const [selected, setSelected] = useState<Map<string, PropertySelectionValue>>(() => new Map());
  const [collapsedNodes, setCollapsedNodes] = useState<Record<string, boolean>>({});
  const [customOpen, setCustomOpen] = useState(false);
  const [customProp, setCustomProp] = useState('');
  const [customType, setCustomType] = useState<KnownValueType>('float');
  const [customErr, setCustomErr] = useState<string | null>(null);
  const [customNotice, setCustomNotice] = useState<string | null>(null);

  useEffect(() => {
    if (!opened) return;
    setSearch('');
    setSelected(new Map());
    setCollapsedNodes({});
    setCustomOpen(false);
    setCustomProp('');
    setCustomType('float');
    setCustomErr(null);
    setCustomNotice(null);
    const { timelineSchema, loadTimelineSchema } = useEditorStore.getState();
    if (!timelineSchema.loading && (!timelineSchema.snapshot || timelineSchema.snapshot.status !== 'ready')) {
      void loadTimelineSchema();
    }
  }, [opened]);

  const existingSet = useMemo(() => new Set(tracks.map((t) => t.property)), [tracks]);
  const normalizedQuery = search.trim().toLowerCase();

  // Group 1: Skeleton bones (.skel) -> 3 channels per bone, keyed by `bone:${boneName}.${channel}`.
  const allBoneGroups = useMemo<BoneGroupEntry[]>(() => {
    if (!skelData?.Bones?.length) return [];
    return skelData.Bones.map((bone) => ({
      key: `bone:${bone.Name}`,
      label: bone.Name,
      items: BONE_CHANNELS.map((ch) => {
        const property = `${bone.Name}.${ch.suffix}`;
        return { key: `bone:${property}`, property, valueType: ch.type };
      }),
    }));
  }, [skelData]);

  const filteredBoneGroups = useMemo<BoneGroupEntry[]>(() => {
    if (!normalizedQuery) return allBoneGroups;
    const skelNameMatch = Boolean(skelData?.Name.toLowerCase().includes(normalizedQuery));
    const out: BoneGroupEntry[] = [];
    for (const group of allBoneGroups) {
      if (skelNameMatch || group.label.toLowerCase().includes(normalizedQuery)) {
        out.push(group);
      } else {
        const matched = group.items.filter(
          (ch) => ch.property.toLowerCase().includes(normalizedQuery) || ch.valueType.toLowerCase().includes(normalizedQuery),
        );
        if (matched.length > 0) out.push({ ...group, items: matched });
      }
    }
    return out;
  }, [allBoneGroups, skelData, normalizedQuery]);

  // Group 2: Single source of truth from DLL-reflected editorSchema.properties.
  const allBindingHosts = useMemo<PropertyHostEntry[]>(
    () => buildPropertyHostEntries(editorSchema?.properties ?? []),
    [editorSchema],
  );

  const filteredBindingHosts = useMemo<PropertyHostEntry[]>(
    () => filterPropertyHostEntries(allBindingHosts, normalizedQuery),
    [allBindingHosts, normalizedQuery],
  );

  // Deduplicate selected items in deterministic order: bones first, then binding hosts, skipping existing tracks.
  const dedupedBatch = useMemo<TrackAddRequest[]>(() => {
    const seen = new Set<string>();
    const list: TrackAddRequest[] = [];
    for (const group of allBoneGroups) {
      for (const item of group.items) {
        const picked = selected.get(item.key);
        if (!picked || existingSet.has(picked.property) || seen.has(picked.property)) continue;
        seen.add(picked.property);
        list.push({ property: picked.property, type: picked.valueType });
      }
    }
    for (const host of allBindingHosts) {
      for (const item of host.items) {
        const picked = selected.get(item.key);
        if (!picked || existingSet.has(picked.property) || seen.has(picked.property)) continue;
        seen.add(picked.property);
        list.push({ property: picked.property, type: picked.valueType });
      }
    }
    return list;
  }, [allBoneGroups, allBindingHosts, selected, existingSet]);

  const toggleItem = (item: PropertyPickerItem) => {
    if (existingSet.has(item.property)) return;
    setSelected((prev) => {
      const next = new Map(prev);
      if (next.has(item.key)) next.delete(item.key);
      else next.set(item.key, { property: item.property, valueType: item.valueType });
      return next;
    });
  };

  const toggleItemsSelection = (items: readonly PropertyPickerItem[]) => {
    const selectable = items.filter((it) => !existingSet.has(it.property));
    if (selectable.length === 0) return;
    setSelected((prev) => {
      const allSelected = selectable.every((it) => prev.has(it.key));
      const next = new Map(prev);
      if (allSelected) {
        for (const it of selectable) next.delete(it.key);
      } else {
        for (const it of selectable) next.set(it.key, { property: it.property, valueType: it.valueType });
      }
      return next;
    });
  };

  const toggleCollapse = (nodeKey: string) => {
    setCollapsedNodes((prev) => ({ ...prev, [nodeKey]: !prev[nodeKey] }));
  };

  const submitBatch = () => {
    if (dedupedBatch.length === 0) return;
    const err = onAddTracks(dedupedBatch);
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
    if (dedupedBatch.length === 0) {
      onClose();
    } else {
      setSelected((prev) => {
        const next = new Map(prev);
        for (const [k, v] of next.entries()) {
          if (v.property === clean) next.delete(k);
        }
        return next;
      });
      setCustomNotice(`已添加 ${clean}`);
    }
  };

  const renderBoneGroup = (group: BoneGroupEntry) => {
    const isCollapsed = normalizedQuery ? false : Boolean(collapsedNodes[group.key]);
    const selectable = group.items.filter((it) => !existingSet.has(it.property));
    const allExisting = selectable.length === 0;
    const selectedInGroup = selectable.filter((it) => selected.has(it.key)).length;
    const allChecked = allExisting || (selectable.length > 0 && selectedInGroup === selectable.length);
    const indeterminate = !allExisting && selectedInGroup > 0 && selectedInGroup < selectable.length;

    return (
      <div key={group.key} className="add-track-group">
        <div className="add-track-group-head" onClick={() => { if (!normalizedQuery) toggleCollapse(group.key); }}>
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
              onChange={() => toggleItemsSelection(group.items)}
              aria-label={`全选 ${group.label}`}
            />
          </span>
          <Bone size={12} color="#3F51B5" style={{ flexShrink: 0 }} />
          <span className="add-track-group-name" title={group.label}>{group.label}</span>
          <span className="add-track-group-meta">
            {allExisting ? '已全部添加' : selectedInGroup > 0 ? `已选 ${selectedInGroup}/${selectable.length}` : `${group.items.length} 项`}
          </span>
        </div>

        {!isCollapsed && (
          <div className="add-track-group-body">
            {group.items.map((item) => {
              const exists = existingSet.has(item.property);
              const checked = exists || selected.has(item.key);
              return (
                <button
                  key={item.key}
                  type="button"
                  className="add-track-row"
                  data-existing={exists ? 'true' : undefined}
                  data-selected={!exists && checked ? 'true' : undefined}
                  disabled={exists}
                  onClick={() => toggleItem(item)}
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
                  <span className="add-track-dot" style={{ background: trackColor(item.valueType) }} />
                  <span className="add-track-prop" title={item.property}>{item.property}</span>
                  {exists && <span className="add-track-added-tag">已添加</span>}
                  <span className="add-track-type-pill" title={item.valueType}>{shortPropertyTypeLabel(item.valueType)}</span>
                </button>
              );
            })}
          </div>
        )}
      </div>
    );
  };

  const hasAnyMatches = filteredBoneGroups.length > 0 || filteredBindingHosts.length > 0;

  return (
    <Modal
      opened={opened}
      onClose={onClose}
      title={(
        <Group gap={8} align="center" wrap="nowrap">
          <span>添加动画属性轨道</span>
          {renderSchemaStatusBadge(Boolean(editorSchema), isInitialLoading, timelineSchemaSnap?.generatedAtUtc)}
        </Group>
      )}
      size={520}
    >
      <Stack gap={8}>
        <TextInput
          placeholder="搜索模块、类名、骨骼名或属性名..."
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
            {skelData && skelData.Bones.length > 0 && filteredBoneGroups.length > 0 && (
              <div className="add-track-section">
                <div className="add-track-section-head">
                  <Group gap={5} wrap="nowrap">
                    <Bone size={12} color="#3F51B5" />
                    <Text size="xs" fw={600} c="dimmed">当前关联骨架 ({skelData.Name})</Text>
                  </Group>
                  <Text size="xs" ff="monospace" c="dimmed" style={{ fontSize: 10.5 }}>
                    {filteredBoneGroups.length} 根骨骼
                  </Text>
                </div>
                <Stack gap={4}>
                  {filteredBoneGroups.map(renderBoneGroup)}
                </Stack>
              </div>
            )}

            {/* Group 2: Binding Class Directory (Module Folder Tree) */}
            {filteredBindingHosts.length > 0 && (
              <div className="add-track-section">
                <div className="add-track-section-head">
                  <Group gap={6} wrap="nowrap">
                    <Layers size={12} color="#009688" />
                    <Text size="xs" fw={600} c="dimmed">Binding 类目录</Text>
                  </Group>
                  <Text size="xs" ff="monospace" c="dimmed" style={{ fontSize: 10.5 }}>
                    {filteredBindingHosts.length} 个类
                  </Text>
                </div>
                <PropertyPickerTree
                  hosts={filteredBindingHosts}
                  existingSet={existingSet}
                  selected={selected}
                  collapsedNodes={collapsedNodes}
                  autoExpand={Boolean(normalizedQuery)}
                  colorForType={trackColor}
                  onToggleCollapse={toggleCollapse}
                  onToggleItem={toggleItem}
                  onToggleHostSelection={(host) => toggleItemsSelection(host.items)}
                />
              </div>
            )}

            {!hasAnyMatches && (
              <div className="panel-empty" style={{ padding: '24px 12px' }}>
                {isInitialLoading && !normalizedQuery ? (
                  <Text size="xs" c="dimmed">加载属性列表中...</Text>
                ) : !editorSchema && !normalizedQuery && filteredBoneGroups.length === 0 ? (
                  <Text size="xs" c="dimmed">
                    {timelineSchemaError
                      ? `Schema 加载失败：${timelineSchemaError}，请先构建主 Mod 后刷新`
                      : `${timelineSchemaSnap?.message ?? '运行时 Schema 未就绪'}，请先构建主 Mod 后刷新，或展开下方自定义手填属性`}
                  </Text>
                ) : normalizedQuery ? (
                  <>
                    <Text size="xs" c="dimmed">无匹配「{search}」的模块、骨骼或属性</Text>
                    <Button variant="default" size="xs" onClick={() => setSearch('')}>清除搜索</Button>
                  </>
                ) : (
                  <Text size="xs" c="dimmed">Schema 中暂无可写属性宿主</Text>
                )}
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
                  data={VALUE_TYPES.map((vt) => ({ value: vt, label: shortPropertyTypeLabel(vt) }))}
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
            {dedupedBatch.length > 0 && (
              <Button variant="subtle" color="gray" size="xs" px={6} onClick={() => setSelected(new Map())}>
                清空已选 ({dedupedBatch.length})
              </Button>
            )}
          </div>
          <Group gap={6}>
            <Button variant="default" onClick={onClose}>取消</Button>
            <Button variant="filled" color="indigo" disabled={dedupedBatch.length === 0} onClick={submitBatch}>
              加入选中 ({dedupedBatch.length} 条)
            </Button>
          </Group>
        </Group>
      </Stack>
    </Modal>
  );
}
