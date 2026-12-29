import { useCallback, useEffect, useMemo, useState } from 'react';
import {
  ActionIcon, Alert, Badge, Button, ColorInput, Divider, Group, NumberInput,
  ScrollArea, Select, Slider, Stack, Switch, Text, TextInput, Tooltip,
} from '@mantine/core';
import { AlertCircle, Info, Plug, RefreshCw, RotateCcw, Search, Square, Unplug, X } from 'lucide-react';
import { liveLinkApi } from '../api/rpcClient';
import { getCompatibleLiveTargetsForInput, resolveInputLiveTargetId } from '../modules/timeline/useTimelineLiveLink';
import { useEditorStore } from '../store/editorStore';
import { COMPOSITE_ARM_STRETCH_VALUES, type TimelineData } from '../types/assets';
import type { LiveLinkPropertySchema } from '../types/livelink';
import { formatFrameWithSec, secToFrame } from '../utils/frameTime';

const RAD_TO_DEG = 180 / Math.PI;
const DEG_TO_RAD = Math.PI / 180;

const COLOR_SWATCHES = [
  'rgba(255, 255, 255, 1)', 'rgba(239, 83, 80, 1)', 'rgba(240, 160, 32, 1)', 'rgba(62, 207, 142, 1)',
  'rgba(56, 189, 248, 1)', 'rgba(76, 139, 245, 1)', 'rgba(168, 85, 247, 1)', 'rgba(0, 0, 0, 1)',
];

const VEC_LABELS = ['X', 'Y', 'Z', 'W'];
const RGBA_LABELS = ['R', 'G', 'B', 'A'];

const MONO_INPUT_STYLES = {
  input: { fontFamily: 'var(--font-mono)', fontVariantNumeric: 'tabular-nums', paddingInline: 6 },
};

function clampByte(n: number): number {
  return Math.max(0, Math.min(255, Math.round(n || 0)));
}

function toRgbaString(rgba: number[]): string {
  const r = clampByte(rgba[0]);
  const g = clampByte(rgba[1]);
  const b = clampByte(rgba[2]);
  const a = Number((clampByte(rgba[3]) / 255).toFixed(2));
  return `rgba(${r}, ${g}, ${b}, ${a})`;
}

