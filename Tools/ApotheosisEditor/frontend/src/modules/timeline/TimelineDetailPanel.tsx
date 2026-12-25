import { useEffect, useMemo, useRef, useState, type ReactNode } from 'react';
import {
  ActionIcon, Badge, Button, Code, Divider, Group, NumberInput, ScrollArea, Select, Stack, Switch, Text, Textarea, TextInput, Tooltip,
} from '@mantine/core';
import { Plus, Trash2 } from 'lucide-react';
import { useEditorStore } from '../../store/editorStore';
import {
  COMPOSITE_ARM_STRETCH_VALUES, type BlendEnvelopeData, type ClipBlendMode, type CurveInterpolation, type EaseType,
  type KeyframeData, type KnownValueType, type PropertyClipData, type TimelineAnimationClipData, type TimelineAnimationTrackData,
  type TimelineData, type TimelineEventNodeData, type TimelinePropertyTrackData, type TimelineWindowNodeData, type TransitionMode,
} from '../../types/assets';
import { addItemToTrack, deleteSelectedItem, mutateSlot, mutateTrack, updateTimelineDoc, useTimelineStore } from './timelineStore';
import {
  BLEND_MODES, clampTime, collectAnimNodes, defaultValueForType, EASE_TYPES, ensureEnvelope, getNodeTypeKey, INTERP_MODES,
  normalizeWrapMode, resolveSlotSchema, roundTime, SAFE_WRAP_MODES, toCanonicalAssetPath, TRACK_META, TRANSITION_MODES, VALUE_TYPES, type SafeWrapMode,
} from './timelineTypes';

const RAD_TO_DEG = 180 / Math.PI;
const DEG_TO_RAD = Math.PI / 180;

function Row({ label, title, children }: { label: string; title?: string; children: ReactNode }) {
  return (
    <div className="prop-row">
      <span className="prop-name" title={title}>{label}</span>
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
  value, step = 0.05, min, hideControls = false, rightSection, rightSectionWidth, onChange,
}: {
  value: number; step?: number; min?: number; hideControls?: boolean;
  rightSection?: ReactNode; rightSectionWidth?: number; onChange: (n: number) => void;
}) {
  const safe = Number.isFinite(value) ? Number(value.toFixed(4)) : 0;
  return (
    <NumberInput
      value={safe}
      step={step}
      min={min}
      decimalScale={4}
      hideControls={hideControls}
      rightSection={rightSection}
      rightSectionWidth={rightSectionWidth}
      styles={{ input: { fontFamily: 'var(--font-mono)' } }}
      onChange={(val) => {
        if (val === '' || val === '-') return;
        const n = typeof val === 'number' ? val : Number(val);
        if (Number.isFinite(n)) onChange(min !== undefined ? Math.max(min, n) : n);
      }}
    />
  );
}

function TypedValueInput({ valueType, value, onChange }: { valueType: KnownValueType; value: unknown; onChange: (v: unknown) => void }) {
  if (valueType === 'bool') {
    return (
      <Switch
        checked={Boolean(value)}
        onChange={(e) => onChange(e.currentTarget.checked)}
        label={<Text size="xs" ff="monospace">{Boolean(value) ? 'true' : 'false'}</Text>}
      />
    );
  }
  if (valueType === 'int' || valueType === 'float' || valueType === 'double') {
    return (
      <NumField
        value={typeof value === 'number' ? value : 0}
        step={valueType === 'int' ? 1 : 0.05}
        onChange={(n) => onChange(valueType === 'int' ? Math.round(n) : n)}
      />
    );
  }
  if (valueType === 'angle') {
    const deg = typeof value === 'number' && Number.isFinite(value) ? value * RAD_TO_DEG : 0;
    return (
      <NumField
        value={deg}
        step={1}
        hideControls
        rightSection={<Text size="xs" c="dimmed" pr={6}>deg</Text>}
        rightSectionWidth={32}
        onChange={(n) => onChange(n * DEG_TO_RAD)}
      />
    );
  }
  if (valueType === 'vec2' || valueType === 'vec3' || valueType === 'quat' || valueType === 'color') {
    const len = valueType === 'vec2' ? 2 : valueType === 'vec3' ? 3 : 4;
    const arr = Array.from({ length: len }, (_, i) => (Array.isArray(value) && typeof value[i] === 'number' ? value[i] : valueType === 'color' ? 255 : 0));
    return (
      <div className={`prop-vec cols-${len}`}>
        {arr.map((num, idx) => (
          <NumField
            key={idx}
            value={num}
            step={valueType === 'color' ? 1 : 0.05}
            hideControls
            onChange={(n) => {
              const next = arr.slice();
              next[idx] = valueType === 'color' ? Math.max(0, Math.min(255, Math.round(n))) : n;
              onChange(next);
            }}
          />
        ))}
      </div>
    );
  }
  if (valueType === 'CompositeArmStretchAmount') {
    return <Sel value={String(value ?? 'Full')} options={COMPOSITE_ARM_STRETCH_VALUES} onChange={onChange} />;
  }
  if (valueType === 'string') {
    return (
      <TextInput
        styles={{ input: { fontFamily: 'var(--font-mono)' } }}
        value={value == null ? '' : String(value)}
        onChange={(e) => onChange(e.currentTarget.value)}
      />
    );
  }
  return (
    <TextInput
      styles={{ input: { fontFamily: 'var(--font-mono)' } }}
      defaultValue={JSON.stringify(value ?? defaultValueForType(valueType))}
      onBlur={(e) => { try { onChange(JSON.parse(e.currentTarget.value)); } catch { /* ignore */ } }}
    />
  );
}

