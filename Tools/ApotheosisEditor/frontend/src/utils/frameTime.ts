import type {
  AnimationClipData, AnimationTrackData, KeyframeData, TimelineAnimationClipData,
  TimelineData, TimelineEventNodeData, TimelineInputData, TimelineTrackData, TimelineWindowNodeData,
} from '../types/assets';

export const EDITOR_FPS = 60;
export const FRAME_SEC = 1 / EDITOR_FPS;
export const FRAME_SNAP_OPTIONS = [1, 2, 5, 10, 15, 30] as const;

export function frameToSec(frame: number): number {
  const f = Number.isFinite(frame) ? Math.max(0, Math.round(frame)) : 0;
  if (f === 0) return 0;
  // Multiples of 3 frames divide 60 cleanly in <= 2 decimal places (0.05s increments) and match C# float bit-for-bit.
  if (f % 3 === 0) return Number((f / EDITOR_FPS).toFixed(2));
  const target = Math.fround(f / EDITOR_FPS);
  for (const prec of [7, 8, 9] as const) {
    const candidate = Number(target.toPrecision(prec));
    if (Math.fround(candidate) === target) return candidate;
  }
  return target;
}

export function secToFrame(sec: number): number {
  return !Number.isFinite(sec) || sec <= 0 ? 0 : Math.round(sec * EDITOR_FPS);
}

export function secToSignedFrame(sec: number): number {
  if (!Number.isFinite(sec) || sec === 0) return 0;
  const f = Math.round(sec * EDITOR_FPS);
  return f === 0 ? 0 : f;
}

export function signedFrameToSec(frame: number): number {
  if (!Number.isFinite(frame)) return 0;
  const f = Math.round(frame);
  if (f === 0) return 0;
  return f < 0 ? -frameToSec(-f) : frameToSec(f);
}

export function snapFrame(frame: number, stepFrames = 1, minFrame = 0, maxFrame?: number): number {
  const step = Number.isFinite(stepFrames) && stepFrames >= 1 ? Math.round(stepFrames) : 1;
  const minF = Number.isFinite(minFrame) ? Math.max(0, Math.round(minFrame)) : 0;
  const raw = Number.isFinite(frame) ? frame : minF;
  let snapped = Math.round(raw / step) * step;
  if (snapped < minF) snapped = minF;
  if (maxFrame !== undefined && Number.isFinite(maxFrame)) {
    const maxF = Math.max(minF, Math.round(maxFrame));
    if (snapped > maxF) snapped = maxF;
  }
  return snapped;
}

export function secToSnappedSec(sec: number, stepFrames = 1, minFrame = 0, maxFrame?: number): number {
  const rawFrame = Number.isFinite(sec) ? sec * EDITOR_FPS : minFrame;
  return frameToSec(snapFrame(rawFrame, stepFrames, minFrame, maxFrame));
}

export function formatFrame(frame: number): string {
  const f = Number.isFinite(frame) ? Math.round(frame) : 0;
  return `${f === 0 ? 0 : f}f`;
}

export function formatSecShort(sec: number): string {
  const s = Number.isFinite(sec) && Math.abs(sec) >= 1e-9 ? sec : 0;
  return `${s.toFixed(2)}s`;
}

export function formatFrameWithSec(frame: number): string {
  const f = Number.isFinite(frame) ? Math.round(frame) : 0;
  const clean = f === 0 ? 0 : f;
  return `${clean}f (${formatSecShort(signedFrameToSec(clean))})`;
}

function quantizeOptionalAutoDuration(raw: number | undefined): number | undefined {
  if (raw === undefined || raw === 0) return raw;
  if (typeof raw !== 'number' || !Number.isFinite(raw) || raw < 0) return 0;
  return frameToSec(Math.max(1, secToFrame(raw)));
}

function quantizeAnimationTrack(track: AnimationTrackData): AnimationTrackData {
  const rawKeys = track.curve?.keys;
  if (!rawKeys || rawKeys.length === 0) return track;

  // Fast path: if keys are already strictly ascending by integer frame and every key.t matches frameToSec(f), reuse reference.
  let clean = true;
  let prevFrame = -1;
  for (let i = 0; i < rawKeys.length; i++) {
    const k = rawKeys[i];
    const f = secToFrame(k.t);
    if (f <= prevFrame || !Object.is(k.t, frameToSec(f))) {
      clean = false;
      break;
    }
    prevFrame = f;
  }
  if (clean) return track;

  const indexed = rawKeys.map((key, origIdx) => ({
    frame: secToFrame(key.t),
    origIdx,
    key,
  }));
  indexed.sort((a, b) => (a.frame - b.frame) || (a.origIdx - b.origIdx));

  // Deduplicate same-frame conflicts preserving order and keeping the later key without touching value or tangents.
  const dedupedFrames: number[] = [];
  const keys: KeyframeData[] = [];
  for (const item of indexed) {
    const nextT = frameToSec(item.frame);
    const quantizedKey: KeyframeData = Object.is(item.key.t, nextT) ? item.key : { ...item.key, t: nextT };
    const lastIdx = dedupedFrames.length - 1;
    if (lastIdx >= 0 && dedupedFrames[lastIdx] === item.frame) {
      keys[lastIdx] = quantizedKey;
    } else {
      dedupedFrames.push(item.frame);
      keys.push(quantizedKey);
    }
  }

  return {
    ...track,
    curve: {
      ...(track.curve ?? { preWrap: 'Clamp', postWrap: 'Clamp' }),
      keys,
    },
  };
}

