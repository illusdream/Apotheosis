import type React from 'react';
import { ActionIcon, Divider, Tooltip } from '@mantine/core';
import { Layers, Maximize2, MousePointer2, Move, RotateCw, Waypoints } from 'lucide-react';
import type { ViewportOverlayContext, ViewportPointerEvent, ViewportTransform } from '../registry';
import { useEditorStore } from '../../store/editorStore';
import type { AnimationClipData, Vec3 } from '../../types/assets';
import { mat2DDet, worldDeltaToParentLocal, type Mat4 } from '../skeleton/skeletonMath';
import { frameToSec, secToFrame } from '../../utils/frameTime';
import {
  angleZToQuat, evaluateSkeletonPose, RAD_TO_DEG, upsertTrackKeyframe,
  type EvaluatedBone2D, type EvaluatedPose2D,
} from './animationEval';
import { requestViewportRedraw, useAnimationLifecycle, useAnimationStore, type AnimTool } from './animationStore';

interface BoneDragState {
  assetPath: string | null;
  boneName: string; mode: 'move' | 'rotate' | 'scale';
  startWorldX: number; startWorldY: number; startAngle: number; boneOriginX: number; boneOriginY: number;
  baseLocalPos: Vec3; baseLocalRot: number; baseLocalScale: Vec3;
  parentMatrix: Mat4; recordedUndo: boolean; hudText: string;
}

interface LabelRect { x: number; y: number; w: number; h: number; }

let activeDrag: BoneDragState | null = null;
let cachedPose: EvaluatedPose2D | null = null;
let cachedView: ViewportTransform | null = null;

useEditorStore.subscribe((state, prev) => {
  if (activeDrag && (state.activeAssetPath !== prev.activeAssetPath || state.activeKind !== 'anim')) {
    activeDrag = null;
  }
});

function distPointToSeg(px: number, py: number, x1: number, y1: number, x2: number, y2: number): number {
  const dx = x2 - x1, dy = y2 - y1, len2 = dx * dx + dy * dy;
  if (len2 < 1e-4) return Math.hypot(px - x1, py - y1);
  const t = Math.max(0, Math.min(1, ((px - x1) * dx + (py - y1) * dy) / len2));
  return Math.hypot(px - (x1 + t * dx), py - (y1 + t * dy));
}

function drawRoundedRectPath(ctx: CanvasRenderingContext2D, x: number, y: number, w: number, h: number, r: number): void {
  const rad = Math.min(r, w * 0.5, h * 0.5);
  ctx.beginPath();
  ctx.moveTo(x + rad, y);
  ctx.lineTo(x + w - rad, y);
  ctx.quadraticCurveTo(x + w, y, x + w, y + rad);
  ctx.lineTo(x + w, y + h - rad);
  ctx.quadraticCurveTo(x + w, y + h, x + w - rad, y + h);
  ctx.lineTo(x + rad, y + h);
  ctx.quadraticCurveTo(x, y + h, x, y + h - rad);
  ctx.lineTo(x, y + rad);
  ctx.quadraticCurveTo(x, y, x + rad, y);
  ctx.closePath();
}

function rectsOverlap(a: LabelRect, b: LabelRect, gap = 3): boolean {
  return !(a.x + a.w + gap <= b.x || b.x + b.w + gap <= a.x || a.y + a.h + gap <= b.y || b.y + b.h + gap <= a.y);
}

