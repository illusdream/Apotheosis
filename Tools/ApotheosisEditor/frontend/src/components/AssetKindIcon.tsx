import { Bone, File, Film, SlidersHorizontal } from 'lucide-react';
import type { AssetKind } from '../types/assets';

export interface AssetKindIconProps {
  kind?: AssetKind | null;
  size?: number;
}

export const ASSET_KIND_META: Record<AssetKind, { color: string; label: string }> = {
  skel: { color: '#3F51B5', label: '骨架 (.skel)' },
  anim: { color: '#009688', label: '动画 (.anim)' },
  timeline: { color: '#F57C00', label: '时间轴 (.timeline)' },
};

export function AssetKindIcon({ kind, size = 14 }: AssetKindIconProps) {
  const style = { flexShrink: 0 };
  if (kind === 'skel') return <Bone size={size} color={ASSET_KIND_META.skel.color} style={style} aria-label={ASSET_KIND_META.skel.label} />;
  if (kind === 'anim') return <Film size={size} color={ASSET_KIND_META.anim.color} style={style} aria-label={ASSET_KIND_META.anim.label} />;
  if (kind === 'timeline') return <SlidersHorizontal size={size} color={ASSET_KIND_META.timeline.color} style={style} aria-label={ASSET_KIND_META.timeline.label} />;
  return <File size={size} color="var(--text-dim)" style={style} />;
}