export function quantizeAnimationClipTimes(doc: AnimationClipData): AnimationClipData {
  const nextDuration = quantizeOptionalAutoDuration(doc.duration);
  const durChanged = !Object.is(nextDuration, doc.duration);

  const rawTracks = doc.tracks;
  let nextTracks = rawTracks;
  let tracksChanged = false;
  if (rawTracks && rawTracks.length > 0) {
    for (let i = 0; i < rawTracks.length; i++) {
      const qTr = quantizeAnimationTrack(rawTracks[i]);
      if (qTr !== rawTracks[i]) {
        if (!tracksChanged) {
          nextTracks = rawTracks.slice();
          tracksChanged = true;
        }
        nextTracks[i] = qTr;
      }
    }
  }

  if (!durChanged && !tracksChanged) return doc;
  return {
    ...doc,
    ...(nextDuration !== undefined ? { duration: nextDuration } : {}),
    tracks: nextTracks ?? [],
  };
}

function quantizeTimelineAnimClip(clip: TimelineAnimationClipData): TimelineAnimationClipData {
  const nextStart = frameToSec(secToFrame(clip.start));
  const nextDur = quantizeOptionalAutoDuration(clip.duration) ?? 0;
  const nextClipIn = signedFrameToSec(secToSignedFrame(clip.clipIn));

  let nextEnv = clip.envelope;
  if (clip.envelope) {
    const nextEaseIn = frameToSec(secToFrame(clip.envelope.easeIn));
    const nextEaseOut = frameToSec(secToFrame(clip.envelope.easeOut));
    if (!Object.is(nextEaseIn, clip.envelope.easeIn) || !Object.is(nextEaseOut, clip.envelope.easeOut)) {
      nextEnv = { ...clip.envelope, easeIn: nextEaseIn, easeOut: nextEaseOut };
    }
  }

  if (
    Object.is(nextStart, clip.start)
    && Object.is(nextDur, clip.duration)
    && Object.is(nextClipIn, clip.clipIn)
    && nextEnv === clip.envelope
  ) {
    return clip;
  }

  return {
    ...clip,
    start: nextStart,
    duration: nextDur,
    clipIn: nextClipIn,
    envelope: nextEnv,
  };
}

function quantizeTimelineEvent(ev: TimelineEventNodeData): TimelineEventNodeData {
  const nextT = frameToSec(secToFrame(ev.t));
  return Object.is(nextT, ev.t) ? ev : { ...ev, t: nextT };
}

function quantizeTimelineWindow(win: TimelineWindowNodeData): TimelineWindowNodeData {
  const startF = secToFrame(win.start);
  const endF = Math.max(startF, secToFrame(win.end));
  const nextStart = frameToSec(startF);
  const nextEnd = frameToSec(endF);
  if (Object.is(nextStart, win.start) && Object.is(nextEnd, win.end)) return win;
  return { ...win, start: nextStart, end: nextEnd };
}

function mapWithSharing<T>(list: readonly T[] | undefined, fn: (item: T) => T): T[] | undefined {
  if (!list || list.length === 0) return list as T[] | undefined;
  let copy: T[] | null = null;
  for (let i = 0; i < list.length; i++) {
    const next = fn(list[i]);
    if (next !== list[i]) {
      if (!copy) copy = list.slice();
      copy[i] = next;
    }
  }
  return copy ?? (list as T[]);
}

function quantizeTimelineTrack(track: TimelineTrackData): TimelineTrackData {
  if (track.kind === 'animation') {
    const nextFadeIn = frameToSec(secToFrame(track.fadeIn));
    const nextFadeOut = frameToSec(secToFrame(track.fadeOut));
    const nextClips = mapWithSharing(track.clips, quantizeTimelineAnimClip);
    if (Object.is(nextFadeIn, track.fadeIn) && Object.is(nextFadeOut, track.fadeOut) && nextClips === track.clips) {
      return track;
    }
    return { ...track, fadeIn: nextFadeIn, fadeOut: nextFadeOut, clips: nextClips ?? [] };
  }
  if (track.kind === 'event') {
    const nextEvents = mapWithSharing(track.events, quantizeTimelineEvent);
    return nextEvents === track.events ? track : { ...track, events: nextEvents ?? [] };
  }
  const nextWindows = mapWithSharing(track.windows, quantizeTimelineWindow);
  return nextWindows === track.windows ? track : { ...track, windows: nextWindows ?? [] };
}

function quantizeTimelineInput(input: TimelineInputData): TimelineInputData {
  const nextTracks = mapWithSharing(input.tracks, quantizeTimelineTrack);
  return nextTracks === input.tracks ? input : { ...input, tracks: nextTracks ?? [] };
}

export function quantizeTimelineTimes(doc: TimelineData): TimelineData {
  const nextDuration = quantizeOptionalAutoDuration(doc.duration);
  const durChanged = !Object.is(nextDuration, doc.duration);
  const nextTracks = mapWithSharing(doc.tracks, quantizeTimelineTrack);
  const nextInputs = mapWithSharing(doc.inputs, quantizeTimelineInput);

  if (!durChanged && nextTracks === doc.tracks && nextInputs === doc.inputs) return doc;
  return {
    ...doc,
    ...(nextDuration !== undefined ? { duration: nextDuration } : {}),
    tracks: nextTracks ?? [],
    inputs: nextInputs ?? [],
  };
}
