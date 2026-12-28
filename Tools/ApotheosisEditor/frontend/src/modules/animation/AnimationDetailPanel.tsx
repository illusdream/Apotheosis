import { useMemo, type ReactNode } from 'react';
import {
  Badge, Button, Divider, Group, NumberInput, ScrollArea, SegmentedControl, Select, Stack, Text, TextInput, Tooltip,
} from '@mantine/core';
import { Film } from 'lucide-react';
import { useEditorStore } from '../../store/editorStore';
import type { AnimationClipData } from '../../types/assets';
import { normalizeWrap, roundTime } from './animationEval';
import { AnimKeyframeDetailView } from './AnimKeyframeDetailView';
import { collectSkelPaths, requestViewportRedraw, useAnimationStore } from './animationStore';

const WRAP_MODE_DATA: Array<{ value: 'Clamp' | 'Loop'; label: string }> = [
  { value: 'Clamp', label: 'Clamp' },
  { value: 'Loop', label: 'Loop' },
];

function PropRow({ label, alignTop, children }: { label: string; alignTop?: boolean; children: ReactNode }) {
  return (
    <div className="prop-row" style={alignTop ? { alignItems: 'start' } : undefined}>
      <span className="prop-name" style={alignTop ? { paddingTop: 4 } : undefined}>{label}</span>
      {children}
    </div>
  );
}

