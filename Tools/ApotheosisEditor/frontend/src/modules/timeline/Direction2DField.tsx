import { useCallback, useRef, useState, type PointerEvent as ReactPointerEvent } from 'react';
import { Group, NumberInput, Stack, Text } from '@mantine/core';

export interface Direction2DFieldProps {
  value: [number, number];
  onChange: (next: [number, number]) => void;
}

const DIAL_SIZE = 44;
const DIAL_CENTER = DIAL_SIZE / 2;
const DIAL_RING_RADIUS = 19;
const DIAL_HANDLE_RADIUS = 14.5;

function cleanZero(n: number): number {
  return Object.is(n, -0) || Math.abs(n) < 1e-12 ? 0 : n;
}

function round6(n: number): number {
  return cleanZero(Math.round(n * 1_000_000) / 1_000_000);
}

function normalizeAngleDeg(deg: number): number {
  if (!Number.isFinite(deg)) return 0;
  let a = ((deg % 360) + 360) % 360;
  if (a > 180) a -= 360;
  if (Math.abs(a + 180) < 1e-9) a = 180;
  return cleanZero(a);
}

function normalizeVector(vec: readonly [number, number]): [number, number] {
  const x = Number.isFinite(vec[0]) ? vec[0] : 1;
  const y = Number.isFinite(vec[1]) ? vec[1] : 0;
  const lenSq = x * x + y * y;
  if (lenSq < 1e-10) return [1, 0];
  const invLen = 1 / Math.sqrt(lenSq);
  return [cleanZero(x * invLen), cleanZero(y * invLen)];
}

/** 将 Terraria/XNA 2D 向量（+X 向右、+Y 向下、顺时针为正）转换为 (-180, 180] 度数。 */
function vectorToAngleDeg(vec: readonly [number, number]): number {
  const x = Number.isFinite(vec[0]) ? vec[0] : 1;
  const y = Number.isFinite(vec[1]) ? vec[1] : 0;
  if (x * x + y * y < 1e-10) return 0;
  const deg = normalizeAngleDeg((Math.atan2(y, x) * 180) / Math.PI);
  return cleanZero(Number(deg.toFixed(2)));
}

/** 将度数（顺时针为正）转换为严格单位长度的归一化 [x, y] 向量。 */
function angleDegToUnitVector(deg: number): [number, number] {
  const a = normalizeAngleDeg(deg);
  if (Math.abs(a) < 1e-9) return [1, 0];
  if (Math.abs(a - 90) < 1e-9) return [0, 1];
  if (Math.abs(a + 90) < 1e-9) return [0, -1];
  if (Math.abs(Math.abs(a) - 180) < 1e-9) return [-1, 0];
  const rad = (a * Math.PI) / 180;
  return [round6(Math.cos(rad)), round6(Math.sin(rad))];
}

function formatComponent(n: number): string {
  return cleanZero(Number(n.toFixed(3))).toFixed(2);
}

