import { useCallback, useEffect, useMemo, useRef, useState, type ReactNode } from 'react';
import {
  ActionIcon, Alert, Badge, Button, Code, ColorInput, Divider, Group, NumberInput, ScrollArea, Select, Stack, Switch, Text, Textarea, TextInput, Tooltip,
} from '@mantine/core';
import { AlertCircle, AlertTriangle, ChevronDown, ChevronUp, ExternalLink, Globe, KeyRound, Plus, RotateCcw, Save, Sliders, Trash2, X } from 'lucide-react';
import { FrameNumberInput } from '../../components/FrameNumberInput';
import { canonicalDocKey, registerBeforeSaveFlusher, useEditorStore, type SharedDocumentEntry } from '../../store/editorStore';
import {
  type AnimationClipData, type BlendEnvelopeData, type ClipBlendMode, type EaseType,
  type TimelineAnimationClipData, type TimelineAnimationTrackData,
  type TimelineData, type TimelineEditorSchema, type TimelineEventNodeData, type TimelineFieldSchema,
  type TimelineInputData, type TimelinePolymorphicNodeSchema,
  type TimelineWindowNodeData, type TransitionMode,
} from '../../types/assets';
import { formatFrameWithSec, frameToSec, secToFrame, secToSignedFrame } from '../../utils/frameTime';
import { AnimKeyframeDetailView } from '../animation/AnimKeyframeDetailView';
import { evaluateTrack, trackColor, upsertTrackKeyframe } from '../animation/animationEval';
import { ContentRefField } from './ContentRefField';
import { Direction2DField } from './Direction2DField';
import { TimelineAddNodeModal } from './TimelineAddNodeModal';
import {
  addItemToTrack, deleteInlineAnimTrack, deleteSelectedItem, mutateInlineAnimDoc, mutateInput, mutatePolymorphicNodeIfMatched,
  mutateTrack, preserveOrphanDirtyLinkedAnims, updateTimelineDoc, useTimelineStore,
} from './timelineStore';
import {
  basenameOf, BLEND_MODES, buildInputInheritanceTree, collectAnimNodes, createInlineClipTimeTransform, createTrack,
  defaultValueForField, EASE_TYPES, ensureEnvelope, findInputMemberSchema, findInputSchema, flattenInputInheritanceTree,
  getInputValidationIssue, getNodeTypeId, getTrackAtScope, getTrackTargetIssue, hasFieldDefault,
  isNodeCompatibleWithTrack, makeInlineClipKey, makeInlineCurveKey, normalizeWrapMode, restoreNonNullDefaultForField,
  SAFE_WRAP_MODES, TIMELINE_POLYMORPHIC_TYPE_KEY, toCanonicalAssetPath, TRACK_META, TRANSITION_MODES,
  type SafeWrapMode, type TrackScope,
} from './timelineTypes';
import { resolveInputLiveTargetId } from './useTimelineLiveLink';

const VEC_LABELS = ['X', 'Y', 'Z', 'W'] as const;
const RGBA_LABELS = ['R', 'G', 'B', 'A'] as const;
const COLOR_SWATCHES = [
  'rgba(255, 255, 255, 1)', 'rgba(239, 83, 80, 1)', 'rgba(240, 160, 32, 1)', 'rgba(62, 207, 142, 1)',
  'rgba(56, 189, 248, 1)', 'rgba(76, 139, 245, 1)', 'rgba(168, 85, 247, 1)', 'rgba(0, 0, 0, 1)',
];

const INT_RANGES: Record<string, { min: number; max: number }> = {
  byte: { min: 0, max: 255 },
  short: { min: -32768, max: 32767 },
  ushort: { min: 0, max: 65535 },
  int: { min: -2147483648, max: 2147483647 },
};

function clampByte(n: number): number {
  return Math.max(0, Math.min(255, Math.round(Number.isFinite(n) ? n : 0)));
}

function parseColorToRgba(value: unknown): [number, number, number, number] {
  if (Array.isArray(value) && value.length === 4) {
    return [
      clampByte(typeof value[0] === 'number' ? value[0] : 255),
      clampByte(typeof value[1] === 'number' ? value[1] : 255),
      clampByte(typeof value[2] === 'number' ? value[2] : 255),
      clampByte(typeof value[3] === 'number' ? value[3] : 255),
    ];
  }
  if (typeof value === 'string') {
    const parsed = parseRgbaOrHexString(value);
    if (parsed) return parsed;
  }
  return [255, 255, 255, 255];
}

function toRgbaString(rgba: readonly number[]): string {
  const r = clampByte(rgba[0] ?? 255);
  const g = clampByte(rgba[1] ?? 255);
  const b = clampByte(rgba[2] ?? 255);
  const a = Number((clampByte(rgba[3] ?? 255) / 255).toFixed(2));
  return `rgba(${r}, ${g}, ${b}, ${a})`;
}

function parseRgbaOrHexString(input: string): [number, number, number, number] | null {
  const s = input.trim();
  const rgbaMatch = /^rgba?\(\s*([\d.]+)\s*,\s*([\d.]+)\s*,\s*([\d.]+)(?:\s*,\s*([\d.]+))?\s*\)$/i.exec(s);
  if (rgbaMatch) {
    const r = clampByte(Number(rgbaMatch[1]));
    const g = clampByte(Number(rgbaMatch[2]));
    const b = clampByte(Number(rgbaMatch[3]));
    const aRaw = rgbaMatch[4] !== undefined ? Number(rgbaMatch[4]) : 1;
    const a = clampByte(aRaw <= 1 ? aRaw * 255 : aRaw);
    return [r, g, b, a];
  }
  const hexMatch = /^#([0-9a-f]{6})([0-9a-f]{2})?$/i.exec(s);
  if (hexMatch) {
    const hex = hexMatch[1];
    const aHex = hexMatch[2];
    return [
      parseInt(hex.slice(0, 2), 16),
      parseInt(hex.slice(2, 4), 16),
      parseInt(hex.slice(4, 6), 16),
      aHex ? parseInt(aHex, 16) : 255,
    ];
  }
  return null;
}

function Row({ label, title, alignStart = false, children }: { label: string; title?: string; alignStart?: boolean; children: ReactNode }) {
  return (
    <div className="prop-row" style={alignStart ? { alignItems: 'start' } : undefined}>
      <span className="prop-name" title={title} style={alignStart ? { paddingTop: 4 } : undefined}>{label}</span>
      {children}
    </div>
  );
}

function Sel<T extends string>({ value, options, onChange }: { value: T; options: readonly T[]; onChange: (v: T) => void }) {
  const data = useMemo(() => options.map((o) => ({ value: o, label: o })), [options]);
  return (
    <Select
      data={data}
      value={value}
      allowDeselect={false}
      onChange={(v) => { if (v) onChange(v as T); }}
    />
  );
}

function NumField({
  value, step = 0.05, min, max, allowDecimal = true, decimalScale = 4, hideControls = false, placeholder, rightSection, rightSectionWidth, onChange,
}: {
  value: number; step?: number; min?: number; max?: number; allowDecimal?: boolean; decimalScale?: number; hideControls?: boolean;
  placeholder?: string; rightSection?: ReactNode; rightSectionWidth?: number; onChange: (n: number) => void;
}) {
  const safe = Number.isFinite(value) ? (allowDecimal ? Number(value.toFixed(decimalScale)) : Math.round(value)) : 0;
  return (
    <NumberInput
      value={safe}
      step={step}
      min={min}
      max={max}
      allowDecimal={allowDecimal}
      decimalScale={allowDecimal ? decimalScale : 0}
      hideControls={hideControls}
      placeholder={placeholder}
      rightSection={rightSection}
      rightSectionWidth={rightSectionWidth}
      styles={{ input: { fontFamily: 'var(--font-mono)', fontVariantNumeric: 'tabular-nums' } }}
      onChange={(val) => {
        if (val === '' || val === '-') return;
        let n = typeof val === 'number' ? val : Number(val);
        if (!Number.isFinite(n)) return;
        if (!allowDecimal) n = Math.round(n);
        if (min !== undefined) n = Math.max(min, n);
        if (max !== undefined) n = Math.min(max, n);
        onChange(n);
      }}
    />
  );
}