// Draw dark translucent capsule label only for hovered or selected bone, preventing overlap
function drawBoneCapsuleLabel(
  ctx: CanvasRenderingContext2D, view: ViewportTransform, anchorX: number, anchorY: number,
  text: string, variant: 'selected' | 'hovered', occupied: LabelRect[],
): void {
  ctx.save();
  ctx.font = variant === 'selected' ? '600 10.5px Consolas, monospace' : '500 10.5px Consolas, monospace';
  const textW = ctx.measureText(text).width;
  const dotR = 2.6;
  const padL = 7, padR = 7, gapDot = 5;
  const w = Math.ceil(padL + dotR * 2 + gapDot + textW + padR);
  const h = 19;

  const clampX = (rawX: number) => Math.max(6, Math.min(view.width - w - 6, rawX));
  const clampY = (rawY: number) => Math.max(6, Math.min(view.height - h - 6, rawY));

  const candidates: Array<[number, number]> = [
    [anchorX + 10, anchorY - h - 6],
    [anchorX + 10, anchorY + 8],
    [anchorX - w - 10, anchorY - h - 6],
    [anchorX - w - 10, anchorY + 8],
  ];
  let box: LabelRect = { x: clampX(candidates[0][0]), y: clampY(candidates[0][1]), w, h };
  for (const [cx, cy] of candidates) {
    const test: LabelRect = { x: clampX(cx), y: clampY(cy), w, h };
    if (!occupied.some((o) => rectsOverlap(o, test))) {
      box = test;
      break;
    }
  }
  if (occupied.some((o) => rectsOverlap(o, box))) {
    const topMost = Math.min(...occupied.map((o) => o.y));
    box = { ...box, y: clampY(topMost - h - 4) };
  }
  occupied.push(box);

  // Subtle leader tick from anchor to capsule
  ctx.strokeStyle = variant === 'selected' ? 'rgba(159, 168, 218, 0.55)' : 'rgba(128, 203, 196, 0.48)';
  ctx.lineWidth = 1;
  ctx.beginPath();
  ctx.moveTo(anchorX, anchorY);
  ctx.lineTo(box.x + (box.x >= anchorX ? 2 : box.w - 2), box.y + box.h * 0.5);
  ctx.stroke();

  drawRoundedRectPath(ctx, box.x, box.y, box.w, box.h, 9.5);
  ctx.fillStyle = variant === 'selected' ? 'rgba(22, 26, 36, 0.92)' : 'rgba(26, 30, 38, 0.86)';
  ctx.fill();
  ctx.strokeStyle = variant === 'selected' ? 'rgba(121, 134, 203, 0.85)' : 'rgba(128, 203, 196, 0.65)';
  ctx.lineWidth = 1;
  ctx.stroke();

  ctx.beginPath();
  ctx.arc(box.x + padL + dotR, box.y + box.h * 0.5, dotR, 0, Math.PI * 2);
  ctx.fillStyle = variant === 'selected' ? '#7986CB' : '#4DB6AC';
  ctx.fill();

  ctx.fillStyle = variant === 'selected' ? '#F8FAFC' : '#E2E8F0';
  ctx.textBaseline = 'middle';
  ctx.fillText(text, box.x + padL + dotR * 2 + gapDot, box.y + box.h * 0.5 + 0.5);
  ctx.restore();
}

