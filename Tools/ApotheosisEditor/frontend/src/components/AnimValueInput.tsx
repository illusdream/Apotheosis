import { ColorInput, NumberInput, Select, Stack, Switch, Text, TextInput } from '@mantine/core';
import { COMPOSITE_ARM_STRETCH_VALUES, type KnownValueType } from '../types/assets';
import {
  angleZToQuat, asVec, DEG_TO_RAD, quatToAngleZ, RAD_TO_DEG, readChannelTangent, writeChannelTangent,
} from '../modules/animation/animationEval';
import { quatNormalize } from '../modules/skeleton/skeletonMath';

const VEC_AXES = [
  { key: 'X', color: '#3F51B5' },
  { key: 'Y', color: '#009688' },
  { key: 'Z', color: '#F57C00' },
  { key: 'W', color: '#7E57C2' },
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

export interface AnimValueInputProps {
  type: KnownValueType;
  value: unknown;
  isTangent?: boolean;
  keyValue?: unknown;
  onChange: (v: unknown) => void;
}

export function AnimValueInput({
  type, value, isTangent = false, keyValue, onChange,
}: AnimValueInputProps) {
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

  if (type === 'vec2' || type === 'vec3' || type === 'vec4') {
    const len = type === 'vec2' ? 2 : type === 'vec3' ? 3 : 4;
    return renderNumberRow(asVec(value, len, 0), 0.05, VEC_AXES);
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
