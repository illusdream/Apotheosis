export type LiveLinkConnectionState = 'disconnected' | 'connecting' | 'connected' | 'error';

export interface LiveLinkHelloInfo { pipeName: string; inWorld: boolean; worldName: string; }
export interface LiveLinkTargetInfo {
  id: string; displayName: string; type: string; kind: 'builtin' | 'custom' | 'animation_runtime' | 'timeline_input' | (string & {});
}
export interface LiveLinkPropertySchema { id: string; valueType: string; canRead: boolean; canWrite: boolean; }
export interface LiveLinkTypeSchema { type: string; name: string; properties: LiveLinkPropertySchema[]; }
export interface LiveLinkWriteResult { target: string; applied: number; errors: string[]; }
export interface LiveLinkReadPropsResult { target: string; values: Record<string, unknown>; }

export interface LiveLinkPreviewState {
  mode: 'none' | 'anim' | 'timeline' | (string & {});
  target?: string | null;
  time: number;
  playing: boolean;
  speed: number;
  loopStart?: number | null;
  loopEnd?: number | null;
}

export interface LiveLinkStateSnapshot {
  state: LiveLinkConnectionState;
  hello: LiveLinkHelloInfo | null;
  schemas: LiveLinkTypeSchema[];
  targets: LiveLinkTargetInfo[];
  lastError: string | null;
  preview?: LiveLinkPreviewState | null;
}

export interface PreviewAnimParams {
  target: string; anim: string | Record<string, unknown>; time?: number; playing?: boolean;
  layer?: number; speed?: number; loopStart?: number | null; loopEnd?: number | null;
}

export interface PreviewTimelineParams {
  timeline: string | Record<string, unknown>; slots?: Record<string, string>;
  clips?: Record<string, string | Record<string, unknown>>;
  time?: number; playing?: boolean; speed?: number; loopStart?: number | null; loopEnd?: number | null;
}

export interface SetPreviewTimeParams {
  time: number; playing?: boolean; speed?: number; loopStart?: number | null; loopEnd?: number | null; clearLoopRange?: boolean; fireEvents?: boolean; fromTime?: number;
}

export function normalizeConnectionState(raw: unknown): LiveLinkConnectionState {
  const s = String(raw ?? 'disconnected').toLowerCase();
  if (s === 'connected' || s === 'connecting') return s;
  if (s === 'error' || s === 'faulted') return 'error';
  return 'disconnected';
}
