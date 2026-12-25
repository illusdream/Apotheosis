import { useEffect, useMemo, useState } from 'react';
import {
  ActionIcon, Alert, Badge, Button, Checkbox, Divider, Group, Modal, ScrollArea, Select, Stack, Text, TextInput, Tooltip,
} from '@mantine/core';
import { ChevronDown, ChevronRight, Layers, Plus, Search, X } from 'lucide-react';
import { selectEffectiveSchemas, useEditorStore } from '../../store/editorStore';
import type { KnownValueType, TimelineSlotData } from '../../types/assets';
import type { LiveLinkTypeSchema } from '../../types/livelink';
import {
  editorPropertyHostToLiveLinkSchema, resolveSlotSchema, resolveSlotTargetFullTypeName, VALUE_TYPES,
} from './timelineTypes';

export interface PropertyTrackRequest {
  property: string;
  valueType: KnownValueType;
}

interface PropertyCandidate {
  property: string;
  valueType: KnownValueType;
}

interface ClassGroupEntry {
  key: string;
  label: string;
  subtitle?: string;
  isSlotMatched: boolean;
  items: PropertyCandidate[];
}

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

function shortTypeLabel(vt: KnownValueType): string {
  return vt === 'CompositeArmStretchAmount' ? 'stretch' : vt;
}