function JsonFieldEditor({
  value, isPresent, nullable, onCommit,
}: {
  value: unknown;
  isPresent: boolean;
  nullable: boolean;
  onCommit: (next: unknown, removeKey?: boolean) => void;
}) {
  const serialized = useMemo(() => (isPresent ? JSON.stringify(value, null, 2) : ''), [isPresent, value]);
  const [draft, setDraft] = useState(serialized);
  const [dirty, setDirty] = useState(false);
  const [err, setErr] = useState<string | null>(null);

  const draftRef = useRef(draft);
  const dirtyRef = useRef(dirty);
  const onCommitRef = useRef(onCommit);
  draftRef.current = draft;
  dirtyRef.current = dirty;
  onCommitRef.current = onCommit;

  useEffect(() => {
    setDraft(serialized);
    setDirty(false);
    setErr(null);
  }, [serialized]);

  const validateText = useCallback((raw: string): { ok: true; remove: boolean; parsed?: unknown } | { ok: false; error: string } => {
    const trimmed = raw.trim();
    if (!trimmed) {
      if (nullable) return { ok: true, remove: false, parsed: null };
      return { ok: true, remove: true };
    }
    try {
      const parsed = JSON.parse(raw) as unknown;
      if (parsed === null && !nullable) {
        return { ok: false, error: '非空字段不允许显式 null' };
      }
      return { ok: true, remove: false, parsed };
    } catch (e) {
      return { ok: false, error: e instanceof Error ? e.message : 'JSON 格式错误' };
    }
  }, [nullable]);

  const commitIfDirty = useCallback((): boolean => {
    if (!dirtyRef.current) return true;
    const res = validateText(draftRef.current);
    if (!res.ok) {
      setErr(res.error);
      return false;
    }
    setErr(null);
    setDirty(false);
    dirtyRef.current = false;
    onCommitRef.current(res.parsed, res.remove);
    return true;
  }, [validateText]);

  useEffect(() => registerBeforeSaveFlusher(() => commitIfDirty()), [commitIfDirty]);

  return (
    <Stack gap={3} miw={0}>
      <Textarea
        size="xs"
        minRows={2}
        maxRows={8}
        autosize
        placeholder={nullable ? '输入 JSON 值或留空' : '未设置（运行时用默认值），输入有效 JSON 覆盖'}
        error={err ? true : undefined}
        styles={{ input: { fontFamily: 'var(--font-mono)', fontSize: 11, lineHeight: 1.4 } }}
        value={draft}
        onChange={(e) => {
          const next = e.currentTarget.value;
          setDraft(next);
          setDirty(true);
          dirtyRef.current = true;
          const res = validateText(next);
          setErr(res.ok ? null : res.error);
        }}
        onBlur={() => { commitIfDirty(); }}
      />
      {dirty && !err && (
        <Group justify="flex-end" gap={4}>
          <Button size="compact-xs" variant="light" color="indigo" onClick={() => { commitIfDirty(); }}>提交</Button>
        </Group>
      )}
      {err && <Text size="xs" c="red.7" style={{ fontSize: 10.5 }}>{err}</Text>}
    </Stack>
  );
}

function SchemaFieldControl({
  fieldKey, field, value, isPresent, onChange,
}: {
  fieldKey: string;
  field: TimelineFieldSchema;
  value: unknown;
  isPresent: boolean;
  onChange: (next: unknown, removeKey?: boolean) => void;
}) {
  const vt = field.valueType;
  const isNull = value === null || value === undefined;

  if (field.nullable && isNull) {
    return (
      <Group gap={6} wrap="nowrap">
        <Badge size="xs" variant="light" color="gray" ff="monospace">null</Badge>
        <Button
          size="compact-xs"
          variant="light"
          color="indigo"
          leftSection={<RotateCcw size={10} />}
          onClick={() => onChange(restoreNonNullDefaultForField(field))}
        >
          恢复默认
        </Button>
      </Group>
    );
  }

  const wrapNullable = (control: ReactNode) => {
    if (!field.nullable) return control;
    return (
      <Group gap={4} wrap="nowrap" align="center" miw={0}>
        <div style={{ flex: 1, minWidth: 0 }}>{control}</div>
        <Tooltip label="清空为 null">
          <ActionIcon variant="subtle" color="gray" w={20} h={20} onClick={() => onChange(null)} aria-label={`清空 ${field.name}`}>
            <X size={11} />
          </ActionIcon>
        </Tooltip>
      </Group>
    );
  };

  if (vt === 'bool') {
    return wrapNullable(
      <Switch
        checked={Boolean(value)}
        onChange={(e) => onChange(e.currentTarget.checked)}
        label={<Text size="xs" ff="monospace">{Boolean(value) ? 'true' : 'false'}</Text>}
      />,
    );
  }

  if (vt === 'byte' || vt === 'short' || vt === 'ushort' || vt === 'int') {
    const range = INT_RANGES[vt];
    return wrapNullable(
      <NumField
        value={typeof value === 'number' ? value : 0}
        step={1}
        min={range.min}
        max={range.max}
        allowDecimal={false}
        decimalScale={0}
        onChange={(n) => onChange(Math.round(n))}
      />,
    );
  }

  if (vt === 'float' || vt === 'double') {
    return wrapNullable(
      <NumField
        value={typeof value === 'number' ? value : 0}
        step={0.05}
        allowDecimal
        decimalScale={4}
        onChange={(n) => onChange(n)}
      />,
    );
  }

  if (vt === 'string') {
    return wrapNullable(
      <TextInput
        styles={{ input: { fontFamily: 'var(--font-mono)' } }}
        value={value == null ? '' : String(value)}
        onChange={(e) => onChange(e.currentTarget.value)}
      />,
    );
  }

  if (vt === 'enum') {
    const opts = (field.enumValues ?? []).slice();
    const cur = value == null ? (opts[0] ?? '') : String(value);
    if (cur && !opts.includes(cur)) opts.unshift(cur);
    return wrapNullable(
      <Select
        data={opts.map((o) => ({ value: o, label: o }))}
        value={cur || null}
        allowDeselect={false}
        searchable={opts.length > 6}
        onChange={(v) => { if (v !== null) onChange(v); }}
      />,
    );
  }

  if (vt === 'dir2') {
    const vec: [number, number] = Array.isArray(value)
      && typeof value[0] === 'number' && Number.isFinite(value[0])
      && typeof value[1] === 'number' && Number.isFinite(value[1])
      ? [value[0], value[1]]
      : [1, 0];
    return wrapNullable(
      <Direction2DField
        key={fieldKey}
        value={vec}
        onChange={(next) => onChange(next)}
      />,
    );
  }

  if (vt === 'vec2' || vt === 'vec3' || vt === 'vec4') {
    const len = vt === 'vec2' ? 2 : vt === 'vec3' ? 3 : 4;
    const arr = Array.from({ length: len }, (_, i) => (Array.isArray(value) && typeof value[i] === 'number' ? value[i] : 0));
    return wrapNullable(
      <div className={`prop-vec cols-${len}`}>
        {arr.map((num, idx) => (
          <NumField
            key={idx}
            value={num}
            step={0.05}
            hideControls
            placeholder={VEC_LABELS[idx]}
            onChange={(n) => {
              const next = arr.slice();
              next[idx] = n;
              onChange(next);
            }}
          />
        ))}
      </div>,
    );
  }

  if (vt === 'color') {
    const rgba = parseColorToRgba(value);
    return wrapNullable(
      <Stack gap={4} miw={0}>
        <ColorInput
          format="rgba"
          value={toRgbaString(rgba)}
          swatches={COLOR_SWATCHES}
          swatchesPerRow={8}
          styles={{ input: { fontFamily: 'var(--font-mono)' } }}
          onChange={(nextStr) => {
            const parsed = parseRgbaOrHexString(nextStr);
            if (parsed) onChange(parsed);
          }}
        />
        <div className="prop-vec cols-4">
          {rgba.map((ch, idx) => (
            <NumField
              key={idx}
              value={ch}
              step={1}
              min={0}
              max={255}
              allowDecimal={false}
              decimalScale={0}
              hideControls
              placeholder={RGBA_LABELS[idx]}
              onChange={(n) => {
                const next: [number, number, number, number] = [...rgba];
                next[idx] = clampByte(n);
                onChange(next);
              }}
            />
          ))}
        </div>
      </Stack>,
    );
  }

  if (vt === 'soundRef' || vt === 'projectileRef') {
    const refKind = vt === 'soundRef' ? 'soundRef' : 'projectileRef';
    return wrapNullable(
      <ContentRefField
        key={fieldKey}
        kind={refKind}
        value={value == null ? '' : String(value)}
        nullable={field.nullable}
        onChange={(next) => onChange(next)}
      />,
    );
  }

  return wrapNullable(
    <JsonFieldEditor
      key={fieldKey}
      value={value}
      isPresent={isPresent}
      nullable={field.nullable}
      onCommit={onChange}
    />,
  );
}

