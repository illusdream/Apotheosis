import { useMemo, type ReactNode } from 'react';
import {
  Badge, Button, ColorInput, Divider, Group, NumberInput, ScrollArea, SegmentedControl, Select, Stack, Switch, Text, TextInput, Tooltip,
} from '@mantine/core';
import { Film, KeyRound, Trash2 } from 'lucide-react';
import { useEditorStore } from '../../store/editorStore';
import { COMPOSITE_ARM_STRETCH_VALUES, type AnimationClipData, type EaseType, type KeyframeData, type KnownValueType } from '../../types/assets';
import { quatNormalize } from '../skeleton/skeletonMath';
import {
  angleZToQuat, applyUiInterpMode, asVec, DEG_TO_RAD, deleteKeyframes, EASE_TYPES, evaluateEase,
  normalizeWrap, quatToAngleZ, RAD_TO_DEG, readChannelTangent, roundTime, toUiInterpMode, trackColor,
  writeChannelTangent, type UiInterpMode,
} from './animationEval';
import { collectSkelPaths, requestViewportRedraw, useAnimationStore } from './animationStore';

const UI_MODE_DATA: Array<{ value: UiInterpMode; label: string }> = [
  { value: 'Linear', label: 'Linear' },
  { value: 'Step', label: 'Step' },
  { value: 'Cubic', label: 'Cubic' },
  { value: 'Ease', label: 'Ease' },
];

const WRAP_MODE_DATA: Array<{ value: 'Clamp' | 'Loop'; label: string }> = [
  { value: 'Clamp', label: 'Clamp' },
  { value: 'Loop', label: 'Loop' },
];

const VEC_AXES = [
  { key: 'X', color: '#3F51B5' },
  { key: 'Y', color: '#009688' },
  { key: 'Z', color: '#F57C00' },
  { key: 'W', color: '#616161' },
];

const RGBA_AXES = [
  { key: 'R', color: '#D32F2F' },
  { key: 'G', color: '#009688' },
  { key: 'B', color: '#3F51B5' },
  { key: 'A', color: '#616161' },
];

const toHex = (rgba: number[]) =>
  `#${[0, 1, 2].map((i) => Math.max(0, Math.min(255, Math.round(rgba[i] || 0))).toString(16).padStart(2, '0')).join('')}`;

const fromHex = (hex: string, a: number): [number, number, number, number] => {
  const c = hex.replace('#', '');
  if (c.length < 6) return [255, 255, 255, Math.max(0, Math.min(255, Math.round(a)))];
  return [
    parseInt(c.slice(0, 2), 16) || 0,
    parseInt(c.slice(2, 4), 16) || 0,
    parseInt(c.slice(4, 6), 16) || 0,
    Math.max(0, Math.min(255, Math.round(a))),
  ];
};

