import { useEffect, useMemo, useState } from 'react';
import { ActionIcon, Badge, Group, Modal, ScrollArea, Stack, Text, TextInput } from '@mantine/core';
import { Search, X } from 'lucide-react';
import { useEditorStore } from '../../store/editorStore';
import type { TimelineData, TimelinePolymorphicNodeSchema } from '../../types/assets';
import { insertPolymorphicNode, useTimelineStore } from './timelineStore';
import { groupNodesByCategory, partitionCompatibleNodes } from './timelineTypes';

interface TimelineAddNodeModalProps {
  owner: 'sequencer' | 'detail';
}

export function TimelineAddNodeModal({ owner }: TimelineAddNodeModalProps) {
  const pending = useTimelineStore((s) => s.pendingNodeCreate);
  const setPending = useTimelineStore((s) => s.setPendingNodeCreate);
  const document = useEditorStore((s) => s.document);
  const activeKind = useEditorStore((s) => s.activeKind);
  const schema = useEditorStore((s) => s.timelineSchema.snapshot?.schema ?? null);

  const [query, setQuery] = useState('');
  const opened = pending !== null && pending.source === owner;

  useEffect(() => {
    if (opened) setQuery('');
  }, [opened]);

  const doc = activeKind === 'timeline' && document ? (document as TimelineData) : null;
  const slot = pending && doc ? (doc.slots?.[pending.slotIdx] ?? null) : null;

  const { compatible, others } = useMemo(() => {
    if (!pending || !schema) return { compatible: [], others: [] };
    const defs = pending.kind === 'event' ? schema.events : schema.windows;
    const q = query.trim().toLowerCase();
    const filtered = q
      ? defs.filter((d) => (
        d.typeId.toLowerCase().includes(q)
        || d.typeName.toLowerCase().includes(q)
        || (d.category ?? '').toLowerCase().includes(q)
        || (d.summary ?? '').toLowerCase().includes(q)
      ))
      : defs;
    return partitionCompatibleNodes(filtered, slot?.targetType);
  }, [pending, schema, slot?.targetType, query]);

  const handleSelect = (def: TimelinePolymorphicNodeSchema) => {
    if (!pending) return;
    insertPolymorphicNode(pending.kind, pending.slotIdx, pending.trackIdx, pending.time, def);
    setPending(null);
  };

  const kindLabel = pending?.kind === 'window' ? 'Window 持续窗口' : 'Event 瞬时事件';
  const badgeColor = pending?.kind === 'window' ? 'violet' : 'orange';

  const renderNodeButton = (def: TimelinePolymorphicNodeSchema) => (
    <button
      key={def.typeId}
      type="button"
      className="add-track-row"
      style={{ flexDirection: 'column', alignItems: 'stretch', gap: 2, padding: '6px 8px', textAlign: 'left' }}
      onClick={() => handleSelect(def)}
    >
      <Group justify="space-between" gap={6} wrap="nowrap">
        <Text size="xs" ff="monospace" fw={600} style={{ color: 'var(--text)' }}>{def.typeId}</Text>
        <Badge size="xs" variant="light" color={badgeColor}>{def.typeName}</Badge>
      </Group>
      {def.summary && (
        <Text size="xs" c="dimmed" style={{ fontSize: 11, lineHeight: 1.35 }}>{def.summary}</Text>
      )}
    </button>
  );

  const renderGroup = (title: string, items: readonly TimelinePolymorphicNodeSchema[], isCompat: boolean) => {
    if (items.length === 0) return null;
    const catGroups = groupNodesByCategory(items);
    const showCategoryHeaders = catGroups.length > 1;
    return (
      <Stack gap={4}>
        <Group gap={6} align="center">
          <Text size="xs" fw={600} c="dimmed">{title}</Text>
          <Badge size="xs" variant="light" color={isCompat ? 'teal' : 'gray'}>{items.length}</Badge>
        </Group>
        {showCategoryHeaders ? catGroups.map((cat) => (
          <Stack key={cat.category} gap={3}>
            <Text size="xs" fw={600} c="dimmed" style={{ fontSize: 10.5, paddingLeft: 2, marginTop: 2 }}>
              {cat.category}
            </Text>
            {cat.items.map(renderNodeButton)}
          </Stack>
        )) : items.map(renderNodeButton)}
      </Stack>
    );
  };

  return (
    <Modal
      opened={opened}
      onClose={() => setPending(null)}
      title={(
        <Group gap={8} align="center" wrap="nowrap">
          <span>选择新建 {kindLabel}</span>
          {slot?.slotId && <Badge size="xs" variant="light" color="indigo">{slot.slotId}</Badge>}
        </Group>
      )}
      size={440}
      zIndex={1400}
    >
      <Stack gap={8}>
        <TextInput
          placeholder="搜索 $type、类名或说明..."
          data-autofocus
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

        <ScrollArea.Autosize mah={320} type="auto" offsetScrollbars>
          <Stack gap={10} pr={2}>
            {renderGroup('当前槽位兼容', compatible, true)}
            {renderGroup('其他类型', others, false)}
            {compatible.length === 0 && others.length === 0 && (
              <div className="panel-empty" style={{ padding: '20px 12px' }}>
                <Text size="xs" c="dimmed">无匹配「{query}」的 {kindLabel} 类型</Text>
              </div>
            )}
          </Stack>
        </ScrollArea.Autosize>
      </Stack>
    </Modal>
  );
}
