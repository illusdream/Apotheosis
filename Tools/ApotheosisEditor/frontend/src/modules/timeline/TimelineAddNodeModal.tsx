import { useEffect, useMemo, useRef, useState } from 'react';
import { ActionIcon, Portal, TextInput } from '@mantine/core';
import { Search, X } from 'lucide-react';
import { useEditorStore } from '../../store/editorStore';
import type { TimelineData, TimelinePolymorphicNodeSchema } from '../../types/assets';
import { insertPolymorphicNode, useTimelineStore } from './timelineStore';
import { filterCompatibleNodes, getTrackAtScope } from './timelineTypes';

interface TimelineAddNodeModalProps {
  owner: 'sequencer' | 'detail';
}

const POPUP_WIDTH = 264;
const POPUP_MAX_HEIGHT = 300;

function computePopupPosition(anchor?: { x: number; y: number } | null): { left: number; top: number } {
  const vw = typeof window !== 'undefined' ? window.innerWidth : 1280;
  const vh = typeof window !== 'undefined' ? window.innerHeight : 720;
  if (!anchor) {
    return {
      left: Math.max(8, Math.round((vw - POPUP_WIDTH) / 2)),
      top: Math.max(8, Math.round((vh - POPUP_MAX_HEIGHT) / 3)),
    };
  }
  const left = Math.max(8, Math.min(vw - POPUP_WIDTH - 8, Math.round(anchor.x)));
  const top = Math.max(8, Math.min(vh - POPUP_MAX_HEIGHT - 8, Math.round(anchor.y)));
  return { left, top };
}

export function TimelineAddNodeModal({ owner }: TimelineAddNodeModalProps) {
  const pending = useTimelineStore((s) => s.pendingNodeCreate);
  const setPending = useTimelineStore((s) => s.setPendingNodeCreate);
  const document = useEditorStore((s) => s.document);
  const activeKind = useEditorStore((s) => s.activeKind);
  const schema = useEditorStore((s) => s.timelineSchema.snapshot?.schema ?? null);

  const [query, setQuery] = useState('');
  const [activeIndex, setActiveIndex] = useState(0);
  const inputRef = useRef<HTMLInputElement | null>(null);
  const itemRefs = useRef<Array<HTMLButtonElement | null>>([]);
  const opened = pending !== null && pending.source === owner;

  const doc = activeKind === 'timeline' && document ? (document as TimelineData) : null;
  const input = pending && doc && pending.scope !== 'global' ? (doc.inputs?.[pending.scope] ?? null) : null;
  const track = pending && doc ? (getTrackAtScope(doc, pending.scope, pending.trackIdx) ?? null) : null;

  const compatibleDefs = useMemo(() => {
    if (!pending || !schema) return [];
    const defs = pending.kind === 'event' ? schema.events : schema.windows;
    return filterCompatibleNodes(defs, pending.scope, input?.type, track?.target);
  }, [pending, schema, input?.type, track?.target]);

  const visibleDefs = useMemo(() => {
    const q = query.trim().toLowerCase();
    if (!q) return compatibleDefs;
    return compatibleDefs.filter((d) => (
      d.typeName.toLowerCase().includes(q) || d.typeId.toLowerCase().includes(q)
    ));
  }, [compatibleDefs, query]);

  useEffect(() => {
    if (!opened) return;
    setQuery('');
    setActiveIndex(0);
    const frame = requestAnimationFrame(() => inputRef.current?.focus());
    return () => cancelAnimationFrame(frame);
  }, [opened]);

  useEffect(() => {
    setActiveIndex((prev) => (visibleDefs.length === 0 ? 0 : Math.min(prev, visibleDefs.length - 1)));
  }, [visibleDefs.length]);

  useEffect(() => {
    if (!opened) return;
    itemRefs.current[activeIndex]?.scrollIntoView({ block: 'nearest' });
  }, [opened, activeIndex]);

  useEffect(() => {
    if (!opened) return;
    const onGlobalKeyDown = (e: KeyboardEvent) => {
      if (e.key === 'Escape') {
        e.preventDefault();
        e.stopPropagation();
        setPending(null);
      }
    };
    window.addEventListener('keydown', onGlobalKeyDown, true);
    return () => window.removeEventListener('keydown', onGlobalKeyDown, true);
  }, [opened, setPending]);

  if (!opened || !pending) return null;

  const pos = computePopupPosition(pending.anchor);
  const placeholder = pending.kind === 'window' ? '搜索窗口...' : '搜索事件...';

  const commitDef = (def: TimelinePolymorphicNodeSchema | undefined) => {
    if (!def) return;
    insertPolymorphicNode(pending.kind, pending.scope, pending.trackIdx, pending.time, def);
    setPending(null);
  };

  return (
    <Portal>
      <div
        className="tl-picker-backdrop"
        onMouseDown={() => setPending(null)}
        onContextMenu={(e) => { e.preventDefault(); setPending(null); }}
      >
        <div
          role="dialog"
          aria-modal="true"
          aria-label={pending.kind === 'window' ? '新建窗口' : '新建事件'}
          className="tl-picker-popup"
          style={{ left: pos.left, top: pos.top, width: POPUP_WIDTH }}
          onMouseDown={(e) => e.stopPropagation()}
          onClick={(e) => e.stopPropagation()}
          onContextMenu={(e) => e.preventDefault()}
        >
          <div className="tl-picker-search">
            <TextInput
              ref={inputRef}
              size="xs"
              placeholder={placeholder}
              value={query}
              onChange={(e) => {
                setQuery(e.currentTarget.value);
                setActiveIndex(0);
              }}
              onKeyDown={(e) => {
                if (e.nativeEvent.isComposing || e.keyCode === 229) return;
                if (e.key === 'ArrowDown') {
                  e.preventDefault();
                  if (visibleDefs.length > 0) setActiveIndex((i) => (i + 1) % visibleDefs.length);
                } else if (e.key === 'ArrowUp') {
                  e.preventDefault();
                  if (visibleDefs.length > 0) setActiveIndex((i) => (i - 1 + visibleDefs.length) % visibleDefs.length);
                } else if (e.key === 'Enter') {
                  e.preventDefault();
                  commitDef(visibleDefs[activeIndex]);
                } else if (e.key === 'Escape') {
                  e.preventDefault();
                  setPending(null);
                }
              }}
              leftSection={<Search size={12} color="var(--text-dim)" />}
              leftSectionWidth={26}
              rightSection={query ? (
                <ActionIcon variant="subtle" color="gray" w={18} h={18} onClick={() => setQuery('')} aria-label="清除搜索">
                  <X size={11} />
                </ActionIcon>
              ) : null}
              rightSectionWidth={22}
            />
          </div>

          <div className="tl-picker-list" role="listbox">
            {visibleDefs.length === 0 ? (
              <div className="tl-picker-empty">
                {compatibleDefs.length === 0 ? '无可用节点' : '无匹配结果'}
              </div>
            ) : (
              visibleDefs.map((def, idx) => (
                <button
                  key={def.typeId}
                  ref={(el) => { itemRefs.current[idx] = el; }}
                  type="button"
                  role="option"
                  aria-selected={idx === activeIndex}
                  className={`tl-picker-row${idx === activeIndex ? ' active' : ''}`}
                  onMouseEnter={() => setActiveIndex(idx)}
                  onClick={() => commitDef(def)}
                >
                  <span className="tl-picker-row-name">{def.typeName}</span>
                </button>
              ))
            )}
          </div>
        </div>
      </div>
    </Portal>
  );
}
