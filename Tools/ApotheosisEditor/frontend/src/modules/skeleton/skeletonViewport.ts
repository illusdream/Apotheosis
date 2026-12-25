import type { ViewportOverlayContext, ViewportPointerEvent, ViewportTransform } from '../registry';
import { useEditorStore } from '../../store/editorStore';
import type { SkeletonData, Transform3D } from '../../types/assets';
import { computeSkeletonWorldPose, IDENTITY_MAT4, mat2DDet, normalizeTransform, quatFromEuler, quatToEuler, RAD_TO_DEG, roundNum, worldDeltaToParentLocal, worldPointToParentLocal, type BoneWorldPose, type Mat4, type SkeletonWorldPose } from './skeletonMath';
import { addBoneNode, getActiveSkeleton, mutateSkeleton, nodeVisKey, useSkeletonStore, type SkeletonNodeRef } from './skeletonStore';

type HitTarget = { kind: 'moveFree' | 'moveX' | 'moveY' | 'rotateRing' } | { kind: 'bone' | 'socket'; name: string };
interface ActiveDrag {
  assetPath: string | null;
  mode: 'moveFree' | 'moveX' | 'moveY' | 'rotate' | 'create';
  target: SkeletonNodeRef | null; startDoc: SkeletonData; startTransform: Transform3D;
  parentMatrix: Mat4; originWorld: [number, number]; axisX: [number, number]; axisY: [number, number];
  startWorld: [number, number]; startAngle: number; startEuler: [number, number, number];
  moved: boolean; finalDoc: SkeletonData | null; createParent: string | null;
}

const AXIS_LEN_PX = 40, ROT_RING_PX = 38;
let lastView: ViewportTransform | null = null;
let drag: ActiveDrag | null = null;

function cancelSkeletonDrag(revertSameDoc: boolean): void {
  if (!drag) return;
  const cancelled = drag;
  drag = null;
  const ui = useSkeletonStore.getState();
  ui.setDragHint(null);
  ui.setCreateDraft(null);
  if (revertSameDoc && cancelled.mode !== 'create' && cancelled.moved) {
    const store = useEditorStore.getState();
    if (store.activeKind === 'skel' && store.activeAssetPath === cancelled.assetPath) {
      store.updateDocument(() => cancelled.startDoc, { recordUndo: false });
    }
  }
}

useEditorStore.subscribe((state, prev) => {
  if (drag && (state.activeAssetPath !== prev.activeAssetPath || state.activeKind !== 'skel')) {
    cancelSkeletonDrag(false);
  }
});

function distToSeg(px: number, py: number, ax: number, ay: number, bx: number, by: number): number {
  const dx = bx - ax, dy = by - ay, l2 = dx * dx + dy * dy;
  if (l2 < 1e-4) return Math.hypot(px - ax, py - ay);
  const t = Math.max(0, Math.min(1, ((px - ax) * dx + (py - ay) * dy) / l2));
  return Math.hypot(px - (ax + dx * t), py - (ay + dy * t));
}

function getSelectedPose(pose: SkeletonWorldPose, sel: SkeletonNodeRef | null) {
  if (!sel) return null;
  if (sel.kind === 'bone') {
    const b = pose.bones.get(sel.name);
    return b ? { x: b.x, y: b.y, parentMatrix: b.parent ? (pose.bones.get(b.parent)?.matrix ?? IDENTITY_MAT4) : IDENTITY_MAT4, worldRotZ: b.worldRotZ } : null;
  }
  const s = pose.sockets.get(sel.name);
  return s ? { x: s.x, y: s.y, parentMatrix: pose.bones.get(s.bone)?.matrix ?? IDENTITY_MAT4, worldRotZ: s.worldRotZ } : null;
}

function getAxes(rotZ: number, space: 'local' | 'world'): [[number, number], [number, number]] {
  if (space === 'world') return [[1, 0], [0, 1]];
  const c = Math.cos(rotZ), s = Math.sin(rotZ);
  return [[c, s], [-s, c]];
}

function axisEnd(view: ViewportTransform, ox: number, oy: number, dir: [number, number], lenPx: number): [number, number] {
  const [sx0, sy0] = view.worldToScreen(ox, oy), [sx1, sy1] = view.worldToScreen(ox + dir[0], oy + dir[1]);
  const dx = sx1 - sx0, dy = sy1 - sy0, l = Math.hypot(dx, dy) || 1;
  return [sx0 + (dx / l) * lenPx, sy0 + (dy / l) * lenPx];
}

