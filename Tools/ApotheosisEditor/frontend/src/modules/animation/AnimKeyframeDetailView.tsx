import { useMemo, type ReactNode } from 'react';
import {
  Badge, Button, Divider, Group, ScrollArea, SegmentedControl, Select, Stack, Text, Tooltip,
} from '@mantine/core';
import { KeyRound, Trash2 } from 'lucide-react';
import { AnimValueInput } from '../../components/AnimValueInput';
import { FrameNumberInput } from '../../components/FrameNumberInput';
import type { AnimationClipData, EaseType, KeyframeData, KnownValueType } from '../../types/assets';
import { secToFrame } from '../../utils/frameTime';
import {
  applyUiInterpMode, deleteKeyframes, EASE_TYPES, evaluateEase, toUiInterpMode, trackColor,
  type KeyRef, type UiInterpMode,
} from './animationEval';

const UI_MODE_DATA: Array<{ value: UiInterpMode; label: string }> = [
  { value: 'Linear', label: 'Linear' },
  { value: 'Step', label: 'Step' },
  { value: 'Cubic', label: 'Cubic' },
  { value: 'Ease', label: 'Ease' },
];

export function EaseCurveIcon({ ease, color = '#3F51B5' }: { ease: EaseType; color?: string }) {
  const pathD = useMemo(() => {
    const steps = 20;
    const pts: string[] = [];
    for (let i = 0; i <= steps; i++) {
      const u = i / steps;
      const v = evaluateEase(ease, u);
      const x = (2 + u * 18).toFixed(2);
      const y = (12 - Math.max(-0.15, Math.min(1.15, v)) * 10).toFixed(2);
      pts.push(`${i === 0 ? 'M' : 'L'}${x},${y}`);
    }
    return pts.join(' ');
  }, [ease]);
  const y0 = 12 - evaluateEase(ease, 0) * 10;
  const y1 = 12 - evaluateEase(ease, 1) * 10;

  return (
    <svg width={22} height={14} viewBox="0 0 22 14" aria-hidden="true" style={{ display: 'block', flexShrink: 0 }}>
      <rect x={0.5} y={0.5} width={21} height={13} rx={2} fill="rgba(63, 81, 181, 0.05)" stroke="rgba(63, 81, 181, 0.18)" strokeWidth={0.75} />
      <line x1={2} y1={12} x2={20} y2={12} stroke="rgba(15, 23, 42, 0.12)" strokeWidth={0.75} />
      <path d={pathD} fill="none" stroke={color} strokeWidth={1.5} strokeLinecap="round" strokeLinejoin="round" />
      <circle cx={2} cy={y0} r={1.1} fill={color} />
      <circle cx={20} cy={y1} r={1.1} fill={color} />
    </svg>
  );
}

function PropRow({ label, alignTop, children }: { label: string; alignTop?: boolean; children: ReactNode }) {
  return (
    <div className="prop-row" style={alignTop ? { alignItems: 'start' } : undefined}>
      <span className="prop-name" style={alignTop ? { paddingTop: 4 } : undefined}>{label}</span>
      {children}
    </div>
  );
}

export interface AnimKeyframeDetailViewProps {
  doc: AnimationClipData;
  selectedKeys: KeyRef[];
  onMutateDoc: (updater: (prev: AnimationClipData) => AnimationClipData, opts?: { recordUndo?: boolean }) => void;
  onSelectKeys: (keys: KeyRef[]) => void;
  onDeleteSelected?: () => void;
  onAfterMutate?: () => void;
  headerExtra?: ReactNode;
}