function drawBonePose(
  ctx: CanvasRenderingContext2D, view: ViewportTransform, pose: EvaluatedPose2D,
  stroke: string, fill: string, selName?: string | null, hoverName?: string | null, ghost = false,
): void {
  for (const b of pose.bones) {
    const [x0, y0] = view.worldToScreen(b.wx, b.wy), [x1, y1] = view.worldToScreen(b.tipX, b.tipY);
    const isSel = !ghost && selName === b.name;
    const isHov = !ghost && !isSel && hoverName === b.name;
    const parent = b.parent ? pose.byName.get(b.parent) : null;
    if (parent) {
      const [px, py] = view.worldToScreen(parent.wx, parent.wy);
      ctx.save(); ctx.strokeStyle = ghost ? stroke : 'rgba(148,163,184,0.25)'; ctx.lineWidth = 1; ctx.setLineDash([3, 3]);
      ctx.beginPath(); ctx.moveTo(px, py); ctx.lineTo(x0, y0); ctx.stroke(); ctx.restore();
    }
    const segLen = Math.hypot(x1 - x0, y1 - y0);
    ctx.beginPath();
    if (b.length > 0 && segLen > 2) {
      const nx = -(y1 - y0) / segLen, ny = (x1 - x0) / segLen, w = Math.max(3, Math.min(8, segLen * 0.14));
      const mx = x0 + (x1 - x0) * 0.2, my = y0 + (y1 - y0) * 0.2;
      ctx.moveTo(x0, y0); ctx.lineTo(mx + nx * w, my + ny * w); ctx.lineTo(x1, y1); ctx.lineTo(mx - nx * w, my - ny * w);
    } else {
      const r = isSel ? 6 : isHov ? 5.2 : 4.5;
      ctx.moveTo(x0, y0 - r); ctx.lineTo(x0 + r, y0); ctx.lineTo(x0, y0 + r); ctx.lineTo(x0 - r, y0);
    }
    ctx.closePath();
    ctx.fillStyle = isSel ? 'rgba(63,81,181,0.44)' : isHov ? 'rgba(0,150,136,0.34)' : fill;
    ctx.strokeStyle = isSel ? '#9FA8DA' : isHov ? '#80CBC4' : stroke;
    ctx.lineWidth = isSel ? 2 : isHov ? 1.6 : 1.3;
    ctx.fill(); ctx.stroke();

    ctx.beginPath(); ctx.arc(x0, y0, isSel ? 4.2 : isHov ? 3.6 : 3, 0, Math.PI * 2);
    ctx.fillStyle = isSel ? '#C5CAE9' : isHov ? '#B2DFDB' : stroke; ctx.fill();
  }
  if (!ghost) {
    ctx.fillStyle = 'rgba(38, 166, 154, 0.9)';
    for (const s of pose.sockets) {
      const [sx, sy] = view.worldToScreen(s.wx, s.wy);
      ctx.beginPath(); ctx.moveTo(sx, sy - 3.5); ctx.lineTo(sx + 3.5, sy); ctx.lineTo(sx, sy + 3.5); ctx.lineTo(sx - 3.5, sy); ctx.closePath(); ctx.fill();
    }
  }
}

function drawBoneGizmo(ctx: CanvasRenderingContext2D, view: ViewportTransform, bone: EvaluatedBone2D, tool: AnimTool, coordSpace: 'world' | 'local'): void {
  if (tool === 'select' || tool === 'ik') return;
  const [ox, oy] = view.worldToScreen(bone.wx, bone.wy), flip = view.mirrorX ? -1 : 1;
  ctx.save();
  if (tool === 'rotate') {
    const r = Math.max(24, Math.min(48, (bone.length || 12) * view.zoom * 0.75));
    ctx.strokeStyle = 'rgba(245,124,0,0.88)'; ctx.lineWidth = 1.6; ctx.setLineDash([5, 4]);
    ctx.beginPath(); ctx.arc(ox, oy, r, 0, Math.PI * 2); ctx.stroke(); ctx.setLineDash([]);
    ctx.fillStyle = '#F57C00'; ctx.beginPath(); ctx.arc(ox + Math.cos(bone.wRot) * r * flip, oy + Math.sin(bone.wRot) * r, 4, 0, Math.PI * 2); ctx.fill();
  } else {
    const baseAng = coordSpace === 'local' ? bone.parentWRot : 0;
    for (const [ang, color] of [[baseAng, '#EF5350'], [baseAng + Math.PI / 2, '#26A69A']] as const) {
      const ex = ox + Math.cos(ang) * 34 * flip, ey = oy + Math.sin(ang) * 34;
      ctx.strokeStyle = color; ctx.fillStyle = color; ctx.lineWidth = 1.8;
      ctx.beginPath(); ctx.moveTo(ox, oy); ctx.lineTo(ex, ey); ctx.stroke();
      if (tool === 'scale') ctx.fillRect(ex - 3, ey - 3, 6, 6);
      else { ctx.beginPath(); ctx.arc(ex, ey, 3.5, 0, Math.PI * 2); ctx.fill(); }
    }
  }
  ctx.restore();
}

