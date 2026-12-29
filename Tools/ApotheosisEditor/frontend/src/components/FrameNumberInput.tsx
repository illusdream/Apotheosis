import type React from 'react';
import { Group, NumberInput, Text } from '@mantine/core';
import { formatSecShort, frameToSec, secToFrame, secToSignedFrame, signedFrameToSec } from '../utils/frameTime';

export interface FrameNumberInputProps {
  valueSec: number;
  onChangeSec: (sec: number) => void;
  minFrames?: number;
  maxFrames?: number;
  stepFrames?: number;
  allowNegative?: boolean;
  disabled?: boolean;
  hideControls?: boolean;
  showSecHint?: boolean;
  secHintLabel?: string;
  w?: number | string;
  style?: React.CSSProperties;
  ariaLabel?: string;
  placeholder?: string;
}

export function FrameNumberInput({
  valueSec, onChangeSec, minFrames, maxFrames, stepFrames = 1, allowNegative = false, disabled = false,
  hideControls = false, showSecHint = true, secHintLabel, w, style, ariaLabel, placeholder,
}: FrameNumberInputProps) {
  const minF = allowNegative
    ? (minFrames !== undefined && Number.isFinite(minFrames) ? Math.round(minFrames) : undefined)
    : Math.max(0, Math.round(minFrames !== undefined && Number.isFinite(minFrames) ? minFrames : 0));
  const maxF = maxFrames !== undefined && Number.isFinite(maxFrames)
    ? (minF !== undefined ? Math.max(minF, Math.round(maxFrames)) : Math.round(maxFrames))
    : undefined;
  const rawFrame = allowNegative ? secToSignedFrame(valueSec) : secToFrame(valueSec);
  let clampedFrame = rawFrame;
  if (minF !== undefined && clampedFrame < minF) clampedFrame = minF;
  if (maxF !== undefined && clampedFrame > maxF) clampedFrame = maxF;
  const secValue = allowNegative ? signedFrameToSec(clampedFrame) : frameToSec(clampedFrame);
  const hintText = secHintLabel ?? formatSecShort(secValue);

  const input = (
    <NumberInput
      w={w}
      style={w !== undefined ? undefined : { flex: 1, minWidth: 0 }}
      value={clampedFrame}
      min={minF}
      max={maxF}
      step={stepFrames}
      allowNegative={allowNegative}
      allowDecimal={false}
      decimalScale={0}
      suffix="f"
      clampBehavior="blur"
      disabled={disabled}
      hideControls={hideControls}
      placeholder={placeholder}
      aria-label={ariaLabel}
      styles={{ input: { fontFamily: 'var(--font-mono)', fontVariantNumeric: 'tabular-nums', paddingLeft: 6, paddingRight: 6 } }}
      onChange={(val) => {
        if (val === '' || val === '-') return;
        const n = typeof val === 'number' ? val : Number(val);
        if (!Number.isFinite(n)) return;
        const nextF = Math.round(n);
        if (minF !== undefined && nextF < minF) return;
        if (maxF !== undefined && nextF > maxF) return;
        onChangeSec(allowNegative ? signedFrameToSec(nextF) : frameToSec(nextF));
      }}
    />
  );

  if (!showSecHint) {
    return style ? <div style={style}>{input}</div> : input;
  }

  return (
    <Group gap={6} wrap="nowrap" align="center" style={{ minWidth: 0, ...style }}>
      {input}
      <Text size="xs" ff="monospace" c="dimmed" style={{ whiteSpace: 'nowrap', flexShrink: 0, fontSize: 10.5, fontVariantNumeric: 'tabular-nums' }}>
        {hintText}
      </Text>
    </Group>
  );
}