function EnvelopeEditor({ envelope, onChange }: { envelope: BlendEnvelopeData; onChange: (env: BlendEnvelopeData) => void }) {
  return (
    <div className="tl-detail-sec">
      <div className="tl-detail-hdr"><span>淡入 / 淡出包络 (BlendEnvelope)</span></div>
      <div className="prop-grid">
        <Row label="easeIn"><NumField value={envelope.easeIn} min={0} onChange={(easeIn) => onChange({ ...envelope, easeIn })} /></Row>
        <Row label="easeInType"><Sel value={envelope.easeInType} options={EASE_TYPES} onChange={(easeInType) => onChange({ ...envelope, easeInType })} /></Row>
        <Row label="easeOut"><NumField value={envelope.easeOut} min={0} onChange={(easeOut) => onChange({ ...envelope, easeOut })} /></Row>
        <Row label="easeOutType"><Sel value={envelope.easeOutType} options={EASE_TYPES} onChange={(easeOutType) => onChange({ ...envelope, easeOutType })} /></Row>
      </div>
    </div>
  );
}

function ExtraFieldsEditor({
  nodeKey, node, reservedKeys, onApply,
}: {
  nodeKey: string; node: Record<string, unknown>; reservedKeys: readonly string[]; onApply: (extra: Record<string, unknown>) => void;
}) {
  const serialized = useMemo(() => {
    const out: Record<string, unknown> = {};
    for (const [k, v] of Object.entries(node)) if (!reservedKeys.includes(k)) out[k] = v;
    return JSON.stringify(out, null, 2);
  }, [node, reservedKeys]);
  const [text, setText] = useState(serialized);
  const [err, setErr] = useState<string | null>(null);
  useEffect(() => { setText(serialized); setErr(null); }, [nodeKey, serialized]);

  const handleApply = () => {
    try {
      const parsed = JSON.parse(text);
      if (!parsed || typeof parsed !== 'object' || Array.isArray(parsed)) { setErr('必须是 JSON 对象'); return; }
      setErr(null);
      onApply(parsed as Record<string, unknown>);
    } catch (e) { setErr(e instanceof Error ? e.message : 'JSON 格式错误'); }
  };

  return (
    <div className="tl-detail-sec" style={{ borderBottom: 'none' }}>
      <div className="tl-detail-hdr">
        <span>扩展多态字段 (JSON 原样保留)</span>
        <Button variant="filled" color="indigo" h={22} px={8} onClick={handleApply}>应用</Button>
      </div>
      <Textarea
        size="xs"
        minRows={4}
        maxRows={10}
        autosize
        styles={{ input: { fontFamily: 'var(--font-mono)', fontSize: 11, lineHeight: 1.45 } }}
        value={text}
        onChange={(e) => setText(e.currentTarget.value)}
      />
      {err && <div className="ll-error">{err}</div>}
    </div>
  );
}

const keepTypeKeys = (node: Record<string, unknown>) => ({
  ...('$type' in node ? { $type: node.$type } : {}),
  ...('type' in node ? { type: node.type } : {}),
});