export function AnimKeyframeDetailView({
  doc, selectedKeys, onMutateDoc, onSelectKeys, onDeleteSelected, onAfterMutate, headerExtra,
}: AnimKeyframeDetailViewProps) {
  const primary = selectedKeys[0];
  const primaryTrack = primary ? doc.tracks?.[primary.trackIndex] : undefined;
  const primaryKey = primary && primaryTrack ? primaryTrack.curve?.keys?.[primary.keyIndex] : undefined;

  if (!primary || !primaryTrack || !primaryKey) return null;

  const updateKey = (ti: number, ki: number, updater: (k: KeyframeData) => KeyframeData) => {
    let remappedSelected: KeyRef[] | null = null;
    onMutateDoc((prev) => {
      const tracks = [...(prev.tracks ?? [])];
      const tr = tracks[ti];
      if (!tr?.curve?.keys?.[ki]) return prev;
      const nextKey = updater(tr.curve.keys[ki]);
      const targetFrame = secToFrame(nextKey.t);
      // Overwrite any colliding key on targetFrame so a track keeps at most 1 key per integer frame.
      const tagged = tr.curve.keys
        .map((k, idx) => ({ origIdx: idx, key: idx === ki ? nextKey : k }))
        .filter((item) => item.origIdx === ki || secToFrame(item.key.t) !== targetFrame);
      tagged.sort((a, b) => a.key.t - b.key.t);
      const indexMap = new Map<number, number>();
      tagged.forEach((item, newIdx) => indexMap.set(item.origIdx, newIdx));
      const nextSel: KeyRef[] = [];
      for (const r of selectedKeys) {
        if (r.trackIndex !== ti) { nextSel.push(r); continue; }
        const mapped = indexMap.get(r.keyIndex);
        if (mapped !== undefined) nextSel.push({ trackIndex: ti, keyIndex: mapped });
      }
      remappedSelected = nextSel;
      tracks[ti] = { ...tr, curve: { ...tr.curve, keys: tagged.map((x) => x.key) } };
      const nextDuration = typeof prev.duration === 'number' && prev.duration > 0 ? Math.max(prev.duration, nextKey.t) : prev.duration;
      return { ...prev, duration: nextDuration, tracks };
    });
    if (
      remappedSelected
      && ((remappedSelected as KeyRef[]).length !== selectedKeys.length
        || (remappedSelected as KeyRef[]).some((r, idx) => r.keyIndex !== selectedKeys[idx]?.keyIndex))
    ) {
      onSelectKeys(remappedSelected);
    }
    onAfterMutate?.();
  };

  const updateAllSelected = (updater: (k: KeyframeData, type: KnownValueType) => KeyframeData) => {
    const byTrack = new Map<number, Set<number>>();
    for (const r of selectedKeys) {
      const s = byTrack.get(r.trackIndex) ?? new Set<number>();
      s.add(r.keyIndex);
      byTrack.set(r.trackIndex, s);
    }
    onMutateDoc((prev) => ({
      ...prev,
      tracks: (prev.tracks ?? []).map((tr, ti) => {
        const set = byTrack.get(ti);
        return set
          ? { ...tr, curve: { ...tr.curve, keys: (tr.curve?.keys ?? []).map((k, ki) => (set.has(ki) ? updater(k, tr.type) : k)) } }
          : tr;
      }),
    }));
    onAfterMutate?.();
  };

  const handleDelete = () => {
    if (onDeleteSelected) {
      onDeleteSelected();
      return;
    }
    onMutateDoc((p) => deleteKeyframes(p, selectedKeys));
    onSelectKeys([]);
    onAfterMutate?.();
  };

  const uiMode = toUiInterpMode(primaryKey);
  const hasTangents = ['float', 'double', 'angle', 'quat', 'vec2', 'vec3', 'vec4'].includes(primaryTrack.type);
  const zeroTan = primaryTrack.type === 'vec2'
    ? [0, 0]
    : primaryTrack.type === 'vec3'
      ? [0, 0, 0]
      : primaryTrack.type === 'vec4' || primaryTrack.type === 'quat'
        ? [0, 0, 0, 0]
        : 0;
  const activeEase = (primaryKey.ease && primaryKey.ease !== 'Linear' ? primaryKey.ease : 'InOutQuad') as EaseType;

  return (
    <div className="panel">
      <ScrollArea style={{ flex: 1, minHeight: 0 }} offsetScrollbars={false}>
        <Stack gap={0}>
          {headerExtra}
          <Stack gap={8} p={10}>
            <Group justify="space-between" align="center" wrap="nowrap">
              <Group gap={6} wrap="nowrap">
                <KeyRound size={13} color={trackColor(primaryTrack.type)} />
                <Text size="xs" fw={600} c="dimmed" tt="uppercase" style={{ letterSpacing: '0.04em', fontSize: 11 }}>
                  关键帧属性
                </Text>
              </Group>
              <Group gap={4} wrap="nowrap">
                <Badge variant="light" color="indigo" styles={{ label: { fontFamily: 'var(--font-mono)', textTransform: 'none' } }}>
                  {primaryTrack.type}
                </Badge>
                {selectedKeys.length > 1 && (
                  <Badge variant="light" color="orange" styles={{ label: { fontFamily: 'var(--font-mono)' } }}>
                    共选 {selectedKeys.length} 帧
                  </Badge>
                )}
              </Group>
            </Group>

            <div className="prop-grid">
              <PropRow label="轨道">
                <Tooltip label={`${primaryTrack.property} (${primaryTrack.type})`}>
                  <Text size="xs" ff="monospace" fw={500} truncate>{primaryTrack.property}</Text>
                </Tooltip>
              </PropRow>
              <PropRow label="时间">
                <FrameNumberInput
                  valueSec={primaryKey.t}
                  minFrames={0}
                  hideControls
                  ariaLabel="关键帧时间"
                  onChangeSec={(t) => updateKey(primary.trackIndex, primary.keyIndex, (k) => ({ ...k, t }))}
                />
              </PropRow>
              <PropRow label="数值" alignTop>
                <AnimValueInput
                  type={primaryTrack.type}
                  value={primaryKey.v}
                  onChange={(v) => updateKey(primary.trackIndex, primary.keyIndex, (k) => ({ ...k, v }))}
                />
              </PropRow>
            </div>
          </Stack>

          <Divider />

          <Stack gap={8} p={10}>
            <Text size="xs" fw={600} c="dimmed" tt="uppercase" style={{ letterSpacing: '0.04em', fontSize: 11 }}>
              插值与切线
            </Text>

            <SegmentedControl
              size="xs"
              fullWidth
              className="anim-seg-compact"
              value={uiMode}
              data={UI_MODE_DATA}
              onChange={(m) => updateAllSelected((k, vt) => applyUiInterpMode(k, m as UiInterpMode, vt))}
            />

            {uiMode === 'Ease' && (
              <PropRow label="缓动类型">
                <Select
                  allowDeselect={false}
                  data={EASE_TYPES.filter((et) => et !== 'Linear').map((et) => ({ value: et, label: et }))}
                  value={activeEase}
                  leftSection={<EaseCurveIcon ease={activeEase} />}
                  leftSectionWidth={32}
                  renderOption={({ option, checked }) => (
                    <Group gap={8} wrap="nowrap" style={{ flex: 1, minWidth: 0 }}>
                      <EaseCurveIcon ease={option.value as EaseType} color={checked ? '#3F51B5' : '#455A64'} />
                      <Text size="xs" ff="monospace" fw={checked ? 600 : 400} truncate>{option.label}</Text>
                    </Group>
                  )}
                  styles={{ input: { fontFamily: 'var(--font-mono)', paddingLeft: 34 } }}
                  onChange={(val) => {
                    if (val) updateAllSelected((k) => ({ ...k, mode: 'Ease', ease: val as EaseType }));
                  }}
                />
              </PropRow>
            )}

            {uiMode === 'Cubic' && hasTangents && (
              <div className="prop-grid">
                <PropRow label="入切线" alignTop>
                  <AnimValueInput
                    type={primaryTrack.type}
                    value={primaryKey.in ?? zeroTan}
                    keyValue={primaryKey.v}
                    isTangent
                    onChange={(v) => updateKey(primary.trackIndex, primary.keyIndex, (k) => ({ ...k, in: v }))}
                  />
                </PropRow>
                <PropRow label="出切线" alignTop>
                  <AnimValueInput
                    type={primaryTrack.type}
                    value={primaryKey.out ?? zeroTan}
                    keyValue={primaryKey.v}
                    isTangent
                    onChange={(v) => updateKey(primary.trackIndex, primary.keyIndex, (k) => ({ ...k, out: v }))}
                  />
                </PropRow>
              </div>
            )}

            {uiMode === 'Cubic' && !hasTangents && (
              <Text size="xs" c="dimmed">
                {primaryTrack.type === 'int'
                  ? '整数轨道按离散步进求值，不写入小数切线。'
                  : '该值类型切线由曲线求值器自动处理。'}
              </Text>
            )}
          </Stack>

          <Divider />

          <Stack gap={6} p={10}>
            <Button
              variant="light"
              color="red"
              fullWidth
              leftSection={<Trash2 size={12} />}
              onClick={handleDelete}
            >
              删除选中关键帧 ({selectedKeys.length})
            </Button>
          </Stack>
        </Stack>
      </ScrollArea>
    </div>
  );
}