export function renderAnimationViewportOverlay({ ctx, view, activeKind, document }: ViewportOverlayContext): void {
  if (activeKind !== 'anim' || !document) return;
  const st = useAnimationStore.getState();
  cachedView = view;
  if (!st.skelData?.Bones?.length) { cachedPose = null; return; }
  const clip = document as AnimationClipData;

  if (st.onionSkinEnabled) {
    const ghosts = [
      { dt: -0.1, s: 'rgba(239,83,80,0.28)', f: 'rgba(239,83,80,0.08)' }, { dt: -0.05, s: 'rgba(239,83,80,0.48)', f: 'rgba(239,83,80,0.14)' },
      { dt: 0.05, s: 'rgba(38,166,154,0.48)', f: 'rgba(38,166,154,0.14)' }, { dt: 0.1, s: 'rgba(38,166,154,0.28)', f: 'rgba(38,166,154,0.08)' },
    ];
    for (const g of ghosts) {
      const gt = st.currentTime + g.dt;
      if (gt >= 0 && gt <= Math.max(clip.duration || 0, 0.01)) {
        drawBonePose(ctx, view, evaluateSkeletonPose(st.skelData, clip, gt, st.mutedTracks, st.soloTrack), g.s, g.f, null, null, true);
      }
    }
  }

  const pose = evaluateSkeletonPose(st.skelData, clip, st.currentTime, st.mutedTracks, st.soloTrack);
  cachedPose = pose;
  drawBonePose(ctx, view, pose, '#E2E8F0', 'rgba(226,232,240,0.14)', st.selectedBoneName, st.hoveredBoneName);

  const selBone = st.selectedBoneName ? pose.byName.get(st.selectedBoneName) : null;
  if (selBone) drawBoneGizmo(ctx, view, selBone, st.tool, st.coordSpace);

  // Render clean dark translucent capsule labels ONLY for selected and/or hovered bone
  const occupiedLabels: LabelRect[] = [];
  if (selBone) {
    const [sx, sy] = view.worldToScreen(selBone.wx, selBone.wy);
    drawBoneCapsuleLabel(ctx, view, sx, sy, selBone.name, 'selected', occupiedLabels);
  }
  const hovBone = st.hoveredBoneName && st.hoveredBoneName !== st.selectedBoneName ? pose.byName.get(st.hoveredBoneName) : null;
  if (hovBone) {
    const [hx, hy] = view.worldToScreen(hovBone.wx, hovBone.wy);
    drawBoneCapsuleLabel(ctx, view, hx, hy, hovBone.name, 'hovered', occupiedLabels);
  }

  if (activeDrag?.hudText) {
    ctx.save();
    ctx.font = '600 11px Consolas, monospace';
    const tw = ctx.measureText(activeDrag.hudText).width;
    const bx = view.width - tw - 24, by = 10, bw = tw + 16, bh = 22;
    drawRoundedRectPath(ctx, bx, by, bw, bh, 6);
    ctx.fillStyle = 'rgba(24, 28, 36, 0.90)';
    ctx.fill();
    ctx.strokeStyle = 'rgba(121, 134, 203, 0.72)';
    ctx.lineWidth = 1;
    ctx.stroke();
    ctx.fillStyle = '#E8EAF6';
    ctx.textBaseline = 'middle';
    ctx.fillText(activeDrag.hudText, bx + 8, by + bh * 0.5 + 0.5);
    ctx.restore();
  }
}

function hitTestBone(sx: number, sy: number): EvaluatedBone2D | null {
  if (!cachedPose || !cachedView) return null;
  let best: EvaluatedBone2D | null = null, bestDist = 14;
  for (const b of cachedPose.bones) {
    const [x0, y0] = cachedView.worldToScreen(b.wx, b.wy), [x1, y1] = cachedView.worldToScreen(b.tipX, b.tipY);
    const d = b.length > 0 ? distPointToSeg(sx, sy, x0, y0, x1, y1) : Math.hypot(sx - x0, sy - y0);
    if (d < bestDist) { bestDist = d; best = b; }
  }
  return best;
}

