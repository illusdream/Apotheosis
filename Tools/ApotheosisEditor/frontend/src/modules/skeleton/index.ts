import type { EditorModuleContribution } from '../registry';
import { SkeletonDetailPanel } from './SkeletonDetailPanel';
import { SkeletonTreePanel } from './SkeletonTreePanel';
import { SkeletonViewportToolbar } from './SkeletonViewportToolbar';
import {
  onSkeletonPointerCancel, onSkeletonPointerDown, onSkeletonPointerMove, onSkeletonPointerUp, renderSkeletonOverlay,
} from './skeletonViewport';

export { computeSkeletonWorldPose } from './skeletonMath';
export type { BoneWorldPose, Mat4, SkeletonWorldPose, SocketWorldPose } from './skeletonMath';
export { useSkeletonStore } from './skeletonStore';
export type { CoordSpace, SkeletonNodeKind, SkeletonNodeRef, SkeletonToolMode } from './skeletonStore';

export const skeletonModule: EditorModuleContribution = {
  id: 'skeleton',
  handles: ['skel'],
  ViewportToolbar: SkeletonViewportToolbar,
  renderViewportOverlay: renderSkeletonOverlay,
  onViewportPointerDown: onSkeletonPointerDown,
  onViewportPointerMove: onSkeletonPointerMove,
  onViewportPointerUp: onSkeletonPointerUp,
  onViewportPointerCancel: onSkeletonPointerCancel,
  OutlinePanel: SkeletonTreePanel,
  DetailPanel: SkeletonDetailPanel,
};