function propTypeColor(vt: KnownValueType): string {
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

function formatCacheTime(ts: number | null): string {
  if (!ts) return '已使用本地缓存 Schema';
  try { return `缓存时间：${new Date(ts).toLocaleString()}`; }
  catch { return '已使用本地缓存 Schema'; }
}

function formatIsoTime(iso: string | null | undefined): string {
  if (!iso) return '已加载主 Mod 编译期离线 Schema';
  try { return `编译期 Schema 生成时间：${new Date(iso).toLocaleString()}`; }
  catch { return '已加载主 Mod 编译期离线 Schema'; }
}

const VALUE_TYPE_OPTIONS = VALUE_TYPES.map((vt) => ({ value: vt, label: shortTypeLabel(vt) }));

interface TimelineAddPropertyModalProps {
  opened: boolean;
  slot: TimelineSlotData | null;
  onClose: () => void;
  onAddTracks: (items: readonly PropertyTrackRequest[]) => void;
}

export function TimelineAddPropertyModal({ opened, slot, onClose, onAddTracks }: TimelineAddPropertyModalProps) {
  const liveLink = useEditorStore((s) => s.liveLink);
  const cachedSchemas = useEditorStore((s) => s.cachedSchemas);
  const cachedSchemasAt = useEditorStore((s) => s.cachedSchemasAt);
  const timelineSchemaSnap = useEditorStore((s) => s.timelineSchema.snapshot);
  const editorSchema = timelineSchemaSnap?.status === 'ready' ? timelineSchemaSnap.schema : null;

  const [search, setSearch] = useState('');
  const [selected, setSelected] = useState<Map<string, KnownValueType>>(() => new Map());
  const [collapsedGroups, setCollapsedGroups] = useState<Record<string, boolean>>({});
  const [customProp, setCustomProp] = useState('');
  const [customType, setCustomType] = useState<KnownValueType>('float');
  const [customErr, setCustomErr] = useState<string | null>(null);

  useEffect(() => {
    if (!opened) return;
    setSearch('');
    setSelected(new Map());
    setCollapsedGroups({});
    setCustomProp('');
    setCustomType('float');
    setCustomErr(null);
  }, [opened]);

  const existingSet = useMemo(() => {
    const set = new Set<string>();
    for (const tr of slot?.tracks ?? []) {
      if (tr.kind === 'property' && tr.property) set.add(tr.property);
    }
    return set;
  }, [slot]);

  const slotSchemaInfo = useMemo(
    () => (slot ? resolveSlotSchema(slot, liveLink, editorSchema, cachedSchemas) : { targetId: null, schema: null, writableProps: [], source: 'none' as const }),
    [slot, liveLink, editorSchema, cachedSchemas],
  );

  const effectiveSchemaInfo = useMemo(
    () => selectEffectiveSchemas({
      liveLink: { connectionState: liveLink.connectionState, schemas: liveLink.schemas },
      cachedSchemas,
      cachedSchemasAt,
    }),
    [liveLink.connectionState, liveLink.schemas, cachedSchemas, cachedSchemasAt],
  );

  const mergedSchemaInfo = useMemo<{
    schemas: LiveLinkTypeSchema[];
    mode: 'online' | 'editor' | 'cache' | 'fallback';
  }>(() => {
    const editorConverted = (editorSchema?.properties ?? []).map(editorPropertyHostToLiveLinkSchema);

    if (effectiveSchemaInfo.source === 'online') {
      // Merge online LiveLink schemas (priority) with compile-time offline schemas by full type name / simple name
      const byType = new Map<string, LiveLinkTypeSchema>();
      const seenNames = new Set<string>();
      for (const s of effectiveSchemaInfo.schemas) {
        byType.set(s.type || s.name, s);
        seenNames.add(s.name);
      }
      for (const s of editorConverted) {
        const key = s.type || s.name;
        if (!byType.has(key) && !seenNames.has(s.name)) byType.set(key, s);
      }
      return { schemas: Array.from(byType.values()), mode: 'online' };
    }

    if (editorConverted.length > 0) {
      return { schemas: editorConverted, mode: 'editor' };
    }

    if (effectiveSchemaInfo.source === 'cache' && effectiveSchemaInfo.schemas.length > 0) {
      return { schemas: effectiveSchemaInfo.schemas, mode: 'cache' };
    }

    return { schemas: [FALLBACK_VANILLA_PLAYER_SCHEMA], mode: 'fallback' };
  }, [effectiveSchemaInfo, editorSchema]);

  const normalizedQuery = search.trim().toLowerCase();

  const classGroups = useMemo<ClassGroupEntry[]>(() => {
    const rawSchemas = mergedSchemaInfo.schemas;
    const matchedFullType = slotSchemaInfo.schema?.type
      ?? resolveSlotTargetFullTypeName(slot?.targetType, editorSchema);
    const matchedSimpleName = slotSchemaInfo.schema?.name ?? (slot?.targetType?.trim() || null);
    const out: ClassGroupEntry[] = [];

    for (const schema of rawSchemas) {
      const seen = new Set<string>();
      const writable: PropertyCandidate[] = [];
      for (const p of schema.properties) {
        if (p.canWrite === false || seen.has(p.id)) continue;
        seen.add(p.id);
        writable.push({ property: p.id, valueType: p.valueType as KnownValueType });
      }
      if (writable.length === 0) continue;

      const isSlotMatched = Boolean(
        (matchedFullType && schema.type === matchedFullType)
        || (matchedSimpleName && (schema.name === matchedSimpleName || schema.type === matchedSimpleName)),
      );
      const classMatch = Boolean(
        normalizedQuery
        && (schema.name.toLowerCase().includes(normalizedQuery) || schema.type.toLowerCase().includes(normalizedQuery)),
      );

      if (!normalizedQuery || classMatch) {
        out.push({ key: `class:${schema.type || schema.name}`, label: schema.name, subtitle: schema.type, isSlotMatched, items: writable });
      } else {
        const matched = writable.filter(
          (p) => p.property.toLowerCase().includes(normalizedQuery) || p.valueType.toLowerCase().includes(normalizedQuery),
        );
        if (matched.length > 0) {
          out.push({ key: `class:${schema.type || schema.name}`, label: schema.name, subtitle: schema.type, isSlotMatched, items: matched });
        }
      }
    }

    // Pin the slot's matched host class first, then keep deterministic order
    return out.sort((a, b) => Number(b.isSlotMatched) - Number(a.isSlotMatched));
  }, [mergedSchemaInfo.schemas, slotSchemaInfo.schema, slot?.targetType, editorSchema, normalizedQuery]);

  const toggleItem = (property: string, valueType: KnownValueType) => {
    if (existingSet.has(property)) return;
    setSelected((prev) => {
      const next = new Map(prev);
      if (next.has(property)) next.delete(property);
      else next.set(property, valueType);
      return next;
    });
  };

  const toggleGroupSelection = (items: readonly PropertyCandidate[]) => {
    const selectable = items.filter((it) => !existingSet.has(it.property));
    if (selectable.length === 0) return;
    setSelected((prev) => {
      const allSel = selectable.every((it) => prev.has(it.property));
      const next = new Map(prev);
      if (allSel) { for (const it of selectable) next.delete(it.property); }
      else { for (const it of selectable) next.set(it.property, it.valueType); }
      return next;
    });
  };

  const submitSelected = () => {
    if (selected.size === 0) return;
    const list: PropertyTrackRequest[] = [];
    for (const [property, valueType] of selected.entries()) {
      if (!existingSet.has(property)) list.push({ property, valueType });
    }
    if (list.length === 0) return;
    onAddTracks(list);
    onClose();
  };

  const submitCustom = () => {
    const clean = customProp.trim();
    if (!clean) {
      setCustomErr('请输入属性 ID');
      return;
    }
    onAddTracks([{ property: clean, valueType: customType }]);
    setCustomProp('');
    setCustomErr(null);
    onClose();
  };

  const schemaBadge = mergedSchemaInfo.mode === 'online'
    ? <Tooltip label="已连接 Live Link，当前展示实时 Schema（合并编译期 Schema）"><Badge size="xs" variant="light" color="teal">在线 Schema</Badge></Tooltip>
    : mergedSchemaInfo.mode === 'editor'
      ? <Tooltip label={formatIsoTime(timelineSchemaSnap?.generatedAtUtc)}><Badge size="xs" variant="light" color="indigo">编译期 Schema</Badge></Tooltip>
      : mergedSchemaInfo.mode === 'cache'
        ? <Tooltip label={formatCacheTime(effectiveSchemaInfo.cachedAt)}><Badge size="xs" variant="light" color="blue">离线缓存</Badge></Tooltip>
        : <Tooltip label="尚未构建主 Mod 且无本地缓存，仅提供 VanillaPlayerRig 保底属性"><Badge size="xs" variant="light" color="gray">离线保底</Badge></Tooltip>;

  return (
    <Modal
      opened={opened}
      onClose={onClose}
      title={(
        <Group gap={8} align="center" wrap="nowrap">
          <span>向「{slot?.slotId ?? ''}」添加属性轨</span>
          {schemaBadge}
        </Group>
      )}
      size={480}
    >
      <Stack gap={8}>
        <TextInput
          placeholder="搜索类名或属性 ID..."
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

        <ScrollArea.Autosize mah={300} type="auto" offsetScrollbars>
          <Stack gap={6} pr={2}>
            {classGroups.length > 0 ? classGroups.map((group) => {
              const isCollapsed = normalizedQuery ? false : Boolean(collapsedGroups[group.key]);
              const selectable = group.items.filter((it) => !existingSet.has(it.property));
              const allExisting = selectable.length === 0;
              const selectedInGroup = selectable.filter((it) => selected.has(it.property)).length;
              const allChecked = allExisting || (selectable.length > 0 && selectedInGroup === selectable.length);
              const indeterminate = !allExisting && selectedInGroup > 0 && selectedInGroup < selectable.length;

              return (
                <div key={group.key} className="add-track-group">
                  <div
                    className="add-track-group-head"
                    onClick={() => setCollapsedGroups((prev) => ({ ...prev, [group.key]: !prev[group.key] }))}
                  >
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
                    <Layers size={12} color="#009688" style={{ flexShrink: 0 }} />
                    <span className="add-track-group-name" title={group.subtitle || group.label}>{group.label}</span>
                    {group.isSlotMatched && (
                      <Badge size="xs" variant="light" color="teal" px={5}>当前槽位</Badge>
                    )}
                    <span className="add-track-group-meta">
                      {allExisting ? '已全部添加' : selectedInGroup > 0 ? `已选 ${selectedInGroup}/${selectable.length}` : `${group.items.length} 项`}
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
                            onClick={() => toggleItem(item.property, item.valueType)}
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
                            <span className="add-track-dot" style={{ background: propTypeColor(item.valueType) }} />
                            <span className="add-track-prop" title={item.property}>{item.property}</span>
                            {exists && <span className="add-track-added-tag">已添加</span>}
                            <span className="add-track-type-pill" title={item.valueType}>{shortTypeLabel(item.valueType)}</span>
                          </button>
                        );
                      })}
                    </div>
                  )}
                </div>
              );
            }) : (
              <div className="panel-empty" style={{ padding: '20px 12px' }}>
                <Text size="xs" c="dimmed">无匹配「{search}」的类或属性</Text>
                <Button variant="default" size="xs" onClick={() => setSearch('')}>清除搜索</Button>
              </div>
            )}
          </Stack>
        </ScrollArea.Autosize>

        <Divider label="或手动输入自定义属性" labelPosition="left" />

        <Group gap={6} wrap="nowrap" align="center">
          <TextInput
            style={{ flex: 1, minWidth: 0 }}
            placeholder="自定义 propertyId，例如 Mat.GlowIntensity"
            value={customProp}
            styles={{ input: { fontFamily: 'var(--font-mono)' } }}
            onChange={(e) => { setCustomProp(e.currentTarget.value); setCustomErr(null); }}
            onKeyDown={(e) => { if (e.key === 'Enter') submitCustom(); }}
          />
          <Select
            w={136}
            allowDeselect={false}
            data={VALUE_TYPE_OPTIONS}
            value={customType}
            styles={{ input: { fontFamily: 'var(--font-mono)' } }}
            comboboxProps={{ zIndex: 1400 }}
            onChange={(val) => { if (val) setCustomType(val as KnownValueType); }}
            aria-label="值类型"
          />
          <Button variant="light" color="indigo" leftSection={<Plus size={12} />} onClick={submitCustom}>
            添加
          </Button>
        </Group>

        {customErr && (
          <Alert color="red" variant="light" py={4} px={8}>
            <Text size="xs" c="red.8">{customErr}</Text>
          </Alert>
        )}

        <Group justify="space-between" align="center" pt={4}>
          <div>
            {selected.size > 0 && (
              <Button variant="subtle" color="gray" size="xs" px={6} onClick={() => setSelected(new Map())}>
                清空已选 ({selected.size})
              </Button>
            )}
          </div>
          <Group gap={6}>
            <Button variant="default" onClick={onClose}>取消</Button>
            <Button variant="filled" color="indigo" disabled={selected.size === 0} onClick={submitSelected}>
              加入选中 ({selected.size} 条)
            </Button>
          </Group>
        </Group>
      </Stack>
    </Modal>
  );
}