function drawWedge(ctx: CanvasRenderingContext2D, x0: number, y0: number, x1: number, y1: number, fill: string, stroke: string) {
  const dx = x1 - x0, dy = y1 - y0, len = Math.hypot(dx, dy);
  if (len < 2) return;
  const ux = dx / len, uy = dy / len, px = -uy, py = ux, w = Math.min(7.5, Math.max(3.5, len * 0.14));
  const b = Math.min(len * 0.22, 10), bx = x0 + ux * b, by = y0 + uy * b;
  ctx.beginPath(); ctx.moveTo(x0, y0); ctx.lineTo(bx + px * w, by + py * w); ctx.lineTo(x1, y1); ctx.lineTo(bx - px * w, by - py * w); ctx.closePath();
  ctx.fillStyle = fill; ctx.fill(); ctx.strokeStyle = stroke; ctx.lineWidth = 1.25; ctx.stroke();
}

function drawArrow(ctx: CanvasRenderingContext2D, x0: number, y0: number, x1: number, y1: number, color: string, label: string) {
  const dx = x1 - x0, dy = y1 - y0, l = Math.hypot(dx, dy) || 1, ux = dx / l, uy = dy / l, px = -uy, py = ux;
  ctx.strokeStyle = color; ctx.lineWidth = 2; ctx.beginPath(); ctx.moveTo(x0, y0); ctx.lineTo(x1, y1); ctx.stroke();
  ctx.fillStyle = color; ctx.beginPath();
  ctx.moveTo(x1 + ux * 4, y1 + uy * 4); ctx.lineTo(x1 - ux * 5 + px * 3.5, y1 - uy * 5 + py * 3.5); ctx.lineTo(x1 - ux * 5 - px * 3.5, y1 - uy * 5 - py * 3.5);
  ctx.closePath(); ctx.fill(); ctx.font = 'bold 10px Consolas, monospace'; ctx.fillText(label, x1 + ux * 9 - 3, y1 + uy * 9 + 3);
}

