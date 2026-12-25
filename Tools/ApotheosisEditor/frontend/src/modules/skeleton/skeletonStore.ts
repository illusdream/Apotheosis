import { create } from 'zustand';
import { useEditorStore } from '../../store/editorStore';
import type { SkeletonBoneData, SkeletonData, SkeletonSocketData, Transform3D } from '../../types/assets';
import { createIdentityTransform, isDescendantBone, normalizeTransform, topoSortBones, uniqueName } from './skeletonMath';

export type SkeletonNodeKind = 'bone' | 'socket';
export interface SkeletonNodeRef { kind: SkeletonNodeKind; name: string; }
export type SkeletonToolMode = 'select' | 'move' | 'rotate' | 'create' | 'ik';
export type CoordSpace = 'local' | 'world';
export interface CreateBoneDraft { parentName: string | null; startX: number; startY: number; endX: number; endY: number; }

interface SkeletonUiState {
  selected: SkeletonNodeRef | null; hovered: SkeletonNodeRef | null;
  hiddenKeys: Record<string, boolean>; toolMode: SkeletonToolMode; coordSpace: CoordSpace;
  createDraft: CreateBoneDraft | null; dragHint: string | null; ikNotice: string | null;
  selectNode: (ref: SkeletonNodeRef | null) => void;
  setHovered: (ref: SkeletonNodeRef | null) => void;
  toggleHidden: (kind: SkeletonNodeKind, name: string) => void;
  setToolMode: (mode: SkeletonToolMode) => void;
  toggleCoordSpace: () => void;
  setCreateDraft: (draft: CreateBoneDraft | null) => void;
  setDragHint: (hint: string | null) => void;
  resetForAsset: () => void;
}

let repaintScheduled = false;
export function requestViewportRepaint(): void {
  if (repaintScheduled) return;
  repaintScheduled = true;
  requestAnimationFrame(() => { repaintScheduled = false; useEditorStore.getState().setViewport({}); });
}

export function nodeVisKey(kind: SkeletonNodeKind, name: string): string { return `${kind}:${name}`; }

export const useSkeletonStore = create<SkeletonUiState>((set) => ({
  selected: null, hovered: null, hiddenKeys: {}, toolMode: 'select', coordSpace: 'local',
  createDraft: null, dragHint: null, ikNotice: null,

  selectNode: (selected) => { set({ selected }); requestViewportRepaint(); },
  setHovered: (hovered) => set((s) => {
    if (s.hovered?.kind === hovered?.kind && s.hovered?.name === hovered?.name) return s;
    requestViewportRepaint();
    return { hovered };
  }),
  toggleHidden: (kind, name) => {
    const key = nodeVisKey(kind, name);
    set((s) => ({ hiddenKeys: { ...s.hiddenKeys, [key]: !s.hiddenKeys[key] } }));
    requestViewportRepaint();
  },
  setToolMode: (toolMode) => {
    set({ toolMode, createDraft: null, ikNotice: toolMode === 'ik' ? 'IK 交互后续专项调优' : null });
    if (toolMode === 'ik') useEditorStore.getState().setStatus('IK 交互后续专项调优');
    requestViewportRepaint();
  },
  toggleCoordSpace: () => { set((s) => ({ coordSpace: s.coordSpace === 'local' ? 'world' : 'local' })); requestViewportRepaint(); },
  setCreateDraft: (createDraft) => { set({ createDraft }); requestViewportRepaint(); },
  setDragHint: (dragHint) => { set({ dragHint }); requestViewportRepaint(); },
  resetForAsset: () => set({ selected: null, hovered: null, hiddenKeys: {}, createDraft: null, dragHint: null }),
}));

let trackedAssetPath: string | null = useEditorStore.getState().activeAssetPath;
useEditorStore.subscribe((state) => {
  if (state.activeAssetPath !== trackedAssetPath) {
    trackedAssetPath = state.activeAssetPath;
    useSkeletonStore.getState().resetForAsset();
  }
});

export function getActiveSkeleton(): SkeletonData | null {
  const { activeKind, document } = useEditorStore.getState();
  return activeKind === 'skel' && document ? (document as SkeletonData) : null;
}

export function mutateSkeleton(updater: (skel: SkeletonData) => SkeletonData, recordUndo = true): void {
  useEditorStore.getState().updateDocument<SkeletonData>((prev) => updater(prev), { recordUndo });
}