export function AnimationDetailPanel() {
  const doc = useEditorStore((s) => (s.activeKind === 'anim' ? (s.document as AnimationClipData | null) : null));
  const assetTree = useEditorStore((s) => s.assetTree);
  const updateDocument = useEditorStore((s) => s.updateDocument);
  const { selectedKeys, setSelectedKeys, skelPath, skelData, builtinSkeletons, selectSkeleton } = useAnimationStore();
  const skelPaths = useMemo(() => collectSkelPaths(assetTree), [assetTree]);
  const skelSelectData = useMemo(() => {
    const groups: Array<{ group: string; items: Array<{ value: string; label: string }> }> = [];
    if (builtinSkeletons.length > 0) {
      groups.push({
        group: '内置只读骨架',
        items: builtinSkeletons.map((b) => ({ value: b.id, label: b.label })),
      });
    }
    if (skelPaths.length > 0) {
      groups.push({
        group: '工作区骨架 (.skel)',
        items: skelPaths.map((p) => ({ value: p, label: p })),
      });
    }
    return groups;
  }, [builtinSkeletons, skelPaths]);
  const activeBuiltin = useMemo(
    () => (skelPath ? builtinSkeletons.find((b) => b.id === skelPath) ?? null : null),
    [builtinSkeletons, skelPath],
  );

  if (!doc) {
    return (
      <div className="panel">
        <div className="panel-empty">
          <Text size="xs" c="dimmed">打开 .anim 资产后编辑属性</Text>
        </div>
      </div>
    );
  }

  const primary = selectedKeys[0];
  const primaryTrack = primary ? doc.tracks?.[primary.trackIndex] : undefined;
  const primaryKey = primary && primaryTrack ? primaryTrack.curve?.keys?.[primary.keyIndex] : undefined;

  if (primary && primaryTrack && primaryKey) {
    return (
      <AnimKeyframeDetailView
        doc={doc}
        selectedKeys={selectedKeys}
        onMutateDoc={updateDocument}
        onSelectKeys={setSelectedKeys}
        onAfterMutate={requestViewportRedraw}
      />
    );
  }

  const safeWrap = normalizeWrap(doc.wrap);
  const totalKeys = (doc.tracks ?? []).reduce((a, t) => a + (t.curve?.keys?.length ?? 0), 0);
  const maxKeyTime = (doc.tracks ?? []).reduce((m, t) => Math.max(m, ...(t.curve?.keys ?? []).map((k) => k.t)), 0);

  return (
    <div className="panel">
      <ScrollArea style={{ flex: 1, minHeight: 0 }} offsetScrollbars={false}>
        <Stack gap={0}>
          <Stack gap={8} p={10}>
            <Group justify="space-between" align="center" wrap="nowrap">
              <Group gap={6} wrap="nowrap">
                <Film size={13} color="#3F51B5" />
                <Text size="xs" fw={600} c="dimmed" tt="uppercase" style={{ letterSpacing: '0.04em', fontSize: 11 }}>
                  Clip 基础信息
                </Text>
              </Group>
              <Badge variant="light" color="indigo">v{doc.version ?? 1}</Badge>
            </Group>

            <div className="prop-grid">
              <PropRow label="片段名称">
                <TextInput
                  value={doc.name ?? ''}
                  onChange={(e) => updateDocument<AnimationClipData>((p) => ({ ...p, name: e.currentTarget.value }))}
                />
              </PropRow>
              <PropRow label="时长 (s)">
                <Group gap={4} wrap="nowrap">
                  <NumberInput
                    style={{ flex: 1, minWidth: 0 }}
                    min={0.01}
                    step={0.05}
                    decimalScale={3}
                    hideControls
                    value={Number((doc.duration || 0).toFixed(3))}
                    styles={{ input: { fontFamily: 'var(--font-mono)', fontVariantNumeric: 'tabular-nums' } }}
                    onChange={(val) => {
                      if (val === '' || val === '-' || val === '.') return;
                      const n = typeof val === 'number' ? val : Number(val);
                      if (Number.isFinite(n) && n >= 0.01) updateDocument<AnimationClipData>((p) => ({ ...p, duration: roundTime(n) }));
                    }}
                  />
                  <Tooltip label="将片段时长自动对齐到最晚关键帧">
                    <Button
                      variant="default"
                      px={7}
                      disabled={maxKeyTime <= 0}
                      onClick={() => updateDocument<AnimationClipData>((p) => ({ ...p, duration: roundTime(Math.max(0.01, maxKeyTime)) }))}
                    >
                      适配尾帧
                    </Button>
                  </Tooltip>
                </Group>
              </PropRow>
              <PropRow label="循环模式">
                <SegmentedControl
                  size="xs"
                  fullWidth
                  className="anim-seg-compact"
                  value={safeWrap}
                  data={WRAP_MODE_DATA}
                  onChange={(w) => updateDocument<AnimationClipData>((p) => ({ ...p, wrap: w as 'Clamp' | 'Loop' }))}
                />
              </PropRow>
            </div>
          </Stack>

          <Divider />

          <Stack gap={8} p={10}>
            <Text size="xs" fw={600} c="dimmed" tt="uppercase" style={{ letterSpacing: '0.04em', fontSize: 11 }}>
              视口参照骨架 (.skel)
            </Text>
            <Select
              searchable
              clearable
              placeholder="无参照骨架"
              data={skelSelectData}
              value={skelPath}
              styles={{ input: { fontFamily: 'var(--font-mono)', fontSize: 11 } }}
              onChange={(val) => { void selectSkeleton(val || null, true); }}
            />
            {skelData ? (
              <Group gap={6} wrap="wrap">
                <Text size="xs" c="dimmed">已加载</Text>
                <Text size="xs" fw={600}>{skelData.Name}</Text>
                {activeBuiltin?.readOnly && (
                  <Badge variant="light" color="gray">
                    只读
                  </Badge>
                )}
                <Badge variant="light" color="indigo" styles={{ label: { fontFamily: 'var(--font-mono)' } }}>
                  {skelData.Bones.length} 骨骼
                </Badge>
                <Badge variant="light" color="teal" styles={{ label: { fontFamily: 'var(--font-mono)' } }}>
                  {skelData.Sockets?.length ?? 0} 挂点
                </Badge>
              </Group>
            ) : (
              <Text size="xs" c="dimmed">选择内置或工作区 .skel 后可在视口预览姿态并拖拽骨骼自动 K 帧</Text>
            )}
          </Stack>

          <Divider />

          <Stack gap={6} p={10}>
            <Text size="xs" fw={600} c="dimmed" tt="uppercase" style={{ letterSpacing: '0.04em', fontSize: 11 }}>
              统计
            </Text>
            <Group justify="space-between" wrap="nowrap">
              <Text size="xs" c="dimmed">属性轨道数</Text>
              <Badge variant="light" color="indigo" styles={{ label: { fontFamily: 'var(--font-mono)' } }}>
                {doc.tracks?.length ?? 0}
              </Badge>
            </Group>
            <Group justify="space-between" wrap="nowrap">
              <Text size="xs" c="dimmed">关键帧总数</Text>
              <Badge variant="default" styles={{ label: { fontFamily: 'var(--font-mono)' } }}>
                {totalKeys}
              </Badge>
            </Group>
          </Stack>
        </Stack>
      </ScrollArea>
    </div>
  );
}