function parseRgbaString(input: string): [number, number, number, number] | null {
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

function asNumArray(v: unknown, len: number, fallback = 0): number[] {
  return Array.from({ length: len }, (_, i) => (Array.isArray(v) && typeof v[i] === 'number' ? v[i] : fallback));
}

function PropertyControl({ prop, value, disabled, onChange }: { prop: LiveLinkPropertySchema; value: unknown; disabled: boolean; onChange: (v: unknown) => void }) {
  const ro = disabled || !prop.canWrite;
  const vt = prop.valueType;

  if (vt === 'bool') {
    const checked = Boolean(value);
    return (
      <Switch
        disabled={ro}
        checked={checked}
        onChange={(e) => onChange(e.currentTarget.checked)}
        label={<Text size="xs" ff="monospace" c="dimmed">{checked ? 'true' : 'false'}</Text>}
      />
    );
  }

  if (vt === 'int' || vt === 'float' || vt === 'double') {
    const isInt = vt === 'int';
    const numVal = typeof value === 'number' && Number.isFinite(value) ? value : 0;
    return (
      <NumberInput
        disabled={ro}
        value={isInt ? Math.round(numVal) : Number(numVal.toFixed(4))}
        step={isInt ? 1 : 0.05}
        decimalScale={isInt ? 0 : 4}
        allowDecimal={!isInt}
        hideControls={ro}
        styles={MONO_INPUT_STYLES}
        onChange={(v) => {
          const n = typeof v === 'number' ? v : Number(v);
          if (v !== '' && Number.isFinite(n)) onChange(isInt ? Math.round(n) : n);
        }}
      />
    );
  }

  if (vt === 'angle') {
    const deg = typeof value === 'number' && Number.isFinite(value) ? Number((value * RAD_TO_DEG).toFixed(2)) : 0;
    const sliderVal = Math.max(-180, Math.min(180, deg));
    return (
      <Stack gap={4} miw={0}>
        <Group gap={6} wrap="nowrap" miw={0}>
          <Slider
            style={{ flex: 1, minWidth: 48 }}
            disabled={ro}
            min={-180}
            max={180}
            step={1}
            label={(v) => `${v}°`}
            value={sliderVal}
            onChange={(nextDeg) => onChange(nextDeg * DEG_TO_RAD)}
          />
          <NumberInput
            w={78}
            disabled={ro}
            value={deg}
            step={1}
            decimalScale={2}
            suffix="°"
            hideControls
            styles={MONO_INPUT_STYLES}
            onChange={(v) => {
              const n = typeof v === 'number' ? v : Number(v);
              if (v !== '' && Number.isFinite(n)) onChange(n * DEG_TO_RAD);
            }}
          />
        </Group>
      </Stack>
    );
  }

  if (vt === 'vec2' || vt === 'vec3' || vt === 'vec4' || vt === 'quat') {
    const len = vt === 'vec2' ? 2 : vt === 'vec3' ? 3 : 4;
    const arr = asNumArray(value, len, 0);
    return (
      <div className={`prop-vec cols-${len}`}>
        {arr.map((num, idx) => (
          <NumberInput
            key={idx}
            disabled={ro}
            value={Number(num.toFixed(4))}
            step={0.05}
            decimalScale={4}
            hideControls
            placeholder={VEC_LABELS[idx]}
            aria-label={`${prop.id} ${VEC_LABELS[idx]}`}
            styles={MONO_INPUT_STYLES}
            onChange={(v) => {
              const n = typeof v === 'number' ? v : Number(v);
              if (v === '' || !Number.isFinite(n)) return;
              const next = [...arr];
              next[idx] = n;
              onChange(next);
            }}
          />
        ))}
      </div>
    );
  }

  if (vt === 'color') {
    const rgba = asNumArray(value, 4, 255).map(clampByte);
    return (
      <Stack gap={4} miw={0}>
        <ColorInput
          disabled={ro}
          format="rgba"
          value={toRgbaString(rgba)}
          swatches={COLOR_SWATCHES}
          swatchesPerRow={8}
          styles={MONO_INPUT_STYLES}
          onChange={(nextStr) => {
            const parsed = parseRgbaString(nextStr);
            if (parsed) onChange(parsed);
          }}
        />
        <div className="prop-vec cols-4">
          {rgba.map((c, idx) => (
            <NumberInput
              key={idx}
              disabled={ro}
              min={0}
              max={255}
              step={1}
              allowDecimal={false}
              hideControls
              value={c}
              placeholder={RGBA_LABELS[idx]}
              aria-label={`${prop.id} ${RGBA_LABELS[idx]}`}
              styles={MONO_INPUT_STYLES}
              onChange={(v) => {
                const n = typeof v === 'number' ? v : Number(v);
                if (v === '' || !Number.isFinite(n)) return;
                const next = [...rgba];
                next[idx] = clampByte(n);
                onChange(next);
              }}
            />
          ))}
        </div>
      </Stack>
    );
  }

  if (vt === 'CompositeArmStretchAmount') {
    return (
      <Select
        disabled={ro}
        allowDeselect={false}
        data={COMPOSITE_ARM_STRETCH_VALUES.map((opt) => ({ value: opt, label: opt }))}
        value={String(value ?? 'Full')}
        onChange={(val) => { if (val) onChange(val); }}
      />
    );
  }

  return (
    <TextInput
      disabled={ro}
      value={value == null ? '' : String(value)}
      styles={MONO_INPUT_STYLES}
      onChange={(e) => onChange(e.currentTarget.value)}
    />
  );
}

export function LiveLinkPanel() {
  const liveLink = useEditorStore((s) => s.liveLink);
  const activeKind = useEditorStore((s) => s.activeKind);
  const document = useEditorStore((s) => s.document);
  const connectLiveLink = useEditorStore((s) => s.connectLiveLink);
  const disconnectLiveLink = useEditorStore((s) => s.disconnectLiveLink);
  const refreshLiveLink = useEditorStore((s) => s.refreshLiveLink);
  const setLiveLinkOptions = useEditorStore((s) => s.setLiveLinkOptions);
  const setTimelineInputMapping = useEditorStore((s) => s.setTimelineInputMapping);
  const timelineSchemaSnap = useEditorStore((s) => s.timelineSchema.snapshot);
  const editorSchema = timelineSchemaSnap?.status === 'ready' ? timelineSchemaSnap.schema : null;
  const queueWriteProps = useEditorStore((s) => s.queueWriteProps);
  const stopLivePreview = useEditorStore((s) => s.stopLivePreview);

  const [selectedTargetId, setSelectedTargetId] = useState('');
  const [propQuery, setPropQuery] = useState('');
  const [propValues, setPropValues] = useState<Record<string, unknown>>({});
  const [writeErrors, setWriteErrors] = useState<string[]>([]);
  const [reading, setReading] = useState(false);

  const isConnected = liveLink.connectionState === 'connected';
  const isConnecting = liveLink.connectionState === 'connecting';
  const animTargets = useMemo(() => liveLink.targets.filter((t) => t.kind === 'animation_runtime'), [liveLink.targets]);

  useEffect(() => {
    if (liveLink.targets.length === 0) { setSelectedTargetId(''); setPropValues({}); return; }
    if (!liveLink.targets.some((t) => t.id === selectedTargetId)) setSelectedTargetId(liveLink.targets[0].id);
  }, [liveLink.targets, selectedTargetId]);

  const selectedTarget = useMemo(() => liveLink.targets.find((t) => t.id === selectedTargetId) ?? null, [liveLink.targets, selectedTargetId]);
  const targetSchema = useMemo(
    () => (selectedTarget ? liveLink.schemas.find((s) => s.type === selectedTarget.type || s.name === selectedTarget.type) ?? null : null),
    [liveLink.schemas, selectedTarget],
  );

  const readSelectedProps = useCallback(async (targetId: string) => {
    if (!targetId) return;
    setReading(true); setWriteErrors([]);
    try { setPropValues((await liveLinkApi.readProps(targetId)).values ?? {}); }
    catch (err) { setWriteErrors([err instanceof Error ? err.message : String(err)]); }
    finally { setReading(false); }
  }, []);

  useEffect(() => { if (isConnected && selectedTargetId) void readSelectedProps(selectedTargetId); }, [isConnected, selectedTargetId, readSelectedProps]);

  const handlePropChange = (propId: string, nextVal: unknown) => {
    setPropValues((prev) => ({ ...prev, [propId]: nextVal }));
    if (selectedTargetId) queueWriteProps(selectedTargetId, { [propId]: nextVal }, (res) => setWriteErrors(res.errors ?? []));
  };

  const handleRestore = async (target?: string | null) => {
    setWriteErrors([]);
    try { await liveLinkApi.restoreProps(target); if (selectedTargetId) await readSelectedProps(selectedTargetId); }
    catch (err) { setWriteErrors([err instanceof Error ? err.message : String(err)]); }
  };

  const filteredProps = useMemo(() => {
    const props = targetSchema?.properties ?? [];
    const q = propQuery.trim().toLowerCase();
    return q ? props.filter((p) => p.id.toLowerCase().includes(q) || p.valueType.toLowerCase().includes(q)) : props;
  }, [targetSchema, propQuery]);

  const animTargetOptions = useMemo(() => {
    const opts = animTargets.map((t) => ({ value: t.id, label: `${t.displayName} (${t.id})` }));
    if (opts.length === 0 && liveLink.syncAnimTarget) opts.push({ value: liveLink.syncAnimTarget, label: liveLink.syncAnimTarget });
    return opts;
  }, [animTargets, liveLink.syncAnimTarget]);

  const allTargetOptions = useMemo(
    () => liveLink.targets.map((t) => ({ value: t.id, label: `${t.displayName} [${t.id}]` })),
    [liveLink.targets],
  );

  const timelineInputs = activeKind === 'timeline' && document ? (document as TimelineData).inputs ?? [] : [];
  const connColor = isConnected ? 'teal' : liveLink.connectionState === 'error' ? 'red' : isConnecting ? 'indigo' : 'gray';
  const connLabel = isConnected ? '已连接' : isConnecting ? '连接中...' : liveLink.connectionState === 'error' ? '连接错误' : '未连接';

  return (
    <div className="panel">
      <ScrollArea style={{ flex: 1, minHeight: 0 }}>
        <Stack gap={0} miw={0}>
          {/* Section 1: Connection & World State */}
          <Stack gap={6} p="8px 10px" miw={0}>
            <Group justify="space-between" gap={6} wrap="nowrap">
              <Text size="xs" fw={600} c="dimmed" tt="uppercase" style={{ letterSpacing: '0.04em' }}>连接与世界态</Text>
              <Badge color={connColor} variant="dot">{connLabel}</Badge>
            </Group>

            <Group gap={6} wrap="nowrap" miw={0}>
              <TextInput
                style={{ flex: 1, minWidth: 0 }}
                styles={MONO_INPUT_STYLES}
                value={liveLink.pipeName}
                disabled={isConnected}
                onChange={(e) => setLiveLinkOptions({ pipeName: e.currentTarget.value })}
                placeholder="Apotheosis.LiveLink"
              />
              {isConnected ? (
                <Button variant="light" color="red" leftSection={<Unplug size={12} />} onClick={() => void disconnectLiveLink()}>断开</Button>
              ) : (
                <Button variant="light" color="indigo" loading={isConnecting} leftSection={<Plug size={12} />} onClick={() => void connectLiveLink()}>连接</Button>
              )}
              <Tooltip label="刷新世界态与目标列表">
                <ActionIcon variant="default" disabled={!isConnected} onClick={() => void refreshLiveLink()} aria-label="刷新世界态">
                  <RefreshCw size={12} />
                </ActionIcon>
              </Tooltip>
            </Group>

            <Group justify="space-between" gap={6} wrap="nowrap">
              <Text size="xs" c="dimmed" truncate>
                {liveLink.hello ? (liveLink.hello.inWorld ? `世界中: ${liveLink.hello.worldName || 'Unnamed'}` : '主菜单 / 未进世界') : '未握手'}
              </Text>
              <Text size="xs" ff="monospace" c="dimmed" style={{ flexShrink: 0 }}>
                {liveLink.targets.length} 目标 · {liveLink.schemas.length} Schema
              </Text>
            </Group>

            {liveLink.lastError && (
              <Alert color="red" variant="light" icon={<AlertCircle size={14} />}>
                <Text size="xs" style={{ wordBreak: 'break-word' }}>{liveLink.lastError}</Text>
              </Alert>
            )}
          </Stack>

          <Divider />

          {/* Section 2: Live Preview Sync */}
          <Stack gap={6} p="8px 10px" miw={0}>
            <Group justify="space-between" gap={6} wrap="nowrap">
              <Text size="xs" fw={600} c="dimmed" tt="uppercase" style={{ letterSpacing: '0.04em' }}>实时预览同步</Text>
              {liveLink.activePreview && liveLink.activePreview.mode !== 'none' && (
                <Button variant="light" color="red" h={20} px={6} leftSection={<Square size={10} />} onClick={() => void stopLivePreview()}>
                  停止预览
                </Button>
              )}
            </Group>

            <Group gap={6} wrap="nowrap" miw={0}>
              <Switch
                style={{ minWidth: 96, flexShrink: 0 }}
                label=".anim 同步"
                checked={liveLink.syncAnimEnabled}
                onChange={(e) => setLiveLinkOptions({ syncAnimEnabled: e.currentTarget.checked })}
              />
              <Select
                style={{ flex: 1, minWidth: 0 }}
                allowDeselect={false}
                data={animTargetOptions}
                value={liveLink.syncAnimTarget}
                onChange={(val) => { if (val) setLiveLinkOptions({ syncAnimTarget: val }); }}
              />
            </Group>

            <Switch
              label=".timeline 输入同步"
              checked={liveLink.syncTimelineEnabled}
              onChange={(e) => setLiveLinkOptions({ syncTimelineEnabled: e.currentTarget.checked })}
            />

            {timelineInputs.length > 0 && (
              <Stack gap={4} pl={8} miw={0}>
                {timelineInputs.map((input, idx) => {
                  const compatible = getCompatibleLiveTargetsForInput(input, liveLink.targets, editorSchema);
                  const autoResolved = resolveInputLiveTargetId(input, {}, liveLink.targets, editorSchema);
                  const explicitVal = liveLink.timelineInputMappings[input.id] ?? '';
                  const opts = [
                    { value: '', label: autoResolved ? `自动 → ${autoResolved}` : `自动 (${input.id})` },
                    ...compatible.map((t) => ({ value: t.id, label: `${t.displayName} (${t.id})` })),
                  ];
                  if (explicitVal && !opts.some((o) => o.value === explicitVal)) {
                    opts.push({ value: explicitVal, label: `${explicitVal} (不可用)` });
                  }
                  return (
                    <Group key={`${input.id}-${idx}`} gap={6} wrap="nowrap" miw={0}>
                      <Text size="xs" ff="monospace" c="dimmed" w={84} truncate title={`${input.id} (${input.type})`}>{input.id || '<empty>'}</Text>
                      <Select
                        style={{ flex: 1, minWidth: 0 }}
                        allowDeselect={false}
                        data={opts}
                        value={explicitVal}
                        onChange={(val) => setTimelineInputMapping(input.id, val ?? '')}
                      />
                    </Group>
                  );
                })}
              </Stack>
            )}

            {liveLink.activePreview && liveLink.activePreview.mode !== 'none' && (
              <Alert color="indigo" variant="light" py={5} px={8}>
                <Text size="xs" ff="monospace" c="indigo.8">
                  预览中: {liveLink.activePreview.mode} · {liveLink.activePreview.target ?? '-'} · t={formatFrameWithSec(secToFrame(liveLink.activePreview.time))} · {liveLink.activePreview.playing ? '播放' : '暂停'} ({liveLink.activePreview.speed}x)
                </Text>
              </Alert>
            )}
          </Stack>

          <Divider />

          {/* Section 3: Live [Bindable] Properties */}
          <Stack gap={6} p="8px 10px" miw={0}>
            <Group justify="space-between" gap={6} wrap="nowrap">
              <Text size="xs" fw={600} c="dimmed" tt="uppercase" style={{ letterSpacing: '0.04em' }}>活体 [Bindable] 属性</Text>
              {targetSchema && <Badge color="gray" variant="light">{filteredProps.length} 项</Badge>}
            </Group>

            <Group gap={6} wrap="nowrap" miw={0}>
              <Select
                style={{ flex: 1, minWidth: 0 }}
                disabled={!isConnected || liveLink.targets.length === 0}
                placeholder="无可用目标"
                allowDeselect={false}
                data={allTargetOptions}
                value={selectedTargetId || null}
                onChange={(val) => setSelectedTargetId(val ?? '')}
              />
              <Tooltip label="读取刷新属性">
                <ActionIcon variant="default" disabled={!isConnected || !selectedTargetId} loading={reading} onClick={() => void readSelectedProps(selectedTargetId)} aria-label="读取刷新属性">
                  <RefreshCw size={12} />
                </ActionIcon>
              </Tooltip>
            </Group>

            <Group gap={4} wrap="nowrap" miw={0}>
              <TextInput
                style={{ flex: 1, minWidth: 0 }}
                placeholder="过滤属性..."
                value={propQuery}
                onChange={(e) => setPropQuery(e.currentTarget.value)}
                leftSection={<Search size={12} color="var(--text-dim)" />}
                leftSectionWidth={26}
                rightSection={propQuery ? (
                  <ActionIcon variant="subtle" color="gray" w={18} h={18} onClick={() => setPropQuery('')} aria-label="清除过滤">
                    <X size={11} />
                  </ActionIcon>
                ) : null}
                rightSectionWidth={22}
              />
              <Tooltip label="还原当前目标已修改属性">
                <Button variant="default" px={6} disabled={!isConnected || !selectedTargetId} leftSection={<RotateCcw size={11} />} onClick={() => void handleRestore(selectedTargetId)}>
                  还原目标
                </Button>
              </Tooltip>
              <Tooltip label="还原全部目标基线快照">
                <Button variant="default" px={6} disabled={!isConnected} onClick={() => void handleRestore(null)}>
                  全局还原
                </Button>
              </Tooltip>
            </Group>

            {writeErrors.length > 0 && (
              <Alert color="red" variant="light" icon={<AlertCircle size={14} />} title="属性写入错误">
                <Stack gap={2}>
                  {writeErrors.map((err, i) => (
                    <Text key={i} size="xs" ff="monospace" style={{ wordBreak: 'break-word' }}>{err}</Text>
                  ))}
                </Stack>
              </Alert>
            )}

            {!isConnected ? (
              <Alert color="gray" variant="light" icon={<Info size={14} />}>
                <Text size="xs" c="dimmed">未连接游戏。连接后可实时读写活体 [Bindable] 属性。</Text>
              </Alert>
            ) : filteredProps.length === 0 ? (
              <Text size="xs" c="dimmed" py={8}>
                {selectedTarget ? '当前目标未匹配到可绑定属性 Schema' : '请选择一个目标'}
              </Text>
            ) : (
              <div className="prop-grid">
                {filteredProps.map((prop) => (
                  <div key={prop.id} className="prop-row" style={prop.valueType === 'color' || prop.valueType === 'angle' ? { alignItems: 'start' } : undefined}>
                    <Tooltip label={`${prop.id} (${prop.valueType})${prop.canWrite ? '' : ' [只读]'}`}>
                      <span className="prop-name" style={prop.valueType === 'color' || prop.valueType === 'angle' ? { paddingTop: 4 } : undefined}>
                        {prop.id}
                      </span>
                    </Tooltip>
                    <PropertyControl prop={prop} value={propValues[prop.id]} disabled={!isConnected} onChange={(next) => handlePropChange(prop.id, next)} />
                  </div>
                ))}
              </div>
            )}
          </Stack>
        </Stack>
      </ScrollArea>
    </div>
  );
}