export function renderSkeletonOverlay({ ctx, view, activeKind, document }: ViewportOverlayContext): void {
  if (activeKind !== 'skel' || !document) return;
  lastView = view;
  const ui = useSkeletonStore.getState();
  const pose = computeSkeletonWorldPose(document as SkeletonData);
  const isHidden = (k: 'bone' | 'socket', n: string) => !!ui.hiddenKeys[nodeVisKey(k, n)];

  // 1. Parent-to-child dashed connectors
  ctx.save(); ctx.strokeStyle = 'rgba(148, 163, 184, 0.32)'; ctx.lineWidth = 1; ctx.setLineDash([3, 3]);
  for (const b of pose.boneList) {
    if (!b.parent || isHidden('bone', b.name) || isHidden('bone', b.parent)) continue;
    const p = pose.bones.get(b.parent);
    if (!p) continue;
    const [sx0, sy0] = view.worldToScreen(p.x, p.y), [sx1, sy1] = view.worldToScreen(b.x, b.y);
    if (Math.hypot(sx1 - sx0, sy1 - sy0) > 2) { ctx.beginPath(); ctx.moveTo(sx0, sy0); ctx.lineTo(sx1, sy1); ctx.stroke(); }
  }
  ctx.restore();

  // 2. Bones (wedges + joints)
  for (const b of pose.boneList) {
    if (isHidden('bone', b.name)) continue;
    const isSel = ui.selected?.kind === 'bone' && ui.selected.name === b.name;
    const isHov = ui.hovered?.kind === 'bone' && ui.hovered.name === b.name;
    const [sx0, sy0] = view.worldToScreen(b.x, b.y), [sx1, sy1] = view.worldToScreen(b.tipX, b.tipY);
    const fill = isSel ? 'rgba(255, 202, 40, 0.72)' : isHov ? 'rgba(187, 226, 255, 0.7)' : 'rgba(134, 196, 248, 0.52)';
    if (b.length > 0.01) drawWedge(ctx, sx0, sy0, sx1, sy1, fill, isSel ? '#fde047' : 'rgba(18, 22, 28, 0.85)');
    ctx.beginPath(); ctx.arc(sx0, sy0, isSel ? 5 : 4, 0, Math.PI * 2);
    ctx.fillStyle = isSel ? '#ffca28' : isHov ? '#e0f2fe' : '#60a5fa'; ctx.fill();
    ctx.strokeStyle = '#0f172a'; ctx.lineWidth = 1.4; ctx.stroke();
    if (b.length <= 0.01) { ctx.beginPath(); ctx.arc(sx0, sy0, isSel ? 8.5 : 7, 0, Math.PI * 2); ctx.strokeStyle = isSel ? '#ffca28' : 'rgba(96, 165, 250, 0.65)'; ctx.lineWidth = 1.1; ctx.stroke(); }
    if (isSel || isHov) { ctx.font = '11px Consolas, monospace'; ctx.fillStyle = isSel ? '#fef08a' : '#e2e8f0'; ctx.fillText(b.name, sx0 + 8, sy0 - 6); }
  }

  // 3. Sockets (cyan diamonds)
  for (const s of pose.socketList) {
    if (isHidden('socket', s.name)) continue;
    const isSel = ui.selected?.kind === 'socket' && ui.selected.name === s.name;
    const isHov = ui.hovered?.kind === 'socket' && ui.hovered.name === s.name;
    const [sx, sy] = view.worldToScreen(s.x, s.y);
    const host = pose.bones.get(s.bone);
    if (host && !isHidden('bone', host.name)) {
      const [hx, hy] = view.worldToScreen(host.x, host.y);
      ctx.save(); ctx.strokeStyle = 'rgba(38, 224, 194, 0.35)'; ctx.setLineDash([2, 3]); ctx.beginPath(); ctx.moveTo(hx, hy); ctx.lineTo(sx, sy); ctx.stroke(); ctx.restore();
    }
    const r = isSel ? 6.5 : 5.5;
    ctx.beginPath(); ctx.moveTo(sx, sy - r); ctx.lineTo(sx + r, sy); ctx.lineTo(sx, sy + r); ctx.lineTo(sx - r, sy); ctx.closePath();
    ctx.fillStyle = isSel ? '#ffca28' : isHov ? '#99f6e4' : '#26e0c2'; ctx.fill(); ctx.strokeStyle = '#0f172a'; ctx.lineWidth = 1.4; ctx.stroke();
    if (isSel || isHov) { ctx.font = '11px Consolas, monospace'; ctx.fillStyle = isSel ? '#fef08a' : '#99f6e4'; ctx.fillText(s.name, sx + 9, sy - 6); }
  }

  // 4. Create-bone rubberband preview
  if (ui.createDraft) {
    const [sx0, sy0] = view.worldToScreen(ui.createDraft.startX, ui.createDraft.startY);
    const [sx1, sy1] = view.worldToScreen(ui.createDraft.endX, ui.createDraft.endY);
    drawWedge(ctx, sx0, sy0, sx1, sy1, 'rgba(76, 139, 245, 0.35)', '#93c5fd');
    const len = Math.hypot(ui.createDraft.endX - ui.createDraft.startX, ui.createDraft.endY - ui.createDraft.startY);
    ctx.font = '11px Consolas, monospace'; ctx.fillStyle = '#bfdbfe'; ctx.fillText(`L=${roundNum(len, 1)}px`, sx1 + 8, sy1 - 6);
  }

  // 5. Transform gizmo for selected visible node
  const selPose = ui.selected && !isHidden(ui.selected.kind, ui.selected.name) ? getSelectedPose(pose, ui.selected) : null;
  if (!selPose) return;
  const [ox, oy] = view.worldToScreen(selPose.x, selPose.y);
  if (ui.toolMode === 'move') {
    const [ax, ay] = getAxes(selPose.worldRotZ, ui.coordSpace);
    const [ex, ey] = axisEnd(view, selPose.x, selPose.y, ax, AXIS_LEN_PX), [fx, fy] = axisEnd(view, selPose.x, selPose.y, ay, AXIS_LEN_PX);
    drawArrow(ctx, ox, oy, ex, ey, '#ef5350', 'X'); drawArrow(ctx, ox, oy, fx, fy, '#3ecf8e', 'Y');
    ctx.fillStyle = 'rgba(255, 202, 40, 0.3)'; ctx.strokeStyle = '#ffca28'; ctx.lineWidth = 1.4; ctx.fillRect(ox - 5, oy - 5, 10, 10); ctx.strokeRect(ox - 5, oy - 5, 10, 10);
  } else if (ui.toolMode === 'rotate') {
    ctx.beginPath(); ctx.arc(ox, oy, ROT_RING_PX, 0, Math.PI * 2); ctx.strokeStyle = 'rgba(255, 202, 40, 0.85)'; ctx.lineWidth = 2; ctx.stroke();
    const [rx, ry] = axisEnd(view, selPose.x, selPose.y, [Math.cos(selPose.worldRotZ), Math.sin(selPose.worldRotZ)], ROT_RING_PX);
    ctx.beginPath(); ctx.moveTo(ox, oy); ctx.lineTo(rx, ry); ctx.strokeStyle = 'rgba(255, 202, 40, 0.65)'; ctx.lineWidth = 1.5; ctx.stroke();
    ctx.beginPath(); ctx.arc(rx, ry, 4, 0, Math.PI * 2); ctx.fillStyle = '#ffca28'; ctx.fill();
  }
  if (ui.dragHint) { ctx.font = 'bold 11px Consolas, monospace'; ctx.fillStyle = '#fef08a'; ctx.fillText(ui.dragHint, ox + 14, oy - 16); }
}