export function onAnimationPointerDown(e: ViewportPointerEvent): boolean {
  if (e.button !== 0 || !cachedPose) return false;
  const st = useAnimationStore.getState();
  const hit = hitTestBone(e.screenX, e.screenY);
  const target = hit ?? (st.tool !== 'select' && st.selectedBoneName ? cachedPose.byName.get(st.selectedBoneName) ?? null : null);
  if (!target) { st.setSelectedBoneName(null); return false; }

  st.setSelectedBoneName(target.name);
  const clip = useEditorStore.getState().document as AnimationClipData | null;
  if (clip) {
    const suf = st.tool === 'move' ? '.Position' : st.tool === 'scale' ? '.Scale' : '.Rotation';
    const idx = clip.tracks.findIndex((t) => t.property === `${target.name}${suf}` || t.property.startsWith(`${target.name}.`));
    if (idx >= 0) st.setSelectedTrackIndex(idx);
  }
  if (st.tool === 'move' || st.tool === 'rotate' || st.tool === 'scale') {
    e.originalEvent.currentTarget.setPointerCapture(e.originalEvent.pointerId);
    activeDrag = {
      assetPath: useEditorStore.getState().activeAssetPath,
      boneName: target.name, mode: st.tool, startWorldX: e.worldX, startWorldY: e.worldY,
      startAngle: Math.atan2(e.worldY - target.wy, e.worldX - target.wx), boneOriginX: target.wx, boneOriginY: target.wy,
      baseLocalPos: [...target.localPos] as Vec3, baseLocalRot: target.localRot, baseLocalScale: [...target.localScale] as Vec3,
      parentMatrix: target.parentMatrix, recordedUndo: false, hudText: '',
    };
  }
  return true;
}

export function onAnimationPointerMove(e: ViewportPointerEvent): boolean {
  if (!activeDrag) {
    const hit = hitTestBone(e.screenX, e.screenY);
    useAnimationStore.getState().setHoveredBoneName(hit?.name ?? null);
    return false;
  }
  const ed = useEditorStore.getState();
  if (ed.activeKind !== 'anim' || !ed.document || ed.activeAssetPath !== activeDrag.assetPath) { activeDrag = null; return false; }
  const st = useAnimationStore.getState(), clip = ed.document as AnimationClipData, d = activeDrag;
  const recordUndo = !d.recordedUndo;
  d.recordedUndo = true;

  const commitKey = (prop: string, type: 'angle' | 'quat' | 'vec3', val: unknown) => {
    const keyTime = frameToSec(secToFrame(st.currentTime));
    ed.updateDocument<AnimationClipData>((prev) => {
      const res = upsertTrackKeyframe(prev, prop, type, keyTime, val);
      st.setSelectedTrackIndex(res.trackIndex);
      st.setSelectedKeys([{ trackIndex: res.trackIndex, keyIndex: res.keyIndex }]);
      return res.nextClip;
    }, { recordUndo });
  };

  if (d.mode === 'rotate') {
    const cur = Math.atan2(e.worldY - d.boneOriginY, e.worldX - d.boneOriginX);
    const delta = Math.atan2(Math.sin(cur - d.startAngle), Math.cos(cur - d.startAngle));
    const localDelta = mat2DDet(d.parentMatrix) < 0 ? -delta : delta;
    const nextRot = d.baseLocalRot + localDelta;
    const prop = `${d.boneName}.Rotation`, useAngle = clip.tracks.find((t) => t.property === prop)?.type === 'angle';
    d.hudText = `${prop}: ${(nextRot * RAD_TO_DEG).toFixed(1)}°`;
    commitKey(prop, useAngle ? 'angle' : 'quat', useAngle ? nextRot : angleZToQuat(nextRot));
  } else if (d.mode === 'move') {
    const [dlx, dly] = worldDeltaToParentLocal(d.parentMatrix, e.worldX - d.startWorldX, e.worldY - d.startWorldY);
    const nextPos: Vec3 = [Number((d.baseLocalPos[0] + dlx).toFixed(2)), Number((d.baseLocalPos[1] + dly).toFixed(2)), d.baseLocalPos[2]];
    d.hudText = `${d.boneName}.Position: (${nextPos[0]}, ${nextPos[1]})`;
    commitKey(`${d.boneName}.Position`, 'vec3', nextPos);
  } else {
    const dx = (e.worldX - d.startWorldX) * 0.03, dy = (e.worldY - d.startWorldY) * 0.03;
    const nextScale: Vec3 = [Number(Math.max(0.05, d.baseLocalScale[0] + dx).toFixed(3)), Number(Math.max(0.05, d.baseLocalScale[1] + (e.shiftKey ? dx : dy)).toFixed(3)), d.baseLocalScale[2]];
    d.hudText = `${d.boneName}.Scale: (${nextScale[0]}, ${nextScale[1]})`;
    commitKey(`${d.boneName}.Scale`, 'vec3', nextScale);
  }
  requestViewportRedraw();
  return true;
}