function EnvelopeEditor({ envelope, onChange }: { envelope: BlendEnvelopeData; onChange: (env: BlendEnvelopeData) => void }) {
  return (
    <div className="tl-detail-sec">
      <div className="tl-detail-hdr"><span>淡入 / 淡出包络 (BlendEnvelope)</span></div>
      <div className="prop-grid">
        <Row label="easeIn"><FrameNumberInput valueSec={envelope.easeIn} minFrames={0} onChangeSec={(easeIn) => onChange({ ...envelope, easeIn })} /></Row>
        <Row label="easeInType"><Sel value={envelope.easeInType} options={EASE_TYPES} onChange={(easeInType) => onChange({ ...envelope, easeInType })} /></Row>
        <Row label="easeOut"><FrameNumberInput valueSec={envelope.easeOut} minFrames={0} onChangeSec={(easeOut) => onChange({ ...envelope, easeOut })} /></Row>
        <Row label="easeOutType"><Sel value={envelope.easeOutType} options={EASE_TYPES} onChange={(easeOutType) => onChange({ ...envelope, easeOutType })} /></Row>
      </div>
    </div>
  );
}

function PolymorphicNodeDetail<T extends TimelineEventNodeData | TimelineWindowNodeData>({
  docPath, kind, scope, trackIdx, itemIdx, node, input, trackTarget, editorSchema, schemaStatus, onUpdate, onDelete,
}: {
  docPath: string | null;
  kind: 'event' | 'window';
  scope: TrackScope;
  trackIdx: number;
  itemIdx: number;
  node: T;
  input: TimelineInputData | null;
  trackTarget: string | null | undefined;
  editorSchema: TimelineEditorSchema | null;
  schemaStatus: string | null;
  onUpdate: (next: T) => void;
  onDelete: () => void;
}) {
  const currentTypeId = getNodeTypeId(node);
  const instanceKey = `${docPath ?? ''}|${kind}:${scope}:${trackIdx}:${itemIdx}|${currentTypeId}`;

  const allDefs = useMemo(
    () => (editorSchema ? (kind === 'event' ? editorSchema.events : editorSchema.windows) : []),
    [editorSchema, kind],
  );
  const defById = useMemo(() => {
    const map = new Map<string, TimelinePolymorphicNodeSchema>();
    for (const d of allDefs) map.set(d.typeId, d);
    return map;
  }, [allDefs]);

  const currentDef = currentTypeId ? (defById.get(currentTypeId) ?? null) : null;
  const isUnregistered = Boolean(editorSchema && (!currentTypeId || !currentDef));
  const isIncompatible = Boolean(currentDef && !isNodeCompatibleWithTrack(currentDef, scope, input?.type, trackTarget));
  const hasSchemaFields = Boolean(currentDef && (currentDef.fields?.length ?? 0) > 0);

  const handleFieldChange = (fieldName: string, nextValue: unknown, removeKey = false) => {
    mutatePolymorphicNodeIfMatched<T>(docPath, kind, scope, trackIdx, itemIdx, currentTypeId, (latest) => {
      const next: Record<string, unknown> = { ...latest, [TIMELINE_POLYMORPHIC_TYPE_KEY]: currentTypeId };
      delete next.type;
      if (removeKey) delete next[fieldName];
      else next[fieldName] = nextValue;
      return next as T;
    });
  };

  const badgeColor = kind === 'event' ? 'orange' : 'violet';
  const fallbackTitle = kind === 'event' ? 'Event 事件节点' : 'Window 持续窗口';
  const displayTitle = currentDef?.typeName ?? (currentTypeId || fallbackTitle);
  const targetScopeDesc = scope === 'global'
    ? 'Global (TimelineContext)'
    : `${input?.id ?? '?'} (${input?.type ?? '?'})${trackTarget ? `.${trackTarget}` : ''}`;

  return (
    <div className="panel">
      <ScrollArea style={{ flex: 1, minHeight: 0 }}>
        <div className="tl-detail-sec" style={hasSchemaFields ? undefined : { borderBottom: 'none' }}>
          <div className="tl-detail-hdr">
            <Group gap={6} wrap="nowrap" miw={0} style={{ flex: 1 }}>
              <Text size="xs" fw={600} truncate title={displayTitle} style={{ color: 'var(--text)' }}>
                {displayTitle}
              </Text>
              <Badge variant="light" color={badgeColor} style={{ flexShrink: 0 }}>
                {kind === 'event' ? 'Event' : 'Window'}
              </Badge>
            </Group>
            <Button variant="light" color="red" h={22} px={8} style={{ flexShrink: 0 }} leftSection={<Trash2 size={11} />} onClick={onDelete}>删除</Button>
          </div>

          <Group gap={6} align="center" wrap="wrap">
            <Code fz={10.5} style={{ userSelect: 'text' }}>{currentTypeId || '(空)'}</Code>
            {currentDef && (currentDef.targetTypeNames?.length ?? 0) > 0 && (
              <Badge size="xs" variant="outline" color="gray" styles={{ label: { textTransform: 'none', fontFamily: 'var(--font-mono)' } }}>
                {currentDef.targetTypeNames.join(' | ')}
              </Badge>
            )}
          </Group>

          {currentDef?.summary && (
            <Text size="xs" c="dimmed" style={{ fontSize: 11, lineHeight: 1.45 }}>{currentDef.summary}</Text>
          )}

          {isUnregistered && (
            <Alert color="red" variant="light" py={5} px={8} icon={<AlertCircle size={13} />}>
              <Text size="xs" c="red.8" style={{ lineHeight: 1.4 }}>
                未注册类型 <Code fz={10}>{currentTypeId || '(空)'}</Code>，请在轨道上右键删除后重新添加。
              </Text>
            </Alert>
          )}

          {isIncompatible && currentDef && (
            <Alert color="yellow" variant="light" py={5} px={8} icon={<AlertTriangle size={13} />}>
              <Text size="xs" c="yellow.9" style={{ lineHeight: 1.4 }}>
                目标不兼容：当前轨道目标为 <Code fz={10}>{targetScopeDesc}</Code>，该节点要求目标类型{' '}
                <Code fz={10}>{(currentDef.targetTypeNames?.length ?? 0) > 0 ? currentDef.targetTypeNames.join(' | ') : '未知'}</Code>（不阻断编辑）。
              </Text>
            </Alert>
          )}

          {!editorSchema && (
            <Alert color="orange" variant="light" py={5} px={8} icon={<AlertTriangle size={13} />}>
              <Text size="xs" style={{ lineHeight: 1.4 }}>
                离线 Schema 未就绪（{schemaStatus ?? 'not_built'}），请先构建主 Mod 后点击刷新 Schema。
              </Text>
            </Alert>
          )}

          <Divider />

          <div className="prop-grid">
            {kind === 'event' ? (
              <Row label="t">
                <FrameNumberInput
                  valueSec={(node as TimelineEventNodeData).t ?? 0}
                  minFrames={0}
                  onChangeSec={(t) => {
                    const next: Record<string, unknown> = { ...node, [TIMELINE_POLYMORPHIC_TYPE_KEY]: currentTypeId, t };
                    delete next.type;
                    onUpdate(next as T);
                  }}
                />
              </Row>
            ) : (
              <>
                <Row label="start">
                  <FrameNumberInput
                    valueSec={(node as TimelineWindowNodeData).start ?? 0}
                    minFrames={0}
                    onChangeSec={(start) => {
                      const startF = secToFrame(start);
                      const prevEndF = secToFrame((node as TimelineWindowNodeData).end ?? start);
                      const next: Record<string, unknown> = {
                        ...node,
                        [TIMELINE_POLYMORPHIC_TYPE_KEY]: currentTypeId,
                        start: frameToSec(startF),
                        end: frameToSec(Math.max(startF, prevEndF)),
                      };
                      delete next.type;
                      onUpdate(next as T);
                    }}
                  />
                </Row>
                <Row label="end">
                  <FrameNumberInput
                    valueSec={(node as TimelineWindowNodeData).end ?? 0}
                    minFrames={secToFrame((node as TimelineWindowNodeData).start ?? 0)}
                    onChangeSec={(end) => {
                      const prevStartF = secToFrame((node as TimelineWindowNodeData).start ?? 0);
                      const endF = Math.max(prevStartF, secToFrame(end));
                      const next: Record<string, unknown> = {
                        ...node,
                        [TIMELINE_POLYMORPHIC_TYPE_KEY]: currentTypeId,
                        end: frameToSec(endF),
                      };
                      delete next.type;
                      onUpdate(next as T);
                    }}
                  />
                </Row>
              </>
            )}
          </div>
        </div>

        {hasSchemaFields && currentDef && (
          <div className="tl-detail-sec" style={{ borderBottom: 'none' }}>
            <div className="tl-detail-hdr">
              <span>节点参数 ({currentDef.fields.length})</span>
              <Badge size="xs" variant="light" color="indigo">{currentDef.typeName}</Badge>
            </div>
            <div className="prop-grid">
              {currentDef.fields.map((field) => {
                const isPresent = field.name in node;
                const rawVal = isPresent
                  ? node[field.name]
                  : (hasFieldDefault(field) ? defaultValueForField(field) : undefined);
                const tallControl = field.valueType === 'color'
                  || field.valueType === 'json'
                  || field.valueType === 'soundRef'
                  || field.valueType === 'projectileRef'
                  || field.valueType === 'dir2'
                  || Boolean(field.summary);
                return (
                  <Row
                    key={field.name}
                    label={field.name}
                    title={field.summary ? `${field.name} (${field.valueType}) — ${field.summary}` : `${field.name} (${field.valueType})`}
                    alignStart={tallControl}
                  >
                    <Stack gap={2} miw={0}>
                      <SchemaFieldControl
                        fieldKey={`${instanceKey}|${field.name}`}
                        field={field}
                        value={rawVal}
                        isPresent={isPresent}
                        onChange={(v, removeKey) => handleFieldChange(field.name, v, removeKey)}
                      />
                      {field.summary && (
                        <Text size="xs" c="dimmed" style={{ fontSize: 10.5, lineHeight: 1.35 }}>{field.summary}</Text>
                      )}
                    </Stack>
                  </Row>
                );
              })}
            </div>
          </div>
        )}
      </ScrollArea>
    </div>
  );
}