function hitTest(pose: SkeletonWorldPose, view: ViewportTransform, sx: number, sy: number): HitTarget | null {
  const ui = useSkeletonStore.getState();
  const isHidden = (k: 'bone' | 'socket', n: string) => !!ui.hiddenKeys[nodeVisKey(k, n)];
  const selPose = ui.selected && !isHidden(ui.selected.kind, ui.selected.name) ? getSelectedPose(pose, ui.selected) : null;
  if (selPose) {
    const [ox, oy] = view.worldToScreen(selPose.x, selPose.y);
    if (ui.toolMode === 'move') {
      if (Math.hypot(sx - ox, sy - oy) <= 9) return { kind: 'moveFree' };
      const [ax, ay] = getAxes(selPose.worldRotZ, ui.coordSpace);
      const [ex, ey] = axisEnd(view, selPose.x, selPose.y, ax, AXIS_LEN_PX + 6);
      const [fx, fy] = axisEnd(view, selPose.x, selPose.y, ay, AXIS_LEN_PX + 6);
      if (distToSeg(sx, sy, ox, oy, ex, ey) <= 8) return { kind: 'moveX' };
      if (distToSeg(sx, sy, ox, oy, fx, fy) <= 8) return { kind: 'moveY' };
    } else if (ui.toolMode === 'rotate' && Math.abs(Math.hypot(sx - ox, sy - oy) - ROT_RING_PX) <= 12) return { kind: 'rotateRing' };
  }
  for (let i = pose.socketList.length - 1; i >= 0; i--) {
    const s = pose.socketList[i];
    if (isHidden('socket', s.name)) continue;
    const [px, py] = view.worldToScreen(s.x, s.y);
    if (Math.hypot(sx - px, sy - py) <= 9.5) return { kind: 'socket', name: s.name };
  }
  for (let i = pose.boneList.length - 1; i >= 0; i--) {
    const b = pose.boneList[i];
    if (isHidden('bone', b.name)) continue;
    const [px, py] = view.worldToScreen(b.x, b.y);
    if (Math.hypot(sx - px, sy - py) <= 9) return { kind: 'bone', name: b.name };
  }
  let bestBone: BoneWorldPose | null = null, bestDist = 8.5;
  for (const b of pose.boneList) {
    if (isHidden('bone', b.name) || b.length <= 0.01) continue;
    const [x0, y0] = view.worldToScreen(b.x, b.y), [x1, y1] = view.worldToScreen(b.tipX, b.tipY);
    const d = distToSeg(sx, sy, x0, y0, x1, y1);
    if (d < bestDist) { bestDist = d; bestBone = b; }
  }
  return bestBone ? { kind: 'bone', name: bestBone.name } : null;
}

function readNodeTransform(skel: SkeletonData, ref: SkeletonNodeRef): Transform3D | null {
  const raw = ref.kind === 'bone' ? skel.Bones?.find((x) => x.Name === ref.name)?.Rest : skel.Sockets?.find((x) => x.Name === ref.name)?.Offset;
  return raw ? normalizeTransform(raw) : null;
}

