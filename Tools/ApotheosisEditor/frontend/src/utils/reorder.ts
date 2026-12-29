export interface ReorderArrayResult<T> {
  next: T[];
  finalIdx: number;
  indexMap: number[];
}

/** Build a bijective index mapping `indexMap[oldIdx] = newIdx` for moving `fromIdx` to `finalIdx`. */
export function buildMoveIndexMap(length: number, fromIdx: number, finalIdx: number): number[] {
  const indexMap = new Array<number>(length);
  for (let i = 0; i < length; i++) {
    if (i === fromIdx) {
      indexMap[i] = finalIdx;
    } else if (finalIdx > fromIdx) {
      indexMap[i] = i > fromIdx && i <= finalIdx ? i - 1 : i;
    } else {
      indexMap[i] = i >= finalIdx && i < fromIdx ? i + 1 : i;
    }
  }
  return indexMap;
}

/**
 * Reorder an item from `fromIdx` to gap `insertSlot` (0..list.length) in the original array.
 * Returns `null` when invalid or no-op (`insertSlot === fromIdx || insertSlot === fromIdx + 1`).
 */
export function reorderArray<T>(list: readonly T[], fromIdx: number, insertSlot: number): ReorderArrayResult<T> | null {
  const len = list.length;
  if (len <= 1 || !Number.isInteger(fromIdx) || !Number.isInteger(insertSlot)) return null;
  if (fromIdx < 0 || fromIdx >= len || insertSlot < 0 || insertSlot > len) return null;
  if (insertSlot === fromIdx || insertSlot === fromIdx + 1) return null;

  const finalIdx = insertSlot > fromIdx ? insertSlot - 1 : insertSlot;
  const next = list.slice();
  const [moved] = next.splice(fromIdx, 1);
  next.splice(finalIdx, 0, moved);
  return { next, finalIdx, indexMap: buildMoveIndexMap(len, fromIdx, finalIdx) };
}

/**
 * Convert a visual insertion slot (0..visibleRawIndices.length) among visible unpinned rows
 * into the corresponding raw array insertion slot in the full list.
 * Returns `null` for visual no-op slots adjacent to `fromRawIdx`.
 */
export function resolveVisibleReorderSlot(
  visibleRawIndices: readonly number[],
  fromRawIdx: number,
  visualInsertSlot: number,
): number | null {
  const visLen = visibleRawIndices.length;
  if (visLen <= 1 || !Number.isInteger(visualInsertSlot) || visualInsertSlot < 0 || visualInsertSlot > visLen) return null;
  const fromVisIdx = visibleRawIndices.indexOf(fromRawIdx);
  if (fromVisIdx < 0) return null;
  if (visualInsertSlot === fromVisIdx || visualInsertSlot === fromVisIdx + 1) return null;
  if (visualInsertSlot < fromVisIdx) return visibleRawIndices[visualInsertSlot];
  return visibleRawIndices[visualInsertSlot - 1] + 1;
}

/** Atomically remap all keys of a plain record without collisions when indices swap. */
export function remapRecordKeys<T>(record: Record<string, T>, mapKey: (key: string) => string): Record<string, T> {
  const entries = Object.entries(record);
  if (entries.length === 0) return record;
  let changed = false;
  const next: Record<string, T> = {};
  for (const [k, v] of entries) {
    const nk = mapKey(k);
    if (nk !== k) changed = true;
    next[nk] = v;
  }
  return changed ? next : record;
}

/**
 * Detect whether `next` is a non-trivial pure permutation of `prev` by unique key identity.
 * Returns bijective `indexMap[oldIdx] = newIdx`, or `null` if unchanged or not a pure permutation.
 */
export function computeKeyPermutation<T, K>(
  prev: readonly T[],
  next: readonly T[],
  getKey: (item: T) => K,
): number[] | null {
  const len = prev.length;
  if (len <= 1 || next.length !== len) return null;

  const nextIdxByKey = new Map<K, number>();
  for (let i = 0; i < len; i++) {
    const key = getKey(next[i]);
    if (nextIdxByKey.has(key)) return null;
    nextIdxByKey.set(key, i);
  }

  const indexMap = new Array<number>(len);
  const seen = new Set<number>();
  let changed = false;
  for (let oldIdx = 0; oldIdx < len; oldIdx++) {
    const newIdx = nextIdxByKey.get(getKey(prev[oldIdx]));
    if (newIdx === undefined || seen.has(newIdx)) return null;
    seen.add(newIdx);
    indexMap[oldIdx] = newIdx;
    if (newIdx !== oldIdx) changed = true;
  }
  return changed ? indexMap : null;
}

/**
 * Detect whether `next` is a non-trivial pure permutation of `prev` by strict object reference (`===`).
 * Returns bijective `indexMap[oldIdx] = newIdx`, or `null` if unchanged or not a pure permutation.
 */
export function computeReferencePermutation<T>(prev: readonly T[], next: readonly T[]): number[] | null {
  return computeKeyPermutation(prev, next, (item) => item);
}
