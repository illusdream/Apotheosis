import type { EditorModuleContribution } from '../registry';
import { AnimationDetailPanel } from './AnimationDetailPanel';
import { AnimationTimelinePanel } from './AnimationTimelinePanel';
import {
  AnimationViewportToolbar, onAnimationPointerCancel, onAnimationPointerDown, onAnimationPointerMove,
  onAnimationPointerUp, renderAnimationViewportOverlay,
} from './animationViewport';

export const animationModule: EditorModuleContribution = {
  id: 'animation',
  handles: ['anim'],
  ViewportToolbar: AnimationViewportToolbar,
  renderViewportOverlay: renderAnimationViewportOverlay,
  onViewportPointerDown: onAnimationPointerDown,
  onViewportPointerMove: onAnimationPointerMove,
  onViewportPointerUp: onAnimationPointerUp,
  onViewportPointerCancel: onAnimationPointerCancel,
  TimelinePanel: AnimationTimelinePanel,
  DetailPanel: AnimationDetailPanel,
};

export { useAnimationStore } from './animationStore';