function withNodeTransform(skel: SkeletonData, ref: SkeletonNodeRef, next: Transform3D): SkeletonData {
  return ref.kind === 'bone'
    ? { ...skel, Bones: (skel.Bones ?? []).map((b) => (b.Name === ref.name ? { ...b, Rest: next } : b)) }
    : { ...skel, Sockets: (skel.Sockets ?? []).map((s) => (s.Name === ref.name ? { ...s, Offset: next } : s)) };
}

export function onSkeletonPointerDown(e: ViewportPointerEvent): boolean {
  if (e.button !== 0 || !lastView) return false;
  const skel = getActiveSkeleton();
  if (!skel) return false;
  const assetPath = useEditorStore.getState().activeAssetPath;
  const ui = useSkeletonStore.getState(), pose = computeSkeletonWorldPose(skel);

  if (ui.toolMode === 'create') {
    const parentName = ui.selected?.kind === 'bone' ? ui.selected.name
      : ui.selected?.kind === 'socket' ? (skel.Sockets?.find((s) => s.Name === ui.selected?.name)?.Bone ?? null) : null;
    e.originalEvent.currentTarget.setPointerCapture(e.originalEvent.pointerId);
    drag = {
      assetPath, mode: 'create', target: null, startDoc: skel, startTransform: normalizeTransform(null),
      parentMatrix: parentName ? (pose.bones.get(parentName)?.matrix ?? IDENTITY_MAT4) : IDENTITY_MAT4,
      originWorld: [e.worldX, e.worldY], axisX: [1, 0], axisY: [0, 1], startWorld: [e.worldX, e.worldY],
      startAngle: 0, startEuler: [0, 0, 0], moved: false, finalDoc: null, createParent: parentName,
    };
    ui.setCreateDraft({ parentName, startX: e.worldX, startY: e.worldY, endX: e.worldX, endY: e.worldY });
    return true;
  }

  const hit = hitTest(pose, lastView, e.screenX, e.screenY);
  if (!hit) { ui.selectNode(null); return false; }

  let target = ui.selected, dragMode: ActiveDrag['mode'] | null = null;
  if (hit.kind === 'bone' || hit.kind === 'socket') {
    target = { kind: hit.kind, name: hit.name }; ui.selectNode(target);
    dragMode = ui.toolMode === 'move' ? 'moveFree' : ui.toolMode === 'rotate' ? 'rotate' : null;
  } else {
    dragMode = hit.kind === 'rotateRing' ? 'rotate' : hit.kind;
  }
  if (!dragMode || !target) return true;

  const selPose = getSelectedPose(pose, target), startTransform = readNodeTransform(skel, target);
  if (!selPose || !startTransform) return true;
  const [axisX, axisY] = getAxes(selPose.worldRotZ, ui.coordSpace);
  e.originalEvent.currentTarget.setPointerCapture(e.originalEvent.pointerId);
  drag = {
    assetPath, mode: dragMode, target, startDoc: skel, startTransform, parentMatrix: selPose.parentMatrix,
    originWorld: [selPose.x, selPose.y], axisX, axisY, startWorld: [e.worldX, e.worldY],
    startAngle: Math.atan2(e.worldY - selPose.y, e.worldX - selPose.x), startEuler: quatToEuler(startTransform.rot),
    moved: false, finalDoc: null, createParent: null,
  };
  return true;
}

