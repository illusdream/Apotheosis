import { registerEditorModule, type EditorModuleContribution } from '../registry';
import { TimelineDetailPanel } from './TimelineDetailPanel';
import { TimelineSequencerPanel } from './TimelineSequencerPanel';
import './timeline.css';

export const timelineModule: EditorModuleContribution = {
  id: 'timeline',
  handles: ['timeline'],
  TimelinePanel: TimelineSequencerPanel,
  DetailPanel: TimelineDetailPanel,
};

export const registerTimelineModule = (): (() => void) => registerEditorModule(timelineModule);
export { TimelineSequencerPanel, TimelineDetailPanel };
export { useTimelineStore } from './timelineStore';
export type { TimelineSelection } from './timelineTypes';
export default timelineModule;