function InputDetailView({
  inputIdx, input, inputs, editorSchema, liveTargetId,
}: {
  inputIdx: number;
  input: TimelineInputData;
  inputs: readonly TimelineInputData[];
  editorSchema: TimelineEditorSchema | null;
  liveTargetId: string | null;
}) {
  const inputSchema = findInputSchema(editorSchema, input.type);
  const issue = getInputValidationIssue(input, inputIdx, inputs, editorSchema);

  const typeSelectData = useMemo(() => {
    const flat = flattenInputInheritanceTree(buildInputInheritanceTree(editorSchema?.inputs ?? []));
    const items = flat.map(({ input: s, depth }) => ({
      value: s.typeId,
      label: `${depth > 0 ? `${'· '.repeat(depth)}` : ''}${s.typeId}`,
    }));
    const curType = (input.type ?? '').trim();
    if (curType && !items.some((it) => it.value === curType)) {
      items.unshift({ value: curType, label: `${curType} (未注册)` });
    }
    return items;
  }, [editorSchema?.inputs, input.type]);

  const [draftId, setDraftId] = useState(input.id);
  const draftIdRef = useRef(draftId);
  draftIdRef.current = draftId;

  useEffect(() => {
    setDraftId(input.id);
    draftIdRef.current = input.id;
  }, [inputIdx, input.id]);

  const commitDraftId = useCallback((): boolean => {
    const oldId = input.id;
    const nextId = draftIdRef.current.trim();
    if (nextId !== draftIdRef.current) {
      setDraftId(nextId);
      draftIdRef.current = nextId;
    }
    if (nextId === oldId) return true;
    const isDuplicate = nextId.length > 0 && inputs.some((other, idx) => idx !== inputIdx && other.id === nextId);
    const oldIdStillUsed = oldId.length > 0 && inputs.some((other, idx) => idx !== inputIdx && other.id === oldId);
    mutateInput(inputIdx, (inp) => ({ ...inp, id: nextId }));
    // 重名时仅写入 input.id 以展示冲突告警，绝不覆盖或清空兄弟 Input 的折叠态与 LiveLink 映射。
    if (!isDuplicate && oldId && nextId) {
      const tlState = useTimelineStore.getState();
      tlState.setInputCollapsed(nextId, Boolean(tlState.collapsedInputs[oldId]));
      const ed = useEditorStore.getState();
      const mapped = ed.liveLink.timelineInputMappings[oldId];
      if (mapped && !ed.liveLink.timelineInputMappings[nextId]) {
        if (!oldIdStillUsed) ed.setTimelineInputMapping(oldId, '');
        ed.setTimelineInputMapping(nextId, mapped);
      }
    }
    return true;
  }, [input.id, inputIdx, inputs]);

  useEffect(() => registerBeforeSaveFlusher(() => commitDraftId()), [commitDraftId]);

  const handleTypeChange = (nextType: string) => {
    if (!nextType || nextType === input.type) return;
    mutateInput(inputIdx, (inp) => ({ ...inp, type: nextType }));
  };

  return (
    <div className="panel">
      <ScrollArea style={{ flex: 1, minHeight: 0 }}>
        <div className="tl-detail-sec">
          <div className="tl-detail-hdr">
            <span>输入集合 (TimelineInput)</span>
            {inputSchema?.resetOnComplete && (
              <Badge size="xs" variant="light" color="teal">ResetOnComplete</Badge>
            )}
          </div>
          <div className="prop-grid">
            <Row label="id">
              <TextInput
                styles={{ input: { fontFamily: 'var(--font-mono)' } }}
                value={draftId}
                error={issue && issue.includes('ID') ? true : undefined}
                onChange={(e) => {
                  const val = e.currentTarget.value;
                  setDraftId(val);
                  draftIdRef.current = val;
                }}
                onBlur={() => { commitDraftId(); }}
                onKeyDown={(e) => {
                  if (e.nativeEvent.isComposing || e.keyCode === 229) return;
                  if (e.key === 'Enter') {
                    e.preventDefault();
                    commitDraftId();
                  } else if (e.key === 'Escape') {
                    e.preventDefault();
                    setDraftId(input.id);
                    draftIdRef.current = input.id;
                  }
                }}
              />
            </Row>
            <Row label="type">
              <Select
                data={typeSelectData}
                value={input.type || null}
                allowDeselect={false}
                searchable
                styles={{ input: { fontFamily: 'var(--font-mono)' } }}
                comboboxProps={{ width: 280, zIndex: 1400 }}
                onChange={(val) => { if (val) handleTypeChange(val); }}
              />
            </Row>
          </div>
          {issue && (
            <Alert color="red" variant="light" py={5} px={8} icon={<AlertCircle size={13} />}>
              <Text size="xs" c="red.8" style={{ lineHeight: 1.4 }}>{issue}</Text>
            </Alert>
          )}
          {inputSchema?.summary && (
            <Text size="xs" c="dimmed" style={{ fontSize: 11, lineHeight: 1.45 }}>{inputSchema.summary}</Text>
          )}
        </div>

        <Stack gap={6} p={10}>
          <Group justify="space-between"><Text size="xs" c="dimmed">轨道数</Text><Text size="xs" ff="monospace" fw={500}>{input.tracks?.length ?? 0}</Text></Group>
          {inputSchema && (
            <>
              <Group justify="space-between"><Text size="xs" c="dimmed">默认 ID</Text><Code fz={10.5}>{inputSchema.defaultId}</Code></Group>
              {inputSchema.baseTypeId && (
                <Group justify="space-between"><Text size="xs" c="dimmed">基类输入</Text><Code fz={10.5}>{inputSchema.baseTypeId}</Code></Group>
              )}
            </>
          )}
          <Group justify="space-between">
            <Text size="xs" c="dimmed">Live Target</Text>
            <Badge variant={liveTargetId ? 'light' : 'default'} color={liveTargetId ? 'teal' : 'gray'}>
              {liveTargetId ?? '未匹配'}
            </Badge>
          </Group>
        </Stack>

        {inputSchema && (
          <div className="tl-detail-sec" style={{ borderTop: '1px solid var(--border-subtle)', borderBottom: 'none' }}>
            <div className="tl-detail-hdr">
              <span>暴露成员 ({inputSchema.members.length})</span>
            </div>
            <Stack gap={5}>
              {inputSchema.members.map((m) => (
                <div key={m.key} className="tl-kf-card" style={{ gap: 3, padding: '6px 8px' }}>
                  <Group justify="space-between" gap={6} wrap="nowrap">
                    <Text size="xs" ff="monospace" fw={600} style={{ color: 'var(--text)' }}>{m.key}</Text>
                    <Group gap={4} wrap="nowrap">
                      {m.isAnimationRuntime && (
                        <Badge size="xs" variant="light" color="teal">Anim</Badge>
                      )}
                      <Badge size="xs" variant="outline" color="gray" styles={{ label: { textTransform: 'none', fontFamily: 'var(--font-mono)' } }}>
                        {m.leafTypeName}
                      </Badge>
                    </Group>
                  </Group>
                  {m.summary && (
                    <Text size="xs" c="dimmed" style={{ fontSize: 10.5, lineHeight: 1.35 }}>{m.summary}</Text>
                  )}
                </div>
              ))}
            </Stack>
          </div>
        )}
      </ScrollArea>
    </div>
  );
}