function ClipPathInput({ value, onCommit }: { value: string; onCommit: (canonical: string) => void }) {
  const [draft, setDraft] = useState(value);
  const focusedRef = useRef(false);

  useEffect(() => {
    if (!focusedRef.current) setDraft(value);
  }, [value]);

  const commitCanonical = (raw: string, snapDraft: boolean) => {
    const canonical = toCanonicalAssetPath(raw);
    if (snapDraft) setDraft(canonical);
    if (canonical !== value) onCommit(canonical);
  };

  return (
    <TextInput
      styles={{ input: { fontFamily: 'var(--font-mono)' } }}
      value={draft}
      placeholder="Assets/Animation/Clips/xxx.anim"
      onFocus={() => { focusedRef.current = true; }}
      onBlur={() => {
        focusedRef.current = false;
        commitCanonical(draft, true);
      }}
      onKeyDown={(e) => {
        if (e.key === 'Enter') commitCanonical(draft, true);
      }}
      onPaste={(e) => {
        const input = e.currentTarget;
        const selStart = input.selectionStart ?? 0;
        const selEnd = input.selectionEnd ?? draft.length;
        const pasted = e.clipboardData.getData('text');
        const nextRaw = draft.slice(0, selStart) + pasted + draft.slice(selEnd);
        e.preventDefault();
        commitCanonical(nextRaw, true);
      }}
      onChange={(e) => {
        const raw = e.currentTarget.value;
        setDraft(raw);
        commitCanonical(raw, false);
      }}
    />
  );
}