export function addBoneNode(parentName: string | null, rest?: Transform3D, length = 16): string | null {
  const skel = getActiveSkeleton();
  if (!skel) return null;
  const bones = skel.Bones ?? [];
  const validParent = parentName && bones.some((b) => b.Name === parentName) ? parentName : null;
  const name = uniqueName(validParent ? `${validParent}_Bone` : 'Bone', bones.map((b) => b.Name));
  const nextBone: SkeletonBoneData = { Name: name, Parent: validParent, Length: length, Rest: rest ? normalizeTransform(rest) : createIdentityTransform() };
  mutateSkeleton((prev) => ({ ...prev, Bones: topoSortBones([...(prev.Bones ?? []), nextBone]) }));
  useSkeletonStore.getState().selectNode({ kind: 'bone', name });
  return name;
}

export function addSocketNode(boneName: string | null): string | null {
  const skel = getActiveSkeleton();
  if (!skel?.Bones?.length) return null;
  const hostBone = boneName && skel.Bones.some((b) => b.Name === boneName) ? boneName : skel.Bones[0].Name;
  const name = uniqueName(`${hostBone}_Socket`, (skel.Sockets ?? []).map((s) => s.Name));
  const nextSocket: SkeletonSocketData = { Name: name, Bone: hostBone, Offset: createIdentityTransform() };
  mutateSkeleton((prev) => ({ ...prev, Sockets: [...(prev.Sockets ?? []), nextSocket] }));
  useSkeletonStore.getState().selectNode({ kind: 'socket', name });
  return name;
}

export function deleteSelectedNode(target: SkeletonNodeRef): void {
  const skel = getActiveSkeleton();
  if (!skel) return;
  if (target.kind === 'bone') {
    const doomed = (skel.Bones ?? []).find((b) => b.Name === target.name);
    if (!doomed) return;
    const promoted = doomed.Parent ?? null;
    mutateSkeleton((prev) => ({
      ...prev,
      Bones: topoSortBones((prev.Bones ?? []).filter((b) => b.Name !== target.name).map((b) => (b.Parent === target.name ? { ...b, Parent: promoted } : b))),
      Sockets: (prev.Sockets ?? []).filter((s) => s.Bone !== target.name),
    }));
  } else {
    mutateSkeleton((prev) => ({ ...prev, Sockets: (prev.Sockets ?? []).filter((s) => s.Name !== target.name) }));
  }
  const ui = useSkeletonStore.getState();
  if (ui.selected?.kind === target.kind && ui.selected.name === target.name) ui.selectNode(null);
}

export function renameSkeletonNode(target: SkeletonNodeRef, rawName: string): boolean {
  const nextName = rawName.trim();
  const skel = getActiveSkeleton();
  if (!skel || !nextName || nextName === target.name) return false;
  if (target.kind === 'bone') {
    if ((skel.Bones ?? []).some((b) => b.Name === nextName)) return false;
    mutateSkeleton((prev) => ({
      ...prev,
      Bones: (prev.Bones ?? []).map((b) => ({ ...b, Name: b.Name === target.name ? nextName : b.Name, Parent: b.Parent === target.name ? nextName : b.Parent })),
      Sockets: (prev.Sockets ?? []).map((s) => (s.Bone === target.name ? { ...s, Bone: nextName } : s)),
    }));
  } else {
    if ((skel.Sockets ?? []).some((s) => s.Name === nextName)) return false;
    mutateSkeleton((prev) => ({ ...prev, Sockets: (prev.Sockets ?? []).map((s) => (s.Name === target.name ? { ...s, Name: nextName } : s)) }));
  }
  const ui = useSkeletonStore.getState();
  const oldKey = nodeVisKey(target.kind, target.name), newKey = nodeVisKey(target.kind, nextName);
  if (ui.hiddenKeys[oldKey]) {
    const nextHidden = { ...ui.hiddenKeys, [newKey]: true };
    delete nextHidden[oldKey];
    useSkeletonStore.setState({ hiddenKeys: nextHidden });
  }
  if (ui.selected?.kind === target.kind && ui.selected.name === target.name) ui.selectNode({ kind: target.kind, name: nextName });
  return true;
}

export function reparentBoneNode(boneName: string, nextParent: string | null): boolean {
  const skel = getActiveSkeleton();
  if (!skel || (nextParent && isDescendantBone(skel.Bones ?? [], nextParent, boneName))) return false;
  mutateSkeleton((prev) => ({ ...prev, Bones: topoSortBones((prev.Bones ?? []).map((b) => (b.Name === boneName ? { ...b, Parent: nextParent } : b))) }));
  return true;
}