export function onSkeletonPointerMove(e: ViewportPointerEvent): boolean {
  if (!lastView) return false;
  const ui = useSkeletonStore.getState();
  if (!drag) {
    const skel = getActiveSkeleton();
    if (!skel) return false;
    const hit = hitTest(computeSkeletonWorldPose(skel), lastView, e.screenX, e.screenY);
    ui.setHovered(hit && (hit.kind === 'bone' || hit.kind === 'socket') ? { kind: hit.kind, name: hit.name } : null);
    return false;
  }
  const ed = useEditorStore.getState();
  if (ed.activeKind !== 'skel' || ed.activeAssetPath !== drag.assetPath) {
    cancelSkeletonDrag(false);
    return false;
  }
  if (drag.mode === 'create') {
    drag.moved = true;
    ui.setCreateDraft({ parentName: drag.createParent, startX: drag.startWorld[0], startY: drag.startWorld[1], endX: e.worldX, endY: e.worldY });
    return true;
  }
  if (!drag.target || (!drag.moved && Math.hypot(e.worldX - drag.startWorld[0], e.worldY - drag.startWorld[1]) < 1e-4)) return true;
  drag.moved = true;

  if (drag.mode === 'rotate') {
    let delta = Math.atan2(e.worldY - drag.originWorld[1], e.worldX - drag.originWorld[0]) - drag.startAngle;
    while (delta > Math.PI) delta -= Math.PI * 2;
    while (delta < -Math.PI) delta += Math.PI * 2;
    if (e.shiftKey) delta = Math.round((delta * RAD_TO_DEG) / 15) * (15 / RAD_TO_DEG);
    const [ex, ey, ez] = drag.startEuler, localDelta = mat2DDet(drag.parentMatrix) < 0 ? -delta : delta;
    drag.finalDoc = withNodeTransform(drag.startDoc, drag.target, { ...drag.startTransform, rot: quatFromEuler(ex, ey, ez + localDelta) });
    mutateSkeleton(() => drag!.finalDoc!, false); ui.setDragHint(`${roundNum(delta * RAD_TO_DEG, 1)}°`);
    return true;
  }

  let dwx = e.worldX - drag.startWorld[0], dwy = e.worldY - drag.startWorld[1];
  if (drag.mode === 'moveX') { const p = dwx * drag.axisX[0] + dwy * drag.axisX[1]; dwx = drag.axisX[0] * p; dwy = drag.axisX[1] * p; }
  else if (drag.mode === 'moveY') { const p = dwx * drag.axisY[0] + dwy * drag.axisY[1]; dwx = drag.axisY[0] * p; dwy = drag.axisY[1] * p; }
  const [dlx, dly] = worldDeltaToParentLocal(drag.parentMatrix, dwx, dwy);
  const nx = roundNum(drag.startTransform.pos[0] + dlx, 2), ny = roundNum(drag.startTransform.pos[1] + dly, 2);
  drag.finalDoc = withNodeTransform(drag.startDoc, drag.target, { ...drag.startTransform, pos: [nx, ny, drag.startTransform.pos[2]] });
  mutateSkeleton(() => drag!.finalDoc!, false); ui.setDragHint(`(${nx}, ${ny})`);
  return true;
}

export function onSkeletonPointerUp(e: ViewportPointerEvent): boolean {
  if (!drag) return false;
  if (e.originalEvent.currentTarget.hasPointerCapture(e.originalEvent.pointerId)) e.originalEvent.currentTarget.releasePointerCapture(e.originalEvent.pointerId);
  const finished = drag; drag = null;
  const ui = useSkeletonStore.getState(); ui.setDragHint(null); ui.setCreateDraft(null);
  const store = useEditorStore.getState();
  if (store.activeKind !== 'skel' || store.activeAssetPath !== finished.assetPath) return true;

  if (finished.mode === 'create') {
    const [lx0, ly0] = worldPointToParentLocal(finished.parentMatrix, finished.startWorld[0], finished.startWorld[1]);
    const [lx1, ly1] = worldPointToParentLocal(finished.parentMatrix, e.worldX, e.worldY);
    const screenDist = Math.hypot(e.worldX - finished.startWorld[0], e.worldY - finished.startWorld[1]) * (lastView?.zoom ?? 1);
    const localDist = Math.hypot(lx1 - lx0, ly1 - ly0), dragged = screenDist >= 4 && localDist >= 1;
    addBoneNode(finished.createParent, { pos: [roundNum(lx0, 2), roundNum(ly0, 2), 0], rot: quatFromEuler(0, 0, dragged ? Math.atan2(ly1 - ly0, lx1 - lx0) : 0), scale: [1, 1, 1] }, dragged ? roundNum(localDist, 2) : 16);
    return true;
  }
  // Commit one clean Undo snapshot spanning startDoc -> finalDoc on release.
  if (finished.moved && finished.finalDoc) {
    store.updateDocument(() => finished.startDoc, { recordUndo: false });
    store.updateDocument(() => finished.finalDoc!, { recordUndo: true });
  }
  return true;
}

export function onSkeletonPointerCancel(e: ViewportPointerEvent): boolean {
  if (!drag) return false;
  if (e.originalEvent.currentTarget.hasPointerCapture(e.originalEvent.pointerId)) e.originalEvent.currentTarget.releasePointerCapture(e.originalEvent.pointerId);
  cancelSkeletonDrag(true);
  return true;
}
