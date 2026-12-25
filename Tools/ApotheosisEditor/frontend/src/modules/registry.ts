import type React from 'react';
import { useMemo, useSyncExternalStore } from 'react';
import type { AssetDocument, AssetKind } from '../types/assets';

export interface ViewportTransform {
  zoom: number; panX: number; panY: number; mirrorX: boolean; width: number; height: number;
  worldToScreen: (wx: number, wy: number) => [number, number];
  screenToWorld: (sx: number, sy: number) => [number, number];
}

export interface ViewportOverlayContext {
  ctx: CanvasRenderingContext2D; view: ViewportTransform; activeKind: AssetKind | null; document: AssetDocument | null;
}

export interface ViewportPointerEvent {
  worldX: number; worldY: number; screenX: number; screenY: number; button: number; buttons: number;
  shiftKey: boolean; ctrlKey: boolean; altKey: boolean; originalEvent: React.PointerEvent<HTMLCanvasElement>;
}

/** Extension slot registry allowing Wave 2 modules (skeleton/animation/timeline) to attach without touching App.tsx. */
export interface EditorModuleContribution {
  id: string;
  handles?: AssetKind[];
  ViewportToolbar?: React.ComponentType;
  renderViewportOverlay?: (context: ViewportOverlayContext) => void;
  onViewportPointerDown?: (e: ViewportPointerEvent) => boolean | void;
  onViewportPointerMove?: (e: ViewportPointerEvent) => boolean | void;
  onViewportPointerUp?: (e: ViewportPointerEvent) => boolean | void;
  onViewportPointerCancel?: (e: ViewportPointerEvent) => boolean | void;
  OutlinePanel?: React.ComponentType;
  TimelinePanel?: React.ComponentType;
  DetailPanel?: React.ComponentType;
}

const modules = new Map<string, EditorModuleContribution>();
const listeners = new Set<() => void>();
let snapshot: readonly EditorModuleContribution[] = [];

function emit(): void {
  snapshot = Array.from(modules.values());
  listeners.forEach((fn) => fn());
}

export function registerEditorModule(contribution: EditorModuleContribution): () => void {
  modules.set(contribution.id, contribution);
  emit();
  return () => unregisterEditorModule(contribution.id);
}

export function unregisterEditorModule(id: string): void {
  if (modules.delete(id)) emit();
}

function filterModules(all: readonly EditorModuleContribution[], kind?: AssetKind | null): readonly EditorModuleContribution[] {
  if (kind === undefined) return all;
  if (kind === null) return all.filter((m) => !m.handles);
  return all.filter((m) => !m.handles || m.handles.includes(kind));
}

export function getEditorModules(kind?: AssetKind | null): readonly EditorModuleContribution[] {
  return filterModules(snapshot, kind);
}

export function useEditorModules(kind?: AssetKind | null): readonly EditorModuleContribution[] {
  const all = useSyncExternalStore((cb) => { listeners.add(cb); return () => listeners.delete(cb); }, () => snapshot);
  return useMemo(() => filterModules(all, kind), [all, kind]);
}
