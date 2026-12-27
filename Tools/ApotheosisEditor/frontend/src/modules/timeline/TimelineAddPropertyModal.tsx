import { useEffect, useMemo, useState } from 'react';
import {
  ActionIcon, Alert, Button, Divider, Group, Modal, ScrollArea, Select, Stack, Switch, Text, TextInput,
} from '@mantine/core';
import { Plus, Search, X } from 'lucide-react';
import {
  buildPropertyHostEntries, filterPropertyHostEntries, PropertyPickerTree, renderSchemaStatusBadge,
  shortPropertyTypeLabel, type PropertyHostEntry, type PropertyPickerItem, type PropertySelectionValue,
} from '../../components/PropertyPickerTree';
import { useEditorStore } from '../../store/editorStore';
import type { KnownValueType, TimelineSlotData } from '../../types/assets';
import { resolveSlotTargetFullTypeName, VALUE_TYPES } from './timelineTypes';

export interface PropertyTrackRequest {
  property: string;
  valueType: KnownValueType;
}

const VALUE_TYPE_OPTIONS = VALUE_TYPES.map((vt) => ({ value: vt, label: shortPropertyTypeLabel(vt) }));

interface TimelineAddPropertyModalProps {
  opened: boolean;
  slot: TimelineSlotData | null;
  onClose: () => void;
  onAddTracks: (items: readonly PropertyTrackRequest[]) => void;
}