export function Direction2DField({ value, onChange }: Direction2DFieldProps) {
  const svgRef = useRef<SVGSVGElement | null>(null);
  const draggingRef = useRef(false);
  const [dragging, setDragging] = useState(false);

  const [ux, uy] = normalizeVector(value);
  const angleDeg = vectorToAngleDeg(value);
  const tipX = DIAL_CENTER + ux * DIAL_HANDLE_RADIUS;
  const tipY = DIAL_CENTER + uy * DIAL_HANDLE_RADIUS;

  const emitFromPointer = useCallback((e: ReactPointerEvent<SVGSVGElement>) => {
    const svg = svgRef.current;
    if (!svg) return;
    const rect = svg.getBoundingClientRect();
    const dx = e.clientX - (rect.left + rect.width * 0.5);
    const dy = e.clientY - (rect.top + rect.height * 0.5);
    if (dx * dx + dy * dy < 1e-6) return;
    let deg = (Math.atan2(dy, dx) * 180) / Math.PI;
    if (e.shiftKey) deg = Math.round(deg / 15) * 15;
    onChange(angleDegToUnitVector(deg));
  }, [onChange]);

  const handlePointerDown = useCallback((e: ReactPointerEvent<SVGSVGElement>) => {
    if (e.button !== 0) return;
    e.preventDefault();
    e.currentTarget.setPointerCapture(e.pointerId);
    draggingRef.current = true;
    setDragging(true);
    emitFromPointer(e);
  }, [emitFromPointer]);

  const handlePointerMove = useCallback((e: ReactPointerEvent<SVGSVGElement>) => {
    if (!draggingRef.current) return;
    emitFromPointer(e);
  }, [emitFromPointer]);

  const endDrag = useCallback((e: ReactPointerEvent<SVGSVGElement>) => {
    if (!draggingRef.current) return;
    draggingRef.current = false;
    setDragging(false);
    if (e.currentTarget.hasPointerCapture(e.pointerId)) {
      e.currentTarget.releasePointerCapture(e.pointerId);
    }
  }, []);

  return (
    <Group gap={8} wrap="nowrap" align="center" miw={0}>
      <svg
        ref={svgRef}
        width={DIAL_SIZE}
        height={DIAL_SIZE}
        viewBox={`0 0 ${DIAL_SIZE} ${DIAL_SIZE}`}
        role="slider"
        aria-label="二维方向"
        aria-valuemin={-180}
        aria-valuemax={180}
        aria-valuenow={angleDeg}
        style={{
          flexShrink: 0,
          cursor: dragging ? 'grabbing' : 'grab',
          touchAction: 'none',
          userSelect: 'none',
          display: 'block',
        }}
        onPointerDown={handlePointerDown}
        onPointerMove={handlePointerMove}
        onPointerUp={endDrag}
        onPointerCancel={endDrag}
      >
        <title>拖拽调整方向（按住 Shift 以 15° 吸附）</title>
        <circle
          cx={DIAL_CENTER}
          cy={DIAL_CENTER}
          r={DIAL_RING_RADIUS}
          fill="#2B2F36"
          stroke={dragging ? '#60A5FA' : '#525B6B'}
          strokeWidth={1.25}
        />
        <line x1={5} y1={DIAL_CENTER} x2={DIAL_SIZE - 5} y2={DIAL_CENTER} stroke="rgba(255,255,255,0.16)" strokeWidth={1} />
        <line x1={DIAL_CENTER} y1={5} x2={DIAL_CENTER} y2={DIAL_SIZE - 5} stroke="rgba(255,255,255,0.16)" strokeWidth={1} />
        {/* +X 基准方向刻度 */}
        <line x1={DIAL_SIZE - 7} y1={DIAL_CENTER} x2={DIAL_SIZE - 3} y2={DIAL_CENTER} stroke="#94A3B8" strokeWidth={1.5} strokeLinecap="round" />
        <line
          x1={DIAL_CENTER}
          y1={DIAL_CENTER}
          x2={tipX}
          y2={tipY}
          stroke="#38BDF8"
          strokeWidth={1.75}
          strokeLinecap="round"
        />
        <circle cx={DIAL_CENTER} cy={DIAL_CENTER} r={1.8} fill="#CBD5E1" />
        <circle
          cx={tipX}
          cy={tipY}
          r={3.2}
          fill="#38BDF8"
          stroke="#FFFFFF"
          strokeWidth={1.2}
        />
      </svg>

      <Stack gap={2} miw={0} style={{ flex: 1 }}>
        <NumberInput
          size="xs"
          value={angleDeg}
          step={5}
          decimalScale={2}
          suffix="°"
          styles={{ input: { fontFamily: 'var(--font-mono)', fontVariantNumeric: 'tabular-nums' } }}
          onChange={(val) => {
            if (val === '' || val === '-') return;
            const n = typeof val === 'number' ? val : Number(val);
            if (!Number.isFinite(n)) return;
            onChange(angleDegToUnitVector(n));
          }}
        />
        <Text
          size="xs"
          c="dimmed"
          ff="monospace"
          style={{ fontSize: 10.5, lineHeight: 1.2, fontVariantNumeric: 'tabular-nums' }}
        >
          ({formatComponent(ux)}, {formatComponent(uy)})
        </Text>
      </Stack>
    </Group>
  );
}