function InlineAnimContextBar({
  animPath, clip, isDirty, isShared,
}: {
  animPath: string;
  clip: TimelineAnimationClipData;
  isDirty: boolean;
  isShared: boolean;
}) {
  const speed = typeof clip.speed === 'number' && Number.isFinite(clip.speed) ? clip.speed : 1;
  const clipIn = typeof clip.clipIn === 'number' && Number.isFinite(clip.clipIn) ? clip.clipIn : 0;
  const hasNonDefaultTiming = Math.abs(speed - 1) > 1e-4 || Math.abs(clipIn) > 1e-4;

  return (
    <div className="tl-inline-detail-ctx">
      <Group justify="space-between" align="center" gap={6} wrap="nowrap">
        <Group gap={5} wrap="nowrap" miw={0} style={{ flex: 1 }}>
          <Tooltip label={animPath}>
            <Text size="xs" ff="monospace" fw={600} truncate style={{ color: '#004D40' }}>
              {basenameOf(animPath)}
            </Text>
          </Tooltip>
          {isDirty && (
            <Tooltip label="有未保存更改">
              <span className="tl-inline-dirty-dot" />
            </Tooltip>
          )}
          {isShared && (
            <Tooltip label="共享资产 · 修改将同步影响所有引用此动画的片段">
              <Badge size="xs" variant="light" color="orange" style={{ flexShrink: 0 }}>共享</Badge>
            </Tooltip>
          )}
        </Group>
        <Group gap={4} wrap="nowrap" style={{ flexShrink: 0 }}>
          <Tooltip label={isDirty ? `保存 ${basenameOf(animPath)}` : '无未保存更改'}>
            <Button
              size="compact-xs"
              variant={isDirty ? 'filled' : 'default'}
              color={isDirty ? 'indigo' : undefined}
              disabled={!isDirty}
              leftSection={<Save size={11} />}
              onClick={() => void useEditorStore.getState().saveDocumentByPath(animPath)}
            >
              保存
            </Button>
          </Tooltip>
          <Tooltip label="在独立标签页打开">
            <ActionIcon
              variant="default"
              w={22}
              h={22}
              onClick={() => void useEditorStore.getState().openAsset(animPath)}
              aria-label="在独立标签页打开"
            >
              <ExternalLink size={11} />
            </ActionIcon>
          </Tooltip>
        </Group>
      </Group>
      {hasNonDefaultTiming && (
        <Group gap={5} wrap="wrap">
          {Math.abs(speed) <= 1e-6 ? (
            <Badge size="xs" variant="light" color="yellow" ff="monospace">
              speed = 0（冻结 · 关键帧时间为 .anim 内部时间）
            </Badge>
          ) : (
            <Badge size="xs" variant="light" color="teal" ff="monospace">
              {`speed ${speed}x${Math.abs(clipIn) > 1e-4 ? ` · clipIn ${formatFrameWithSec(secToSignedFrame(clipIn))}` : ''} · 数值按 .anim 自身时间轴`}
            </Badge>
          )}
        </Group>
      )}
    </div>
  );
}