export function TimelineAddPropertyModal({ opened, slot, onClose, onAddTracks }: TimelineAddPropertyModalProps) {
  const timelineSchemaSnap = useEditorStore((s) => s.timelineSchema.snapshot);
  const timelineSchemaLoading = useEditorStore((s) => s.timelineSchema.loading);
  const timelineSchemaError = useEditorStore((s) => s.timelineSchema.error);
  const editorSchema = timelineSchemaSnap?.status === 'ready' ? timelineSchemaSnap.schema : null;
  const isInitialLoading = !editorSchema && (timelineSchemaLoading || (!timelineSchemaSnap && !timelineSchemaError));

  const [search, setSearch] = useState('');
  const [selected, setSelected] = useState<Map<string, PropertySelectionValue>>(() => new Map());
  const [collapsedNodes, setCollapsedNodes] = useState<Record<string, boolean>>({});
  const [showOtherTypes, setShowOtherTypes] = useState(false);
  const [customProp, setCustomProp] = useState('');
  const [customType, setCustomType] = useState<KnownValueType>('float');
  const [customErr, setCustomErr] = useState<string | null>(null);

  useEffect(() => {
    if (!opened) return;
    setSearch('');
    setSelected(new Map());
    setCollapsedNodes({});
    setShowOtherTypes(false);
    setCustomProp('');
    setCustomType('float');
    setCustomErr(null);
    const { timelineSchema, loadTimelineSchema } = useEditorStore.getState();
    if (!timelineSchema.loading && (!timelineSchema.snapshot || timelineSchema.snapshot.status !== 'ready')) {
      void loadTimelineSchema();
    }
  }, [opened]);

  const existingSet = useMemo(() => {
    const set = new Set<string>();
    for (const tr of slot?.tracks ?? []) {
      if (tr.kind === 'property' && tr.property) set.add(tr.property);
    }
    return set;
  }, [slot]);

  const normalizedQuery = search.trim().toLowerCase();

  // Single source of truth: read property hosts directly from DLL-reflected editorSchema.properties.
  const allHostEntries = useMemo<PropertyHostEntry[]>(() => {
    const targetClean = (slot?.targetType ?? '').trim();
    const matchedFullType = resolveSlotTargetFullTypeName(targetClean, editorSchema);
    return buildPropertyHostEntries(editorSchema?.properties ?? [], { matchedFullType, rawTarget: targetClean });
  }, [editorSchema, slot?.targetType]);

  const hasMatchedHost = useMemo(() => allHostEntries.some((h) => h.isSlotMatched), [allHostEntries]);
  const otherHostCount = useMemo(() => allHostEntries.filter((h) => !h.isSlotMatched).length, [allHostEntries]);

  const visibleHostEntries = useMemo<PropertyHostEntry[]>(
    () => (hasMatchedHost && !showOtherTypes ? allHostEntries.filter((h) => h.isSlotMatched) : allHostEntries),
    [allHostEntries, hasMatchedHost, showOtherTypes],
  );

  const filteredHosts = useMemo<PropertyHostEntry[]>(
    () => filterPropertyHostEntries(visibleHostEntries, normalizedQuery),
    [visibleHostEntries, normalizedQuery],
  );

  // Only aggregate selections from currently visible hosts (slot-matched hosts come first, winning any name dedup).
  const dedupedSelectedList = useMemo<PropertyTrackRequest[]>(() => {
    const seen = new Set<string>();
    const list: PropertyTrackRequest[] = [];
    for (const host of visibleHostEntries) {
      for (const candidate of host.items) {
        const picked = selected.get(candidate.key);
        if (!picked || existingSet.has(picked.property) || seen.has(picked.property)) continue;
        seen.add(picked.property);
        list.push(picked);
      }
    }
    return list;
  }, [visibleHostEntries, selected, existingSet]);

  const toggleItem = (item: PropertyPickerItem) => {
    if (existingSet.has(item.property)) return;
    setSelected((prev) => {
      const next = new Map(prev);
      if (next.has(item.key)) next.delete(item.key);
      else next.set(item.key, { property: item.property, valueType: item.valueType });
      return next;
    });
  };

  const toggleHostSelection = (host: PropertyHostEntry) => {
    const selectable = host.items.filter((it) => !existingSet.has(it.property));
    if (selectable.length === 0) return;
    setSelected((prev) => {
      const allSel = selectable.every((it) => prev.has(it.key));
      const next = new Map(prev);
      if (allSel) {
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

  const submitSelected = () => {
    if (dedupedSelectedList.length === 0) return;
    onAddTracks(dedupedSelectedList);
    onClose();
  };

  const submitCustom = () => {
    const clean = customProp.trim();
    if (!clean) {
      setCustomErr('请输入属性 ID');
      return;
    }
    if (existingSet.has(clean)) {
      setCustomErr(`属性轨「${clean}」已存在`);
      return;
    }
    onAddTracks([{ property: clean, valueType: customType }]);
    setCustomProp('');
    setCustomErr(null);
    onClose();
  };

  const flatSingleHost = !showOtherTypes && filteredHosts.length === 1 && filteredHosts[0].isSlotMatched;

  return (
    <Modal
      opened={opened}
      onClose={onClose}
      title={(
        <Group gap={8} align="center" wrap="nowrap">
          <span>向「{slot?.slotId ?? ''}」添加属性轨</span>
          {renderSchemaStatusBadge(Boolean(editorSchema), isInitialLoading, timelineSchemaSnap?.generatedAtUtc)}
        </Group>
      )}
      size={500}
    >
      <Stack gap={8}>
        <TextInput
          placeholder="搜索模块、类名或属性 ID..."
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

        <ScrollArea.Autosize mah={320} type="auto" offsetScrollbars>
          <div style={{ paddingRight: 2 }}>
            {filteredHosts.length > 0 ? (
              <PropertyPickerTree
                hosts={filteredHosts}
                existingSet={existingSet}
                selected={selected}
                collapsedNodes={collapsedNodes}
                autoExpand={Boolean(normalizedQuery)}
                flatSingleHost={flatSingleHost}
                onToggleCollapse={toggleCollapse}
                onToggleItem={toggleItem}
                onToggleHostSelection={toggleHostSelection}
              />
            ) : (
              <div className="panel-empty" style={{ padding: '20px 12px' }}>
                {isInitialLoading ? (
                  <Text size="xs" c="dimmed">加载属性列表中...</Text>
                ) : !editorSchema ? (
                  <Text size="xs" c="dimmed">
                    {timelineSchemaError
                      ? `Schema 加载失败：${timelineSchemaError}，请先构建主 Mod 后刷新`
                      : `${timelineSchemaSnap?.message ?? '运行时 Schema 未就绪'}，请先构建主 Mod 后刷新，或在下方手动输入自定义属性`}
                  </Text>
                ) : normalizedQuery ? (
                  <>
                    <Text size="xs" c="dimmed">
                      {hasMatchedHost && !showOtherTypes ? `当前槽位宿主无匹配「${search}」的属性` : `无匹配「${search}」的模块、类或属性`}
                    </Text>
                    <Group gap={6}>
                      {hasMatchedHost && !showOtherTypes && otherHostCount > 0 && (
                        <Button variant="light" color="indigo" size="xs" onClick={() => setShowOtherTypes(true)}>
                          显示其他类型
                        </Button>
                      )}
                      <Button variant="default" size="xs" onClick={() => setSearch('')}>清除搜索</Button>
                    </Group>
                  </>
                ) : (
                  <Text size="xs" c="dimmed">Schema 中暂无可写属性宿主</Text>
                )}
              </div>
            )}
          </div>
        </ScrollArea.Autosize>

        {hasMatchedHost && otherHostCount > 0 && (
          <Group justify="space-between" align="center" px={2}>
            <Switch
              size="xs"
              color="indigo"
              checked={showOtherTypes}
              onChange={(e) => setShowOtherTypes(e.currentTarget.checked)}
              label={<Text size="xs" c="dimmed">显示其他类型（+{otherHostCount}）</Text>}
            />
          </Group>
        )}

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
            {dedupedSelectedList.length > 0 && (
              <Button variant="subtle" color="gray" size="xs" px={6} onClick={() => setSelected(new Map())}>
                清空已选 ({dedupedSelectedList.length})
              </Button>
            )}
          </div>
          <Group gap={6}>
            <Button variant="default" onClick={onClose}>取消</Button>
            <Button variant="filled" color="indigo" disabled={dedupedSelectedList.length === 0} onClick={submitSelected}>
              加入选中 ({dedupedSelectedList.length} 条)
            </Button>
          </Group>
        </Group>
      </Stack>
    </Modal>
  );
}