export function TimelineDetailPanel() {
  const activeKind = useEditorStore((s) => s.activeKind);
  const document = useEditorStore((s) => s.document);
  const assetTree = useEditorStore((s) => s.assetTree);
  const liveLink = useEditorStore((s) => s.liveLink);
  const selection = useTimelineStore((s) => s.selection);
  const currentTime = useTimelineStore((s) => s.currentTime);

  const animNodes = useMemo(() => collectAnimNodes(assetTree), [assetTree]);
  const animOptions = useMemo(() => animNodes.map((n) => ({ value: n.path, label: n.path })), [animNodes]);
  const doc = activeKind === 'timeline' && document ? (document as TimelineData) : null;

  if (!doc) {
    return (
      <div className="panel">
        <div className="panel-empty">
          <Text size="xs" c="dimmed">未打开 .timeline 资产</Text>
        </div>
      </div>
    );
  }

  const slots = doc.slots ?? [];
  if (selection.kind === 'timeline') {
    const trackCount = slots.reduce((acc, s) => acc + (s.tracks?.length ?? 0), 0);
    return (
      <div className="panel">
        <ScrollArea style={{ flex: 1, minHeight: 0 }}>
          <div className="tl-detail-sec">
            <div className="tl-detail-hdr">
              <span>Timeline 根节点</span>
              <Badge variant="light" color="indigo">v{doc.version ?? 1}</Badge>
            </div>
            <div className="prop-grid">
              <Row label="name"><TextInput value={doc.name ?? ''} onChange={(e) => updateTimelineDoc((p) => ({ ...p, name: e.currentTarget.value }))} /></Row>
              <Row label="duration"><NumField value={doc.duration ?? 1} min={0.05} onChange={(duration) => updateTimelineDoc((p) => ({ ...p, duration }))} /></Row>
              <Row label="wrapMode"><Sel value={normalizeWrapMode(doc.wrap)} options={SAFE_WRAP_MODES} onChange={(wrap: SafeWrapMode) => updateTimelineDoc((p) => ({ ...p, wrap }))} /></Row>
            </div>
          </div>
          <Stack gap={6} p={10}>
            <Group justify="space-between"><Text size="xs" c="dimmed">槽位数</Text><Text size="xs" ff="monospace" fw={500}>{slots.length}</Text></Group>
            <Group justify="space-between"><Text size="xs" c="dimmed">轨道总数</Text><Text size="xs" ff="monospace" fw={500}>{trackCount}</Text></Group>
            <Group justify="space-between"><Text size="xs" c="dimmed">Schema 版本</Text><Text size="xs" ff="monospace" fw={500}>v{doc.version ?? 1}</Text></Group>
          </Stack>
        </ScrollArea>
      </div>
    );
  }

  const slot = slots[selection.slotIdx];
  if (!slot) {
    return (
      <div className="panel">
        <div className="panel-empty"><Text size="xs" c="dimmed">请选择有效的槽位或轨道</Text></div>
      </div>
    );
  }

  if (selection.kind === 'slot') {
    const liveInfo = resolveSlotSchema(slot.slotId, liveLink);
    return (
      <div className="panel">
        <ScrollArea style={{ flex: 1, minHeight: 0 }}>
          <div className="tl-detail-sec">
            <div className="tl-detail-hdr"><span>槽位 (Slot)</span></div>
            <div className="prop-grid">
              <Row label="slotId">
                <TextInput
                  styles={{ input: { fontFamily: 'var(--font-mono)' } }}
                  value={slot.slotId}
                  onChange={(e) => mutateSlot(selection.slotIdx, (s) => ({ ...s, slotId: e.currentTarget.value }))}
                />
              </Row>
              <Row label="targetType">
                <TextInput
                  styles={{ input: { fontFamily: 'var(--font-mono)' } }}
                  value={slot.targetType ?? ''}
                  placeholder="可选目标类型名"
                  onChange={(e) => mutateSlot(selection.slotIdx, (s) => ({ ...s, targetType: e.currentTarget.value }))}
                />
              </Row>
            </div>
          </div>
          <Stack gap={6} p={10}>
            <Group justify="space-between"><Text size="xs" c="dimmed">轨道数</Text><Text size="xs" ff="monospace" fw={500}>{slot.tracks?.length ?? 0}</Text></Group>
            <Group justify="space-between"><Text size="xs" c="dimmed">Live Target</Text><Badge variant={liveInfo.targetId ? 'light' : 'default'} color={liveInfo.targetId ? 'teal' : 'gray'}>{liveInfo.targetId ?? '未映射'}</Badge></Group>
            {liveInfo.schema && <Group justify="space-between"><Text size="xs" c="dimmed">可写属性</Text><Text size="xs" ff="monospace" fw={500}>{liveInfo.writableProps.length}</Text></Group>}
          </Stack>
        </ScrollArea>
      </div>
    );
  }

  const track = (slot.tracks ?? [])[selection.trackIdx];
  if (!track) {
    return (
      <div className="panel">
        <div className="panel-empty"><Text size="xs" c="dimmed">请选择有效的轨道或片段</Text></div>
      </div>
    );
  }

  if (selection.kind === 'track') {
    const liveInfo = resolveSlotSchema(slot.slotId, liveLink);
    const livePropOptions = liveInfo.writableProps.map((p) => ({ value: p.id, label: `${p.id} (${p.valueType})` }));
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
                onClick={() => addItemToTrack(selection.slotIdx, selection.trackIdx, track, currentTime, animNodes[0]?.path ?? '')}
              >
                新增项
              </Button>
            </div>
            <div className="prop-grid">
              <Row label="name">
                <TextInput value={track.name ?? ''} onChange={(e) => mutateTrack(selection.slotIdx, selection.trackIdx, (tr) => ({ ...tr, name: e.currentTarget.value }))} />
              </Row>
              <Row label="muted">
                <Switch
                  checked={Boolean(track.muted)}
                  onChange={(e) => mutateTrack(selection.slotIdx, selection.trackIdx, (tr) => ({ ...tr, muted: e.currentTarget.checked }))}
                  label={<Text size="xs">{track.muted ? '已禁用' : '已启用'}</Text>}
                />
              </Row>
              {track.kind === 'property' && (
                <>
                  <Row label="property">
                    <TextInput
                      styles={{ input: { fontFamily: 'var(--font-mono)' } }}
                      value={track.property ?? ''}
                      onChange={(e) => mutateTrack<TimelinePropertyTrackData>(selection.slotIdx, selection.trackIdx, (tr) => ({ ...tr, property: e.currentTarget.value }))}
                    />
                  </Row>
                  {livePropOptions.length > 0 && (
                    <Row label="Schema 快选">
                      <Select
                        searchable
                        placeholder="选择绑定属性..."
                        data={livePropOptions}
                        value={null}
                        onChange={(val) => {
                          if (!val) return;
                          const p = liveInfo.writableProps.find((x) => x.id === val);
                          if (p) {
                            mutateTrack<TimelinePropertyTrackData>(selection.slotIdx, selection.trackIdx, (tr) => ({
                              ...tr, property: p.id, name: p.id, clips: { type: p.valueType as KnownValueType, items: tr.clips?.items ?? [] },
                            }));
                          }
                        }}
                      />
                    </Row>
                  )}
                  <Row label="valueType">
                    <Sel
                      value={track.clips?.type ?? 'float'}
                      options={VALUE_TYPES}
                      onChange={(nextType) => mutateTrack<TimelinePropertyTrackData>(selection.slotIdx, selection.trackIdx, (tr) => ({
                        ...tr, clips: { type: nextType, items: tr.clips?.items ?? [] },
                      }))}
                    />
                  </Row>
                </>
              )}
              {track.kind === 'animation' && (
                <>
                  <Row label="layer"><NumField value={track.layer ?? 1} step={1} onChange={(layer) => mutateTrack<TimelineAnimationTrackData>(selection.slotIdx, selection.trackIdx, (tr) => ({ ...tr, layer: Math.round(layer) }))} /></Row>
                  <Row label="blend"><Sel value={track.blend ?? 'Override'} options={BLEND_MODES} onChange={(blend: ClipBlendMode) => mutateTrack<TimelineAnimationTrackData>(selection.slotIdx, selection.trackIdx, (tr) => ({ ...tr, blend }))} /></Row>
                  <Row label="fadeIn"><NumField value={track.fadeIn ?? 0} min={0} onChange={(fadeIn) => mutateTrack<TimelineAnimationTrackData>(selection.slotIdx, selection.trackIdx, (tr) => ({ ...tr, fadeIn }))} /></Row>
                  <Row label="fadeOut"><NumField value={track.fadeOut ?? 0} min={0} onChange={(fadeOut) => mutateTrack<TimelineAnimationTrackData>(selection.slotIdx, selection.trackIdx, (tr) => ({ ...tr, fadeOut }))} /></Row>
                  <Row label="ease"><Sel value={track.ease ?? 'Linear'} options={EASE_TYPES} onChange={(ease: EaseType) => mutateTrack<TimelineAnimationTrackData>(selection.slotIdx, selection.trackIdx, (tr) => ({ ...tr, ease }))} /></Row>
                  <Row label="transition"><Sel value={track.transition ?? 'CrossFade'} options={TRANSITION_MODES} onChange={(transition: TransitionMode) => mutateTrack<TimelineAnimationTrackData>(selection.slotIdx, selection.trackIdx, (tr) => ({ ...tr, transition }))} /></Row>
                  <Row label="mask">
                    <TextInput
                      styles={{ input: { fontFamily: 'var(--font-mono)' } }}
                      placeholder="逗号分隔属性白名单 (空=全部)"
                      value={(track.mask ?? []).join(', ')}
                      onChange={(e) => {
                        const list = e.currentTarget.value.split(',').map((x) => x.trim()).filter(Boolean);
                        mutateTrack<TimelineAnimationTrackData>(selection.slotIdx, selection.trackIdx, (tr) => ({ ...tr, mask: list.length > 0 ? list : null }));
                      }}
                    />
                  </Row>
                </>
              )}
            </div>
          </div>
        </ScrollArea>
      </div>
    );
  }

  if (selection.kind === 'propertyClip' && track.kind === 'property') {
    const clip = track.clips?.items?.[selection.itemIdx];
    if (!clip) return <div className="panel"><div className="panel-empty"><Text size="xs" c="dimmed">片段不存在</Text></div></div>;
    const vt = track.clips?.type ?? 'float';
    const keys = clip.curve?.keys ?? [];
    const patchClip = (patch: Partial<PropertyClipData>) => mutateTrack<TimelinePropertyTrackData>(selection.slotIdx, selection.trackIdx, (tr) => {
      if (!tr.clips) return tr;
      const items = tr.clips.items.slice();
      items[selection.itemIdx] = { ...items[selection.itemIdx], ...patch };
      return { ...tr, clips: { ...tr.clips, items } };
    });
    const patchKeys = (nextKeys: KeyframeData[]) => patchClip({
      curve: { preWrap: normalizeWrapMode(clip.curve?.preWrap), postWrap: normalizeWrapMode(clip.curve?.postWrap), keys: nextKeys },
    });

    return (
      <div className="panel">
        <ScrollArea style={{ flex: 1, minHeight: 0 }}>
          <div className="tl-detail-sec">
            <div className="tl-detail-hdr">
              <Group gap={6}><span>PropertyClip</span><Badge variant="light" color="indigo">{vt}</Badge></Group>
              <Button variant="light" color="red" h={22} px={8} leftSection={<Trash2 size={11} />} onClick={() => deleteSelectedItem()}>删除</Button>
            </div>
            <div className="prop-grid">
              <Row label="start"><NumField value={clip.start} min={0} onChange={(start) => patchClip({ start })} /></Row>
              <Row label="end"><NumField value={roundTime(clip.start + clip.duration)} min={clip.start + 0.05} onChange={(end) => patchClip({ duration: clampTime(end - clip.start, 0.05) })} /></Row>
              <Row label="duration"><NumField value={clip.duration} min={0.05} onChange={(duration) => patchClip({ duration })} /></Row>
              <Row label="clipIn"><NumField value={clip.clipIn ?? 0} onChange={(clipIn) => patchClip({ clipIn })} /></Row>
              <Row label="speed"><NumField value={clip.speed ?? 1} onChange={(speed) => patchClip({ speed })} /></Row>
              <Row label="weight"><NumField value={clip.weight ?? 1} min={0} onChange={(weight) => patchClip({ weight })} /></Row>
              <Row label="blend"><Sel value={clip.blend ?? 'Override'} options={BLEND_MODES} onChange={(blend) => patchClip({ blend })} /></Row>
            </div>
          </div>
          <EnvelopeEditor envelope={ensureEnvelope(clip.envelope)} onChange={(envelope) => patchClip({ envelope })} />
          <div className="tl-detail-sec" style={{ borderBottom: 'none' }}>
            <div className="tl-detail-hdr">
              <span>内嵌曲线关键帧 ({keys.length})</span>
              <Button
                variant="filled"
                color="indigo"
                h={22}
                px={8}
                leftSection={<Plus size={11} />}
                onClick={() => {
                  const lastT = keys.length > 0 ? keys[keys.length - 1].t : 0;
                  patchKeys([...keys, { t: roundTime(Math.min(clip.duration, lastT + 0.25)), v: defaultValueForType(vt), mode: 'Ease', ease: 'Linear' }]);
                }}
              >
                关键帧
              </Button>
            </div>
            <Row label="pre/postWrap">
              <div style={{ display: 'grid', gridTemplateColumns: '1fr 1fr', gap: 4 }}>
                <Sel value={normalizeWrapMode(clip.curve?.preWrap)} options={SAFE_WRAP_MODES} onChange={(preWrap) => patchClip({ curve: { keys, preWrap, postWrap: normalizeWrapMode(clip.curve?.postWrap) } })} />
                <Sel value={normalizeWrapMode(clip.curve?.postWrap)} options={SAFE_WRAP_MODES} onChange={(postWrap) => patchClip({ curve: { keys, preWrap: normalizeWrapMode(clip.curve?.preWrap), postWrap } })} />
              </div>
            </Row>
            <Stack gap={6}>
              {keys.map((kf, kIdx) => (
                <div key={kIdx} className="tl-kf-card">
                  <Group gap={4} wrap="nowrap">
                    <Text size="xs" ff="monospace" c="dimmed" w={22} style={{ flexShrink: 0 }}>#{kIdx}</Text>
                    <div style={{ flex: 1, minWidth: 0 }}>
                      <NumField
                        value={kf.t}
                        hideControls
                        onChange={(t) => {
                          const next = keys.slice();
                          next[kIdx] = { ...kf, t };
                          next.sort((a, b) => a.t - b.t);
                          patchKeys(next);
                        }}
                      />
                    </div>
                    <Select
                      w={84}
                      allowDeselect={false}
                      data={INTERP_MODES.map((m) => ({ value: m, label: m }))}
                      value={kf.mode ?? 'Ease'}
                      onChange={(val) => {
                        if (!val) return;
                        const next = keys.slice();
                        next[kIdx] = { ...kf, mode: val as CurveInterpolation };
                        patchKeys(next);
                      }}
                    />
                    <Tooltip label="删除关键帧">
                      <ActionIcon variant="subtle" color="red" w={22} h={22} onClick={() => patchKeys(keys.filter((_, i) => i !== kIdx))} aria-label="删除关键帧">
                        <Trash2 size={11} />
                      </ActionIcon>
                    </Tooltip>
                  </Group>
                  <TypedValueInput valueType={vt} value={kf.v} onChange={(v) => { const next = keys.slice(); next[kIdx] = { ...kf, v }; patchKeys(next); }} />
                  {kf.mode === 'Ease' && (
                    <Sel value={kf.ease ?? 'Linear'} options={EASE_TYPES} onChange={(ease) => { const next = keys.slice(); next[kIdx] = { ...kf, ease }; patchKeys(next); }} />
                  )}
                </div>
              ))}
            </Stack>
          </div>
        </ScrollArea>
      </div>
    );
  }

  if (selection.kind === 'animationClip' && track.kind === 'animation') {
    const clip = (track.clips ?? [])[selection.itemIdx];
    if (!clip) return <div className="panel"><div className="panel-empty"><Text size="xs" c="dimmed">动画片段不存在</Text></div></div>;
    const patchAnimClip = (patch: Partial<TimelineAnimationClipData>) => mutateTrack<TimelineAnimationTrackData>(selection.slotIdx, selection.trackIdx, (tr) => {
      const clips = (tr.clips ?? []).slice();
      clips[selection.itemIdx] = { ...clips[selection.itemIdx], ...patch };
      return { ...tr, clips };
    });
    const canonicalClip = toCanonicalAssetPath(clip.clip);
    const matchedAnim = animNodes.find((n) => n.path.toLowerCase() === canonicalClip.toLowerCase())?.path ?? null;

    return (
      <div className="panel">
        <ScrollArea style={{ flex: 1, minHeight: 0 }}>
          <div className="tl-detail-sec">
            <div className="tl-detail-hdr">
              <Group gap={6}><span>AnimationClip</span><Badge variant="light" color="teal">L{track.layer ?? 1}</Badge></Group>
              <Button variant="light" color="red" h={22} px={8} leftSection={<Trash2 size={11} />} onClick={() => deleteSelectedItem()}>删除</Button>
            </div>
            <div className="prop-grid">
              <Row label="工作区 .anim">
                <Select
                  searchable
                  placeholder={animNodes.length > 0 ? '从工作区选择 .anim...' : '工作区暂无 .anim'}
                  data={animOptions}
                  value={matchedAnim}
                  onChange={(val) => { if (val) patchAnimClip({ clip: toCanonicalAssetPath(val) }); }}
                />
              </Row>
              <Row label="clip">
                <ClipPathInput
                  key={`clip-${selection.slotIdx}-${selection.trackIdx}-${selection.itemIdx}`}
                  value={canonicalClip}
                  onCommit={(canonical) => patchAnimClip({ clip: canonical })}
                />
              </Row>
              <Row label="start"><NumField value={clip.start ?? 0} min={0} onChange={(start) => patchAnimClip({ start })} /></Row>
              <Row label="duration (0=auto)" title="0 表示自动采用 .anim 时长"><NumField value={clip.duration ?? 0} min={0} onChange={(duration) => patchAnimClip({ duration })} /></Row>
              <Row label="clipIn"><NumField value={clip.clipIn ?? 0} onChange={(clipIn) => patchAnimClip({ clipIn })} /></Row>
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
              <Row label="layer"><NumField value={track.layer ?? 1} step={1} onChange={(layer) => mutateTrack<TimelineAnimationTrackData>(selection.slotIdx, selection.trackIdx, (tr) => ({ ...tr, layer: Math.round(layer) }))} /></Row>
              <Row label="fadeIn"><NumField value={track.fadeIn ?? 0} min={0} onChange={(fadeIn) => mutateTrack<TimelineAnimationTrackData>(selection.slotIdx, selection.trackIdx, (tr) => ({ ...tr, fadeIn }))} /></Row>
              <Row label="fadeOut"><NumField value={track.fadeOut ?? 0} min={0} onChange={(fadeOut) => mutateTrack<TimelineAnimationTrackData>(selection.slotIdx, selection.trackIdx, (tr) => ({ ...tr, fadeOut }))} /></Row>
              <Row label="transition"><Sel value={track.transition ?? 'CrossFade'} options={TRANSITION_MODES} onChange={(transition) => mutateTrack<TimelineAnimationTrackData>(selection.slotIdx, selection.trackIdx, (tr) => ({ ...tr, transition }))} /></Row>
            </div>
          </div>
        </ScrollArea>
      </div>
    );
  }

  if (selection.kind === 'event' && track.kind === 'event') {
    const ev = (track.events ?? [])[selection.itemIdx];
    if (!ev) return <div className="panel"><div className="panel-empty"><Text size="xs" c="dimmed">事件节点不存在</Text></div></div>;
    const typeKey = getNodeTypeKey(ev);
    const updateEvent = (nextNode: TimelineEventNodeData) => mutateTrack(selection.slotIdx, selection.trackIdx, (tr) => {
      if (tr.kind !== 'event') return tr;
      const events = (tr.events ?? []).slice();
      events[selection.itemIdx] = nextNode;
      return { ...tr, events };
    });

    return (
      <div className="panel">
        <ScrollArea style={{ flex: 1, minHeight: 0 }}>
          <div className="tl-detail-sec">
            <div className="tl-detail-hdr">
              <Group gap={6}><span>Event 事件节点</span><Badge variant="light" color="orange">Event</Badge></Group>
              <Button variant="light" color="red" h={22} px={8} leftSection={<Trash2 size={11} />} onClick={() => deleteSelectedItem()}>删除</Button>
            </div>
            <div className="prop-grid">
              <Row label={typeKey} title="运行时 TimelineEvent 的 [JsonPolymorphic] 多态类型判别符（默认字段名为 $type）">
                <TextInput
                  styles={{ input: { fontFamily: 'var(--font-mono)' } }}
                  placeholder="例如 PlaySfxEvent（对应 [JsonDerived] ID）"
                  value={String(ev[typeKey] ?? '')}
                  onChange={(e) => updateEvent({ ...ev, [typeKey]: e.currentTarget.value })}
                />
              </Row>
              <Row label="t"><NumField value={ev.t ?? 0} min={0} onChange={(t) => updateEvent({ ...ev, t })} /></Row>
            </div>
            <Divider />
            <Text size="xs" c="dimmed" style={{ fontSize: 10.5, lineHeight: 1.45 }}>
              运行时通过 <Code fz={10}>$type</Code> 匹配已注册的 <Code fz={10}>TimelineEvent</Code>；未注册自定义类型也可正常保存并原样保留全部扩展字段。
            </Text>
          </div>
          <ExtraFieldsEditor
            nodeKey={`ev-${selection.slotIdx}-${selection.trackIdx}-${selection.itemIdx}`}
            node={ev}
            reservedKeys={['$type', 'type', 't']}
            onApply={(extra) => updateEvent({ ...extra, ...keepTypeKeys(ev), t: ev.t } as TimelineEventNodeData)}
          />
        </ScrollArea>
      </div>
    );
  }

  if (selection.kind === 'window' && track.kind === 'window') {
    const win = (track.windows ?? [])[selection.itemIdx];
    if (!win) return <div className="panel"><div className="panel-empty"><Text size="xs" c="dimmed">窗口节点不存在</Text></div></div>;
    const typeKey = getNodeTypeKey(win);
    const updateWin = (nextNode: TimelineWindowNodeData) => mutateTrack(selection.slotIdx, selection.trackIdx, (tr) => {
      if (tr.kind !== 'window') return tr;
      const windows = (tr.windows ?? []).slice();
      windows[selection.itemIdx] = nextNode;
      return { ...tr, windows };
    });

    return (
      <div className="panel">
        <ScrollArea style={{ flex: 1, minHeight: 0 }}>
          <div className="tl-detail-sec">
            <div className="tl-detail-hdr">
              <Group gap={6}><span>Window 持续窗口</span><Badge variant="light" color="violet">Window</Badge></Group>
              <Button variant="light" color="red" h={22} px={8} leftSection={<Trash2 size={11} />} onClick={() => deleteSelectedItem()}>删除</Button>
            </div>
            <div className="prop-grid">
              <Row label={typeKey} title="运行时 TimelineWindow 的 [JsonPolymorphic] 多态类型判别符（默认字段名为 $type）">
                <TextInput
                  styles={{ input: { fontFamily: 'var(--font-mono)' } }}
                  placeholder="例如 HitboxWindow（对应 [JsonDerived] ID）"
                  value={String(win[typeKey] ?? '')}
                  onChange={(e) => updateWin({ ...win, [typeKey]: e.currentTarget.value })}
                />
              </Row>
              <Row label="start"><NumField value={win.start ?? 0} min={0} onChange={(start) => updateWin({ ...win, start, end: Math.max(start, win.end ?? start) })} /></Row>
              <Row label="end"><NumField value={win.end ?? 0} min={win.start ?? 0} onChange={(end) => updateWin({ ...win, end: Math.max(win.start ?? 0, end) })} /></Row>
            </div>
            <Divider />
            <Text size="xs" c="dimmed" style={{ fontSize: 10.5, lineHeight: 1.45 }}>
              运行时通过 <Code fz={10}>$type</Code> 匹配已注册的 <Code fz={10}>TimelineWindow</Code>；未注册自定义类型也可正常保存并原样保留全部扩展字段。
            </Text>
          </div>
          <ExtraFieldsEditor
            nodeKey={`win-${selection.slotIdx}-${selection.trackIdx}-${selection.itemIdx}`}
            node={win}
            reservedKeys={['$type', 'type', 'start', 'end']}
            onApply={(extra) => updateWin({ ...extra, ...keepTypeKeys(win), start: win.start, end: win.end } as TimelineWindowNodeData)}
          />
        </ScrollArea>
      </div>
    );
  }

  return (
    <div className="panel">
      <div className="panel-empty"><Text size="xs" c="dimmed">未选中可编辑项</Text></div>
    </div>
  );
}