export function onAnimationPointerUp(e: ViewportPointerEvent): boolean {
  if (!activeDrag) return false;
  if (e.originalEvent.currentTarget.hasPointerCapture(e.originalEvent.pointerId)) e.originalEvent.currentTarget.releasePointerCapture(e.originalEvent.pointerId);
  activeDrag = null;
  requestViewportRedraw();
  return true;
}

export function onAnimationPointerCancel(e: ViewportPointerEvent): boolean {
  return onAnimationPointerUp(e);
}

export function AnimationViewportToolbar() {
  useAnimationLifecycle();
  const { tool, setTool, coordSpace, toggleCoordSpace, onionSkinEnabled, toggleOnionSkin, ikNotice } = useAnimationStore();
  const setStatus = useEditorStore((s) => s.setStatus);

  const toolBtn = (id: AnimTool, label: string, icon: React.ReactNode, dimWhenInactive = false) => {
    const active = tool === id;
    return (
      <Tooltip key={id} label={label} position="right" offset={8}>
        <ActionIcon
          variant="subtle"
          w={26}
          h={26}
          className="viewport-tool-ai"
          data-active={active ? 'indigo' : undefined}
          style={dimWhenInactive && !active ? { opacity: 0.7 } : undefined}
          onClick={() => {
            setTool(id);
            if (id === 'ik') setStatus('IK 求解占位：当前版本请使用旋转 / 平移 / 缩放工具直接 K 帧');
          }}
          aria-label={label}
        >
          {icon}
        </ActionIcon>
      </Tooltip>
    );
  };

  const coordLabel = coordSpace === 'world'
    ? '当前：世界坐标系 (World)，点击切换局部坐标系 (Local)'
    : '当前：局部坐标系 (Local)，点击切换世界坐标系 (World)';
  const onionLabel = onionSkinEnabled ? '关闭洋葱皮 (Onion Skin)' : '开启洋葱皮 (Onion Skin)';

  return (
    <div style={{ display: 'flex', alignItems: 'flex-start', gap: 6 }}>
      <div className="viewport-float-bar">
        {toolBtn('select', '选择骨骼 (Select)', <MousePointer2 size={14} />)}
        {toolBtn('move', '平移骨骼并 K 帧 (Move)', <Move size={14} />)}
        {toolBtn('rotate', '旋转骨骼并 K 帧 (Rotate)', <RotateCw size={14} />)}
        {toolBtn('scale', '缩放骨骼并 K 帧 (Scale)', <Maximize2 size={14} />)}
        <Divider w={18} my={2} color="rgba(255, 255, 255, 0.16)" />
        {toolBtn('ik', 'IK 工具（占位）', <Waypoints size={14} />, true)}
        <Divider w={18} my={2} color="rgba(255, 255, 255, 0.16)" />
        <Tooltip label={coordLabel} position="right" offset={8}>
          <ActionIcon
            variant="subtle"
            w={26}
            h={26}
            className="viewport-tool-ai input-mono"
            data-active={coordSpace === 'local' ? 'teal' : undefined}
            style={{ fontWeight: 700, fontSize: 11.5 }}
            onClick={toggleCoordSpace}
            aria-label={coordLabel}
          >
            {coordSpace === 'world' ? 'W' : 'L'}
          </ActionIcon>
        </Tooltip>
        <Tooltip label={onionLabel} position="right" offset={8}>
          <ActionIcon
            variant="subtle"
            w={26}
            h={26}
            className="viewport-tool-ai"
            data-active={onionSkinEnabled ? 'teal' : undefined}
            onClick={toggleOnionSkin}
            aria-label={onionLabel}
          >
            <Layers size={14} />
          </ActionIcon>
        </Tooltip>
      </div>
      {ikNotice && <div className="viewport-float-notice">{ikNotice}</div>}
    </div>
  );
}