export function TimelineDetailPanel() {
  const activeAssetPath = useEditorStore((s) => s.activeAssetPath);
  const activeKind = useEditorStore((s) => s.activeKind);
  const document = useEditorStore((s) => s.document);
  const openTabs = useEditorStore((s) => s.openTabs);
  const linkedDocs = useEditorStore((s) => s.linkedDocs);
  const assetTree = useEditorStore((s) => s.assetTree);
  const liveLink = useEditorStore((s) => s.liveLink);
  const timelineSchemaSnap = useEditorStore((s) => s.timelineSchema.snapshot);
  const selection = useTimelineStore((s) => s.selection);
  const currentTime = useTimelineStore((s) => s.currentTime);
  const expandedInlineClips = useTimelineStore((s) => s.expandedInlineClips);
  const expandedInlineCurves = useTimelineStore((s) => s.expandedInlineCurves);

  const editorSchema = timelineSchemaSnap?.status === 'ready' ? timelineSchemaSnap.schema : null;
  const animNodes = useMemo(() => collectAnimNodes(assetTree), [assetTree]);
  const animOptions = useMemo(() => animNodes.map((n) => ({ value: n.path, label: n.path })), [animNodes]);
  const doc = activeKind === 'timeline' && document ? (document as TimelineData) : null;

  const resolveSharedAnimEntry = useCallback((animPath: string): SharedDocumentEntry | null => {
    const key = canonicalDocKey(animPath);
    if (!key) return null;
    const tab = openTabs.find((t) => canonicalDocKey(t.path) === key);
    if (tab) return tab;
    return linkedDocs[key] ?? null;
  }, [openTabs, linkedDocs]);

  const animRefCounts = useMemo(() => {
    const counts = new Map<string, number>();
    const scan = (tracks?: TimelineData['tracks']) => {
      for (const tr of tracks ?? []) {
        if (tr.kind !== 'animation') continue;
        for (const c of tr.clips ?? []) {
          const k = canonicalDocKey(c.clip ?? '');
          if (k) counts.set(k, (counts.get(k) ?? 0) + 1);
        }
      }
    };
    scan(doc?.tracks);
    for (const inp of doc?.inputs ?? []) scan(inp.tracks);
    return counts;
  }, [doc]);

  const renderContent = (): ReactNode => {
    if (!doc) {
      return (
        <div className="panel">
          <div className="panel-empty">
            <Text size="xs" c="dimmed">未打开 .timeline 资产</Text>
          </div>
        </div>
      );
    }

    const globalTracks = doc.tracks ?? [];
    const inputs = doc.inputs ?? [];

    if (selection.kind === 'timeline') {
      const inputTrackCount = inputs.reduce((acc, inp) => acc + (inp.tracks?.length ?? 0), 0);
      return (
        <div className="panel">
          <ScrollArea style={{ flex: 1, minHeight: 0 }}>
            <div className="tl-detail-sec">
              <div className="tl-detail-hdr">
                <span>Timeline 根节点</span>
              </div>
              <div className="prop-grid">
                <Row label="name"><TextInput value={doc.name ?? ''} onChange={(e) => updateTimelineDoc((p) => ({ ...p, name: e.currentTarget.value }))} /></Row>
                <Row label="duration" title="0f 表示由轨道内容自动计算总时长">
                  <FrameNumberInput
                    valueSec={doc.duration ?? 0}
                    minFrames={0}
                    secHintLabel={(doc.duration ?? 0) <= 0 ? 'auto' : undefined}
                    onChangeSec={(duration) => updateTimelineDoc((p) => ({ ...p, duration }))}
                  />
                </Row>
                <Row label="wrapMode"><Sel value={normalizeWrapMode(doc.wrap)} options={SAFE_WRAP_MODES} onChange={(wrap: SafeWrapMode) => updateTimelineDoc((p) => ({ ...p, wrap }))} /></Row>
              </div>
            </div>
            <Stack gap={6} p={10}>
              <Group justify="space-between"><Text size="xs" c="dimmed">全局轨道数</Text><Text size="xs" ff="monospace" fw={500}>{globalTracks.length}</Text></Group>
              <Group justify="space-between"><Text size="xs" c="dimmed">输入集合数</Text><Text size="xs" ff="monospace" fw={500}>{inputs.length}</Text></Group>
              <Group justify="space-between"><Text size="xs" c="dimmed">轨道总数</Text><Text size="xs" ff="monospace" fw={500}>{globalTracks.length + inputTrackCount}</Text></Group>
            </Stack>
          </ScrollArea>
        </div>
      );
    }

    if (selection.kind === 'globalGroup') {
      const addGlobalTrack = (kind: 'event' | 'window') => {
        const nextIdx = globalTracks.length;
        updateTimelineDoc((p) => ({ ...p, tracks: [...(p.tracks ?? []), createTrack(kind)] }));
        useTimelineStore.getState().setGlobalCollapsed(false);
        useTimelineStore.getState().setSelection({ kind: 'track', scope: 'global', trackIdx: nextIdx });
      };
      return (
        <div className="panel">
          <ScrollArea style={{ flex: 1, minHeight: 0 }}>
            <div className="tl-detail-sec">
              <div className="tl-detail-hdr">
                <Group gap={6}>
                  <Globe size={13} color="var(--accent)" />
                  <span>Global 全局轨道</span>
                </Group>
                <Badge size="xs" variant="light" color="blue" styles={{ label: { textTransform: 'none', fontFamily: 'var(--font-mono)' } }}>
                  {editorSchema?.globalTarget.typeName ?? 'TimelineContext'}
                </Badge>
              </div>
              <Text size="xs" c="dimmed" style={{ fontSize: 11, lineHeight: 1.45 }}>
                顶层全局轨道直接绑定至 <Code fz={10}>{editorSchema?.globalTarget.fullTypeName ?? 'Apotheosis.Runtime.Timeline.TimelineContext'}</Code>，
                仅支持 Event / Window 轨道（无需指定 target）。
              </Text>
              <Group gap={6}>
                <Button size="compact-xs" variant="light" color="orange" leftSection={<Plus size={11} />} onClick={() => addGlobalTrack('event')}>
                  新增事件轨
                </Button>
                <Button size="compact-xs" variant="light" color="violet" leftSection={<Plus size={11} />} onClick={() => addGlobalTrack('window')}>
                  新增窗口轨
                </Button>
              </Group>
            </div>
            <Stack gap={6} p={10}>
              <Group justify="space-between"><Text size="xs" c="dimmed">全局轨道数</Text><Text size="xs" ff="monospace" fw={500}>{globalTracks.length}</Text></Group>
            </Stack>
          </ScrollArea>
        </div>
      );
    }

    if (selection.kind === 'input') {
      const input = inputs[selection.inputIdx];
      if (!input) {
        return <div className="panel"><div className="panel-empty"><Text size="xs" c="dimmed">请选择有效的输入集合</Text></div></div>;
      }
      const liveTargetId = liveLink.connectionState === 'connected'
        ? resolveInputLiveTargetId(input, liveLink.timelineInputMappings, liveLink.targets, editorSchema)
        : null;
      return (
        <InputDetailView
          inputIdx={selection.inputIdx}
          input={input}
          inputs={inputs}
          editorSchema={editorSchema}
          liveTargetId={liveTargetId}
        />
      );
    }

    // Track-level and item-level views
    const scope: TrackScope = 'scope' in selection ? selection.scope : selection.inputIdx;
    const input = scope === 'global' ? null : (inputs[scope] ?? null);
    const inputSchema = input ? findInputSchema(editorSchema, input.type) : null;
    const track = getTrackAtScope(doc, scope, selection.trackIdx);

    if (!track) {
      return (
        <div className="panel">
          <div className="panel-empty"><Text size="xs" c="dimmed">请选择有效的轨道或片段</Text></div>
        </div>
      );
    }

    if (selection.kind === 'track') {
      const targetIssue = getTrackTargetIssue(track, scope, inputSchema, Boolean(editorSchema));
      const curTarget = (track.target ?? '').trim();
      const memberOptions = (() => {
        if (!inputSchema) return [] as Array<{ value: string; label: string }>;
        const eligible = track.kind === 'animation'
          ? inputSchema.members.filter((m) => m.isAnimationRuntime)
          : inputSchema.members.filter((m) => {
            if (!m.isAnimationRuntime) return true;
            const defs = editorSchema ? (track.kind === 'event' ? editorSchema.events : editorSchema.windows) : [];
            return defs.some((d) => isNodeCompatibleWithTrack(d, scope, input?.type, m.key));
          });
        const opts = eligible.map((m) => ({ value: m.key, label: `${m.key} (${m.leafTypeName})` }));
        if (scope !== 'global' && curTarget && !opts.some((o) => o.value === curTarget)) {
          const existing = findInputMemberSchema(inputSchema, curTarget);
          opts.unshift({
            value: curTarget,
            label: existing ? `${curTarget} (${existing.leafTypeName} · 不兼容)` : `${curTarget} (未知成员)`,
          });
        }
        return opts;
      })();
      const selectedMember = scope !== 'global' ? findInputMemberSchema(inputSchema, curTarget) : null;

      return (
        <div className="panel">
          <ScrollArea style={{ flex: 1, minHeight: 0 }}>
            <div className="tl-detail-sec" style={{ borderBottom: 'none' }}>
              <div className="tl-detail-hdr">
                <Group gap={6}>
                  <span className="tl-badge" style={{ background: `${TRACK_META[track.kind].color}1F`, color: TRACK_META[track.kind].color }}>{TRACK_META[track.kind].badge}</span>
                  <span>{TRACK_META[track.kind].label} ({track.kind})</span>
                </Group>
                <Button
                  variant="filled"
                  color="indigo"
                  h={22}
                  px={8}
                  leftSection={<Plus size={11} />}
                  onClick={(e) => {
                    const rect = e.currentTarget.getBoundingClientRect();
                    addItemToTrack(scope, selection.trackIdx, track, currentTime, animNodes[0]?.path ?? '', 'detail', { x: rect.right - 264, y: rect.bottom + 4 });
                  }}
                >
                  新增项
                </Button>
              </div>
              <div className="prop-grid">
                <Row label="name">
                  <TextInput value={track.name ?? ''} onChange={(e) => mutateTrack(scope, selection.trackIdx, (tr) => ({ ...tr, name: e.currentTarget.value }))} />
                </Row>
                <Row label="target">
                  {scope === 'global' ? (
                    <Badge variant="light" color="blue" styles={{ label: { textTransform: 'none', fontFamily: 'var(--font-mono)' } }}>
                      Global · TimelineContext
                    </Badge>
                  ) : (
                    <Select
                      placeholder="选择输入成员..."
                      data={memberOptions}
                      value={curTarget || null}
                      allowDeselect={false}
                      styles={{ input: { fontFamily: 'var(--font-mono)' } }}
                      comboboxProps={{ width: 280, zIndex: 1400 }}
                      onChange={(val) => {
                        if (val) mutateTrack(scope, selection.trackIdx, (tr) => ({ ...tr, target: val }));
                      }}
                    />
                  )}
                </Row>
                {selectedMember?.summary && (
                  <Row label="成员说明">
                    <Text size="xs" c="dimmed" style={{ fontSize: 11, lineHeight: 1.35 }}>{selectedMember.summary}</Text>
                  </Row>
                )}
                <Row label="muted">
                  <Switch
                    checked={Boolean(track.muted)}
                    onChange={(e) => mutateTrack(scope, selection.trackIdx, (tr) => ({ ...tr, muted: e.currentTarget.checked }))}
                    label={<Text size="xs">{track.muted ? '已禁用' : '已启用'}</Text>}
                  />
                </Row>
                {track.kind === 'animation' && (
                  <>
                    <Row label="layer"><NumField value={track.layer ?? 1} step={1} allowDecimal={false} decimalScale={0} onChange={(layer) => mutateTrack<TimelineAnimationTrackData>(scope, selection.trackIdx, (tr) => ({ ...tr, layer: Math.round(layer) }))} /></Row>
                    <Row label="blend"><Sel value={track.blend ?? 'Override'} options={BLEND_MODES} onChange={(blend: ClipBlendMode) => mutateTrack<TimelineAnimationTrackData>(scope, selection.trackIdx, (tr) => ({ ...tr, blend }))} /></Row>
                    <Row label="fadeIn"><FrameNumberInput valueSec={track.fadeIn ?? 0} minFrames={0} onChangeSec={(fadeIn) => mutateTrack<TimelineAnimationTrackData>(scope, selection.trackIdx, (tr) => ({ ...tr, fadeIn }))} /></Row>
                    <Row label="fadeOut"><FrameNumberInput valueSec={track.fadeOut ?? 0} minFrames={0} onChangeSec={(fadeOut) => mutateTrack<TimelineAnimationTrackData>(scope, selection.trackIdx, (tr) => ({ ...tr, fadeOut }))} /></Row>
                    <Row label="ease"><Sel value={track.ease ?? 'Linear'} options={EASE_TYPES} onChange={(ease: EaseType) => mutateTrack<TimelineAnimationTrackData>(scope, selection.trackIdx, (tr) => ({ ...tr, ease }))} /></Row>
                    <Row label="transition"><Sel value={track.transition ?? 'CrossFade'} options={TRANSITION_MODES} onChange={(transition: TransitionMode) => mutateTrack<TimelineAnimationTrackData>(scope, selection.trackIdx, (tr) => ({ ...tr, transition }))} /></Row>
                    <Row label="mask">
                      <TextInput
                        styles={{ input: { fontFamily: 'var(--font-mono)' } }}
                        placeholder="逗号分隔属性白名单 (空=全部)"
                        value={(track.mask ?? []).join(', ')}
                        onChange={(e) => {
                          const list = e.currentTarget.value.split(',').map((x) => x.trim()).filter(Boolean);
                          mutateTrack<TimelineAnimationTrackData>(scope, selection.trackIdx, (tr) => ({ ...tr, mask: list.length > 0 ? list : null }));
                        }}
                      />
                    </Row>
                  </>
                )}
              </div>
              {targetIssue && (
                <Alert color="yellow" variant="light" py={5} px={8} icon={<AlertTriangle size={13} />}>
                  <Text size="xs" c="yellow.9" style={{ lineHeight: 1.4 }}>{targetIssue}</Text>
                </Alert>
              )}
            </div>
          </ScrollArea>
        </div>
      );
    }

    if (selection.kind === 'animationClip' && track.kind === 'animation') {
      const clip = (track.clips ?? [])[selection.itemIdx];
      if (!clip) return <div className="panel"><div className="panel-empty"><Text size="xs" c="dimmed">动画片段不存在</Text></div></div>;
      const patchAnimClip = (patch: Partial<TimelineAnimationClipData>) => mutateTrack<TimelineAnimationTrackData>(selection.inputIdx, selection.trackIdx, (tr) => {
        const clips = (tr.clips ?? []).slice();
        clips[selection.itemIdx] = { ...clips[selection.itemIdx], ...patch };
        return { ...tr, clips };
      });
      const canonicalClip = toCanonicalAssetPath(clip.clip);
      const matchedAnim = animNodes.find((n) => n.path.toLowerCase() === canonicalClip.toLowerCase())?.path ?? null;
      const isMissingAnim = Boolean(canonicalClip && !matchedAnim);
      const clipSelectData = isMissingAnim
        ? [{ value: canonicalClip, label: `${canonicalClip} (缺失)` }, ...animOptions]
        : animOptions;
      const clipSelectValue = matchedAnim ?? (canonicalClip || null);
      const clipKey = makeInlineClipKey(selection.inputIdx, selection.trackIdx, selection.itemIdx);
      const isInlineExpanded = Boolean(expandedInlineClips[clipKey]);

      return (
        <div className="panel">
          <ScrollArea style={{ flex: 1, minHeight: 0 }}>
            <div className="tl-detail-sec">
              <div className="tl-detail-hdr">
                <Group gap={6}><span>AnimationClip</span><Badge variant="light" color="teal">L{track.layer ?? 1}</Badge></Group>
                <Button variant="light" color="red" h={22} px={8} leftSection={<Trash2 size={11} />} onClick={() => deleteSelectedItem()}>删除</Button>
              </div>
              <div className="prop-grid">
                <Row label="clip" title="引用的工作区 .anim 动画资产路径" alignStart>
                  <Stack gap={5} miw={0}>
                    <Select
                      searchable
                      clearable
                      placeholder={animNodes.length > 0 ? '从工作区选择 .anim...' : '工作区暂无 .anim'}
                      data={clipSelectData}
                      value={clipSelectValue}
                      styles={{ input: { fontFamily: 'var(--font-mono)' } }}
                      comboboxProps={{ width: 280, zIndex: 1400 }}
                      onChange={(val) => {
                        const prevPath = (clip.clip ?? '').trim();
                        const nextPath = val ? toCanonicalAssetPath(val) : '';
                        patchAnimClip({ clip: nextPath });
                        if (prevPath && canonicalDocKey(prevPath) !== canonicalDocKey(nextPath)) {
                          preserveOrphanDirtyLinkedAnims([prevPath]);
                        }
                      }}
                    />
                    {canonicalClip && (
                      <Group gap={4} wrap="nowrap">
                        <Button
                          size="compact-xs"
                          variant={isInlineExpanded ? 'light' : 'default'}
                          color={isInlineExpanded ? 'teal' : undefined}
                          leftSection={isInlineExpanded ? <ChevronUp size={11} /> : <ChevronDown size={11} />}
                          onClick={() => {
                            const tlStore = useTimelineStore.getState();
                            if (isInlineExpanded) {
                              tlStore.collapseInlineClip(clipKey);
                            } else {
                              tlStore.setInlineClipExpanded(clipKey, true, canonicalClip);
                              void useEditorStore.getState().ensureDocumentLoaded(canonicalClip);
                            }
                          }}
                        >
                          {isInlineExpanded ? '收起内联轨道' : '在时间轴中内联展开'}
                        </Button>
                        <Tooltip label="在独立标签页打开">
                          <ActionIcon
                            variant="default"
                            w={22}
                            h={22}
                            onClick={() => void useEditorStore.getState().openAsset(canonicalClip)}
                            aria-label="在独立标签页打开"
                          >
                            <ExternalLink size={11} />
                          </ActionIcon>
                        </Tooltip>
                      </Group>
                    )}
                    {isMissingAnim && (
                      <Alert color="yellow" variant="light" py={4} px={7} icon={<AlertTriangle size={12} />}>
                        <Text size="xs" c="yellow.9" style={{ fontSize: 10.5, lineHeight: 1.35 }}>
                          工作区未找到 <Code fz={10}>{canonicalClip}</Code>，请重新选择有效的 .anim 文件。
                        </Text>
                      </Alert>
                    )}
                  </Stack>
                </Row>
                <Row label="start"><FrameNumberInput valueSec={clip.start ?? 0} minFrames={0} onChangeSec={(start) => patchAnimClip({ start })} /></Row>
                <Row label="duration (0=auto)" title="0f 表示自动采用 .anim 时长">
                  <FrameNumberInput
                    valueSec={clip.duration ?? 0}
                    minFrames={0}
                    secHintLabel={(clip.duration ?? 0) <= 0 ? 'auto' : undefined}
                    onChangeSec={(duration) => patchAnimClip({ duration })}
                  />
                </Row>
                <Row label="clipIn"><FrameNumberInput valueSec={clip.clipIn ?? 0} allowNegative onChangeSec={(clipIn) => patchAnimClip({ clipIn })} /></Row>
                <Row label="speed"><NumField value={clip.speed ?? 1} onChange={(speed) => patchAnimClip({ speed })} /></Row>
                <Row label="weight"><NumField value={clip.weight ?? 1} min={0} onChange={(weight) => patchAnimClip({ weight })} /></Row>
                <Row label="blend"><Sel value={clip.blend ?? 'Override'} options={BLEND_MODES} onChange={(blend) => patchAnimClip({ blend })} /></Row>
                <Row label="wrap"><Sel value={normalizeWrapMode(clip.wrap)} options={SAFE_WRAP_MODES} onChange={(wrap) => patchAnimClip({ wrap })} /></Row>
              </div>
            </div>
            <EnvelopeEditor envelope={ensureEnvelope(clip.envelope)} onChange={(envelope) => patchAnimClip({ envelope })} />
            <div className="tl-detail-sec" style={{ borderBottom: 'none' }}>
              <div className="tl-detail-hdr"><span>所属动画轨参数 (Layer / Fade)</span></div>
              <div className="prop-grid">
                <Row label="layer"><NumField value={track.layer ?? 1} step={1} allowDecimal={false} decimalScale={0} onChange={(layer) => mutateTrack<TimelineAnimationTrackData>(selection.inputIdx, selection.trackIdx, (tr) => ({ ...tr, layer: Math.round(layer) }))} /></Row>
                <Row label="fadeIn"><FrameNumberInput valueSec={track.fadeIn ?? 0} minFrames={0} onChangeSec={(fadeIn) => mutateTrack<TimelineAnimationTrackData>(selection.inputIdx, selection.trackIdx, (tr) => ({ ...tr, fadeIn }))} /></Row>
                <Row label="fadeOut"><FrameNumberInput valueSec={track.fadeOut ?? 0} minFrames={0} onChangeSec={(fadeOut) => mutateTrack<TimelineAnimationTrackData>(selection.inputIdx, selection.trackIdx, (tr) => ({ ...tr, fadeOut }))} /></Row>
                <Row label="transition"><Sel value={track.transition ?? 'CrossFade'} options={TRANSITION_MODES} onChange={(transition) => mutateTrack<TimelineAnimationTrackData>(selection.inputIdx, selection.trackIdx, (tr) => ({ ...tr, transition }))} /></Row>
              </div>
            </div>
          </ScrollArea>
        </div>
      );
    }

    if (selection.kind === 'inlineAnimKeys' && track.kind === 'animation') {
      const clip = (track.clips ?? [])[selection.itemIdx];
      const entry = resolveSharedAnimEntry(selection.animPath);
      const animDoc = entry?.kind === 'anim' ? (entry.document as AnimationClipData | null) : null;
      if (!clip || !animDoc) {
        return <div className="panel"><div className="panel-empty"><Text size="xs" c="dimmed">关联动画文档未加载或不存在</Text></div></div>;
      }
      const isShared = (animRefCounts.get(canonicalDocKey(selection.animPath)) ?? 0) > 1;
      return (
        <AnimKeyframeDetailView
          doc={animDoc}
          selectedKeys={selection.selectedKeys}
          onMutateDoc={(updater, opts) => { mutateInlineAnimDoc(selection.animPath, updater, opts); }}
          onSelectKeys={(keys) => {
            if (keys.length > 0) {
              useTimelineStore.getState().setSelection({ ...selection, selectedKeys: keys });
            } else {
              const primaryTi = selection.selectedKeys[0]?.trackIndex;
              if (primaryTi !== undefined && animDoc.tracks?.[primaryTi]) {
                useTimelineStore.getState().setSelection({
                  kind: 'inlineAnimTrack',
                  inputIdx: selection.inputIdx,
                  trackIdx: selection.trackIdx,
                  itemIdx: selection.itemIdx,
                  animPath: selection.animPath,
                  animTrackIdx: primaryTi,
                });
              } else {
                useTimelineStore.getState().setSelection({
                  kind: 'animationClip',
                  inputIdx: selection.inputIdx,
                  trackIdx: selection.trackIdx,
                  itemIdx: selection.itemIdx,
                });
              }
            }
          }}
          onDeleteSelected={() => { deleteSelectedItem(); }}
          headerExtra={(
            <InlineAnimContextBar
              animPath={selection.animPath}
              clip={clip}
              isDirty={Boolean(entry?.dirty)}
              isShared={isShared}
            />
          )}
        />
      );
    }

    if (selection.kind === 'inlineAnimTrack' && track.kind === 'animation') {
      const clip = (track.clips ?? [])[selection.itemIdx];
      const entry = resolveSharedAnimEntry(selection.animPath);
      const animDoc = entry?.kind === 'anim' ? (entry.document as AnimationClipData | null) : null;
      const animTrack = animDoc?.tracks?.[selection.animTrackIdx];
      if (!clip || !animDoc || !animTrack) {
        return <div className="panel"><div className="panel-empty"><Text size="xs" c="dimmed">关联动画子轨不存在</Text></div></div>;
      }
      const isShared = (animRefCounts.get(canonicalDocKey(selection.animPath)) ?? 0) > 1;
      const clipKey = makeInlineClipKey(selection.inputIdx, selection.trackIdx, selection.itemIdx);
      const curveKey = makeInlineCurveKey(clipKey, animTrack.property);
      const isCurveExpanded = Boolean(expandedInlineCurves[curveKey]);
      const tx = createInlineClipTimeTransform(clip);
      const isZeroSpeed = Math.abs(tx.speedScale) <= 1e-6;
      const playheadFrame = secToFrame(currentTime);
      const animTAtPlayhead = isZeroSpeed
        ? frameToSec(secToFrame(clip.clipIn ?? 0))
        : frameToSec(Math.max(0, Math.round(tx.displayFrameToAnimFrame!(playheadFrame))));
      const animTimeLabel = formatFrameWithSec(secToFrame(animTAtPlayhead));
      const keyCount = animTrack.curve?.keys?.length ?? 0;

      return (
        <div className="panel">
          <ScrollArea style={{ flex: 1, minHeight: 0 }}>
            <InlineAnimContextBar
              animPath={selection.animPath}
              clip={clip}
              isDirty={Boolean(entry?.dirty)}
              isShared={isShared}
            />
            <div className="tl-detail-sec" style={{ borderBottom: 'none' }}>
              <div className="tl-detail-hdr">
                <Group gap={6} wrap="nowrap" miw={0}>
                  <span style={{ width: 7, height: 7, borderRadius: '50%', background: trackColor(animTrack.type), flexShrink: 0 }} />
                  <Text size="xs" fw={600} truncate>动画属性子轨</Text>
                </Group>
                <Badge variant="light" color="indigo" styles={{ label: { fontFamily: 'var(--font-mono)', textTransform: 'none' } }}>
                  {animTrack.type}
                </Badge>
              </div>
              <div className="prop-grid">
                <Row label="属性">
                  <Tooltip label={animTrack.property}>
                    <Text size="xs" ff="monospace" fw={500} truncate>{animTrack.property}</Text>
                  </Tooltip>
                </Row>
                <Row label="关键帧数">
                  <Text size="xs" ff="monospace" fw={500}>{keyCount}</Text>
                </Row>
                <Row label="pre/postWrap">
                  <div style={{ display: 'grid', gridTemplateColumns: '1fr 1fr', gap: 4 }}>
                    <Sel
                      value={normalizeWrapMode(animTrack.curve?.preWrap)}
                      options={SAFE_WRAP_MODES}
                      onChange={(preWrap) => mutateInlineAnimDoc(selection.animPath, (prev) => ({
                        ...prev,
                        tracks: (prev.tracks ?? []).map((tItem, ti) => (
                          ti === selection.animTrackIdx ? { ...tItem, curve: { ...tItem.curve, preWrap } } : tItem
                        )),
                      }))}
                    />
                    <Sel
                      value={normalizeWrapMode(animTrack.curve?.postWrap)}
                      options={SAFE_WRAP_MODES}
                      onChange={(postWrap) => mutateInlineAnimDoc(selection.animPath, (prev) => ({
                        ...prev,
                        tracks: (prev.tracks ?? []).map((tItem, ti) => (
                          ti === selection.animTrackIdx ? { ...tItem, curve: { ...tItem.curve, postWrap } } : tItem
                        )),
                      }))}
                    />
                  </div>
                </Row>
              </div>

              <Divider my={2} />

              <Stack gap={6}>
                <Tooltip label={isZeroSpeed ? '当前片段 speed = 0，无法按播放头时间映射插帧' : `在 .anim 时间 ${animTimeLabel} 处插入关键帧`}>
                  <Button
                    variant="filled"
                    color="indigo"
                    fullWidth
                    disabled={isZeroSpeed}
                    leftSection={<KeyRound size={12} />}
                    onClick={() => {
                      const val = evaluateTrack(animTrack, animTAtPlayhead);
                      let insertedRef: { trackIndex: number; keyIndex: number } | null = null;
                      mutateInlineAnimDoc(selection.animPath, (prev) => {
                        const res = upsertTrackKeyframe(prev, animTrack.property, animTrack.type, animTAtPlayhead, val);
                        insertedRef = { trackIndex: res.trackIndex, keyIndex: res.keyIndex };
                        return res.nextClip;
                      });
                      if (insertedRef) {
                        useTimelineStore.getState().setSelection({
                          kind: 'inlineAnimKeys',
                          inputIdx: selection.inputIdx,
                          trackIdx: selection.trackIdx,
                          itemIdx: selection.itemIdx,
                          animPath: selection.animPath,
                          selectedKeys: [insertedRef],
                        });
                      }
                    }}
                  >
                    在当前时间插帧 ({animTimeLabel})
                  </Button>
                </Tooltip>

                <Button
                  variant={isCurveExpanded ? 'light' : 'default'}
                  color={isCurveExpanded ? 'indigo' : undefined}
                  fullWidth
                  leftSection={<Sliders size={12} />}
                  onClick={() => useTimelineStore.getState().toggleInlineCurveExpanded(curveKey)}
                >
                  {isCurveExpanded ? '收起内联曲线' : '展开内联曲线'}
                </Button>

                <Button
                  variant="light"
                  color="red"
                  fullWidth
                  leftSection={<Trash2 size={12} />}
                  onClick={() => {
                    deleteInlineAnimTrack(selection.animPath, selection.animTrackIdx);
                  }}
                >
                  删除动画子轨
                </Button>
              </Stack>
            </div>
          </ScrollArea>
        </div>
      );
    }

    if (selection.kind === 'event' && track.kind === 'event') {
      const ev = (track.events ?? [])[selection.itemIdx];
      if (!ev) return <div className="panel"><div className="panel-empty"><Text size="xs" c="dimmed">事件节点不存在</Text></div></div>;
      return (
        <PolymorphicNodeDetail
          docPath={activeAssetPath}
          kind="event"
          scope={selection.scope}
          trackIdx={selection.trackIdx}
          itemIdx={selection.itemIdx}
          node={ev}
          input={input}
          trackTarget={track.target}
          editorSchema={editorSchema}
          schemaStatus={timelineSchemaSnap?.status ?? null}
          onDelete={() => deleteSelectedItem()}
          onUpdate={(nextNode) => mutateTrack(selection.scope, selection.trackIdx, (tr) => {
            if (tr.kind !== 'event') return tr;
            const events = (tr.events ?? []).slice();
            events[selection.itemIdx] = nextNode;
            return { ...tr, events };
          })}
        />
      );
    }

    if (selection.kind === 'window' && track.kind === 'window') {
      const win = (track.windows ?? [])[selection.itemIdx];
      if (!win) return <div className="panel"><div className="panel-empty"><Text size="xs" c="dimmed">窗口节点不存在</Text></div></div>;
      return (
        <PolymorphicNodeDetail
          docPath={activeAssetPath}
          kind="window"
          scope={selection.scope}
          trackIdx={selection.trackIdx}
          itemIdx={selection.itemIdx}
          node={win}
          input={input}
          trackTarget={track.target}
          editorSchema={editorSchema}
          schemaStatus={timelineSchemaSnap?.status ?? null}
          onDelete={() => deleteSelectedItem()}
          onUpdate={(nextNode) => mutateTrack(selection.scope, selection.trackIdx, (tr) => {
            if (tr.kind !== 'window') return tr;
            const windows = (tr.windows ?? []).slice();
            windows[selection.itemIdx] = nextNode;
            return { ...tr, windows };
          })}
        />
      );
    }

    return (
      <div className="panel">
        <div className="panel-empty"><Text size="xs" c="dimmed">未选中可编辑项</Text></div>
      </div>
    );
  };

  return (
    <>
      {renderContent()}
      <TimelineAddNodeModal owner="detail" />
    </>
  );
}