function EaseCurveIcon({ ease, color = '#3F51B5' }: { ease: EaseType; color?: string }) {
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

function CompactAxisInput({
  axis, value, step, allowDecimal = true, min, max, onCommit,
}: {
  axis: { key: string; color: string };
  value: number;
  step: number;
  allowDecimal?: boolean;
  min?: number;
  max?: number;
  onCommit: (n: number) => void;
}) {
  const safe = Number.isFinite(value) ? (allowDecimal ? Number(value.toFixed(4)) : Math.round(value)) : 0;
  return (
    <NumberInput
      value={safe}
      step={step}
      min={min}
      max={max}
      allowDecimal={allowDecimal}
      decimalScale={allowDecimal ? 4 : 0}
      hideControls
      leftSection={<Text size="xs" fw={700} ff="monospace" style={{ color: axis.color, fontSize: 10 }}>{axis.key}</Text>}
      leftSectionWidth={16}
      styles={{ input: { fontFamily: 'var(--font-mono)', fontVariantNumeric: 'tabular-nums', paddingLeft: 17, paddingRight: 4 } }}
      onChange={(val) => {
        if (val === '' || val === '-' || val === '.' || val === '-.') return;
        const n = typeof val === 'number' ? val : Number(val);
        if (Number.isFinite(n)) onCommit(allowDecimal ? n : Math.round(n));
      }}
    />
  );
}

function ValueInput({
  type, value, isTangent = false, keyValue, onChange,
}: {
  type: KnownValueType; value: unknown; isTangent?: boolean; keyValue?: unknown; onChange: (v: unknown) => void;
}) {
  if (type === 'bool') {
    const checked = Boolean(value);
    return (
      <Switch
        checked={checked}
        color="indigo"
        label={<Text size="xs" ff="monospace" c="dimmed">{checked ? 'true' : 'false'}</Text>}
        onChange={(e) => onChange(e.currentTarget.checked)}
      />
    );
  }

  if (type === 'int' || type === 'float' || type === 'double') {
    const isInt = type === 'int';
    const num = typeof value === 'number' && Number.isFinite(value) ? (isInt ? Math.round(value) : Number(value.toFixed(4))) : 0;
    return (
      <NumberInput
        value={num}
        step={isInt ? 1 : 0.05}
        allowDecimal={!isInt}
        decimalScale={isInt ? 0 : 4}
        hideControls
        styles={{ input: { fontFamily: 'var(--font-mono)', fontVariantNumeric: 'tabular-nums' } }}
        onChange={(val) => {
          if (val === '' || val === '-' || val === '.' || val === '-.') return;
          const n = typeof val === 'number' ? val : Number(val);
          if (Number.isFinite(n)) onChange(isInt ? Math.round(n) : n);
        }}
      />
    );
  }

  if (type === 'angle') {
    const rad = typeof value === 'number' && Number.isFinite(value) ? value : 0;
    return (
      <Stack gap={2}>
        <NumberInput
          value={Number((rad * RAD_TO_DEG).toFixed(2))}
          step={1}
          decimalScale={2}
          hideControls
          rightSection={<Text size="xs" c="dimmed" pr={6} style={{ fontSize: 10.5 }}>{isTangent ? '°/s' : 'deg'}</Text>}
          rightSectionWidth={32}
          styles={{ input: { fontFamily: 'var(--font-mono)', fontVariantNumeric: 'tabular-nums' } }}
          onChange={(val) => {
            if (val === '' || val === '-' || val === '.' || val === '-.') return;
            const n = typeof val === 'number' ? val : Number(val);
            if (Number.isFinite(n)) onChange(n * DEG_TO_RAD);
          }}
        />
        <Text size="xs" ff="monospace" c="dimmed" style={{ fontSize: 10 }}>
          {rad.toFixed(4)} {isTangent ? 'rad/s' : 'rad'}
        </Text>
      </Stack>
    );
  }

  const renderNumberRow = (arr: number[], step: number, axes: typeof VEC_AXES, clamp255 = false) => (
    <div className={`prop-vec cols-${arr.length}`} style={{ flex: 1 }}>
      {arr.map((num, idx) => (
        <CompactAxisInput
          key={idx}
          axis={axes[idx] ?? { key: String(idx), color: '#616161' }}
          value={clamp255 ? Math.round(num) : num}
          step={step}
          allowDecimal={!clamp255}
          min={clamp255 ? 0 : undefined}
          max={clamp255 ? 255 : undefined}
          onCommit={(n) => {
            const next = [...arr];
            next[idx] = clamp255 ? Math.max(0, Math.min(255, Math.round(n))) : n;
            onChange(next);
          }}
        />
      ))}
    </div>
  );

  if (type === 'quat') {
    if (isTangent) {
      const degPerSec = readChannelTangent('quat', value, 0, keyValue);
      return (
        <NumberInput
          value={Number(degPerSec.toFixed(2))}
          step={5}
          decimalScale={2}
          hideControls
          rightSection={<Text size="xs" c="dimmed" pr={6} style={{ fontSize: 10.5 }}>°/s</Text>}
          rightSectionWidth={32}
          styles={{ input: { fontFamily: 'var(--font-mono)', fontVariantNumeric: 'tabular-nums' } }}
          onChange={(val) => {
            if (val === '' || val === '-' || val === '.' || val === '-.') return;
            const n = typeof val === 'number' ? val : Number(val);
            if (Number.isFinite(n)) onChange(writeChannelTangent('quat', value, 0, n, keyValue));
          }}
        />
      );
    }
    const arr = asVec(value, 4, 0);
    return (
      <Stack gap={4}>
        <NumberInput
          value={Number((quatToAngleZ(arr) * RAD_TO_DEG).toFixed(2))}
          step={1}
          decimalScale={2}
          hideControls
          rightSection={<Text size="xs" c="dimmed" pr={6} style={{ fontSize: 10.5 }}>RotZ°</Text>}
          rightSectionWidth={42}
          styles={{ input: { fontFamily: 'var(--font-mono)', fontVariantNumeric: 'tabular-nums' } }}
          onChange={(val) => {
            if (val === '' || val === '-' || val === '.' || val === '-.') return;
            const n = typeof val === 'number' ? val : Number(val);
            if (Number.isFinite(n)) onChange(angleZToQuat(n * DEG_TO_RAD));
          }}
        />
        <div className="prop-vec cols-4" style={{ flex: 1 }}>
          {arr.map((num, idx) => (
            <CompactAxisInput
              key={idx}
              axis={VEC_AXES[idx] ?? { key: String(idx), color: '#616161' }}
              value={num}
              step={0.05}
              onCommit={(n) => {
                const next = [...arr];
                next[idx] = n;
                onChange(quatNormalize([next[0], next[1], next[2], next[3]]));
              }}
            />
          ))}
        </div>
      </Stack>
    );
  }

  if (type === 'vec2' || type === 'vec3') {
    return renderNumberRow(asVec(value, type === 'vec2' ? 2 : 3, 0), 0.05, VEC_AXES);
  }

  if (type === 'color') {
    const rgba = asVec(value, 4, 255);
    return (
      <Stack gap={4}>
        <ColorInput
          format="hex"
          value={toHex(rgba)}
          styles={{ input: { fontFamily: 'var(--font-mono)' } }}
          onChange={(hex) => {
            if (/^#[0-9a-fA-F]{6}$/.test(hex)) onChange(fromHex(hex, rgba[3]));
          }}
        />
        {renderNumberRow(rgba, 1, RGBA_AXES, true)}
      </Stack>
    );
  }

  if (type === 'CompositeArmStretchAmount') {
    return (
      <Select
        allowDeselect={false}
        data={COMPOSITE_ARM_STRETCH_VALUES.map((o) => ({ value: o, label: o }))}
        value={String(value ?? 'Full')}
        onChange={(val) => { if (val) onChange(val); }}
      />
    );
  }

  return (
    <TextInput
      value={value == null ? '' : String(value)}
      styles={{ input: { fontFamily: 'var(--font-mono)' } }}
      onChange={(e) => onChange(e.currentTarget.value)}
    />
  );
}

export function AnimationDetailPanel() {
  const doc = useEditorStore((s) => (s.activeKind === 'anim' ? (s.document as AnimationClipData | null) : null));
  const assetTree = useEditorStore((s) => s.assetTree);
  const updateDocument = useEditorStore((s) => s.updateDocument);
  const { selectedKeys, setSelectedKeys, skelPath, skelData, selectSkeleton } = useAnimationStore();
  const skelPaths = useMemo(() => collectSkelPaths(assetTree), [assetTree]);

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

  const updateKey = (ti: number, ki: number, updater: (k: KeyframeData) => KeyframeData) => {
    let finalIdx = ki;
    updateDocument<AnimationClipData>((prev) => {
      const tracks = [...(prev.tracks ?? [])];
      const tr = tracks[ti];
      if (!tr?.curve?.keys?.[ki]) return prev;
      const keys = [...tr.curve.keys];
      const nextKey = updater(keys[ki]);
      keys[ki] = nextKey;
      keys.sort((a, b) => a.t - b.t);
      finalIdx = keys.indexOf(nextKey);
      tracks[ti] = { ...tr, curve: { ...tr.curve, keys } };
      return { ...prev, duration: Math.max(prev.duration || 0, nextKey.t), tracks };
    });
    if (finalIdx !== ki) {
      setSelectedKeys(selectedKeys.map((r) => (r.trackIndex === ti && r.keyIndex === ki ? { trackIndex: ti, keyIndex: finalIdx } : r)));
    }
    requestViewportRedraw();
  };

  const updateAllSelected = (updater: (k: KeyframeData, type: KnownValueType) => KeyframeData) => {
    const byTrack = new Map<number, Set<number>>();
    for (const r of selectedKeys) {
      const s = byTrack.get(r.trackIndex) ?? new Set<number>();
      s.add(r.keyIndex);
      byTrack.set(r.trackIndex, s);
    }
    updateDocument<AnimationClipData>((prev) => ({
      ...prev,
      tracks: (prev.tracks ?? []).map((tr, ti) => {
        const set = byTrack.get(ti);
        return set
          ? { ...tr, curve: { ...tr.curve, keys: (tr.curve?.keys ?? []).map((k, ki) => (set.has(ki) ? updater(k, tr.type) : k)) } }
          : tr;
      }),
    }));
    requestViewportRedraw();
  };

  if (primary && primaryTrack && primaryKey) {
    const uiMode = toUiInterpMode(primaryKey);
    const hasTangents = ['float', 'double', 'angle', 'quat', 'vec2', 'vec3'].includes(primaryTrack.type);
    const zeroTan = primaryTrack.type === 'vec2' ? [0, 0] : primaryTrack.type === 'vec3' ? [0, 0, 0] : primaryTrack.type === 'quat' ? [0, 0, 0, 0] : 0;
    const activeEase = (primaryKey.ease && primaryKey.ease !== 'Linear' ? primaryKey.ease : 'InOutQuad') as EaseType;

    return (
      <div className="panel">
        <ScrollArea style={{ flex: 1, minHeight: 0 }} offsetScrollbars={false}>
          <Stack gap={0}>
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
                <PropRow label="时间 (s)">
                  <NumberInput
                    value={Number(primaryKey.t.toFixed(3))}
                    min={0}
                    step={0.01}
                    decimalScale={3}
                    hideControls
                    styles={{ input: { fontFamily: 'var(--font-mono)', fontVariantNumeric: 'tabular-nums' } }}
                    onChange={(val) => {
                      if (val === '' || val === '-' || val === '.') return;
                      const n = typeof val === 'number' ? val : Number(val);
                      if (Number.isFinite(n)) updateKey(primary.trackIndex, primary.keyIndex, (k) => ({ ...k, t: roundTime(n) }));
                    }}
                  />
                </PropRow>
                <PropRow label="数值" alignTop>
                  <ValueInput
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
                    <ValueInput
                      type={primaryTrack.type}
                      value={primaryKey.in ?? zeroTan}
                      keyValue={primaryKey.v}
                      isTangent
                      onChange={(v) => updateKey(primary.trackIndex, primary.keyIndex, (k) => ({ ...k, in: v }))}
                    />
                  </PropRow>
                  <PropRow label="出切线" alignTop>
                    <ValueInput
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
                onClick={() => {
                  updateDocument<AnimationClipData>((p) => deleteKeyframes(p, selectedKeys));
                  setSelectedKeys([]);
                  requestViewportRedraw();
                }}
              >
                删除选中关键帧 ({selectedKeys.length})
              </Button>
            </Stack>
          </Stack>
        </ScrollArea>
      </div>
    );
  }

  const safeWrap = normalizeWrap(doc.wrap);
  const totalKeys = (doc.tracks ?? []).reduce((a, t) => a + (t.curve?.keys?.length ?? 0), 0);
  const maxKeyTime = (doc.tracks ?? []).reduce((m, t) => Math.max(m, ...(t.curve?.keys ?? []).map((k) => k.t)), 0);
  const skelSelectData = skelPaths.map((p) => ({ value: p, label: p }));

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
                <Badge variant="light" color="indigo" styles={{ label: { fontFamily: 'var(--font-mono)' } }}>
                  {skelData.Bones.length} 骨骼
                </Badge>
                <Badge variant="light" color="teal" styles={{ label: { fontFamily: 'var(--font-mono)' } }}>
                  {skelData.Sockets?.length ?? 0} 挂点
                </Badge>
              </Group>
            ) : (
              <Text size="xs" c="dimmed">选择工作区 .skel 后可在视口预览姿态并拖拽骨骼自动 K 帧</Text>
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
