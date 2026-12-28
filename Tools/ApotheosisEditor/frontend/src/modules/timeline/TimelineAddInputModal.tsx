import { useEffect, useMemo, useRef, useState } from 'react';
import { ActionIcon, Portal, TextInput } from '@mantine/core';
import { Search, X } from 'lucide-react';
import type { TimelineInputSchema } from '../../types/assets';
import { buildInputInheritanceTree, flattenInputInheritanceTree } from './timelineTypes';

interface TimelineAddInputModalProps {
  opened: boolean;
  anchor?: { x: number; y: number } | null;
  inputs: readonly TimelineInputSchema[];
  onClose: () => void;
  onSelect: (inputSchema: TimelineInputSchema) => void;
}

const POPUP_WIDTH = 280;
const POPUP_MAX_HEIGHT = 320;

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

export function TimelineAddInputModal({ opened, anchor, inputs, onClose, onSelect }: TimelineAddInputModalProps) {
  const [query, setQuery] = useState('');
  const [activeIndex, setActiveIndex] = useState(0);
  const inputRef = useRef<HTMLInputElement | null>(null);
  const itemRefs = useRef<Array<HTMLButtonElement | null>>([]);

  const flatTree = useMemo(
    () => flattenInputInheritanceTree(buildInputInheritanceTree(inputs)),
    [inputs],
  );

  const visibleRows = useMemo(() => {
    const q = query.trim().toLowerCase();
    if (!q) return flatTree;
    return flatTree
      .filter(({ input }) => input.typeId.toLowerCase().includes(q))
      .map(({ input }) => ({ input, depth: 0 }));
  }, [flatTree, query]);

  useEffect(() => {
    if (!opened) return;
    setQuery('');
    setActiveIndex(0);
    const frame = requestAnimationFrame(() => inputRef.current?.focus());
    return () => cancelAnimationFrame(frame);
  }, [opened]);

  useEffect(() => {
    setActiveIndex((prev) => (visibleRows.length === 0 ? 0 : Math.min(prev, visibleRows.length - 1)));
  }, [visibleRows.length]);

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
        onClose();
      }
    };
    window.addEventListener('keydown', onGlobalKeyDown, true);
    return () => window.removeEventListener('keydown', onGlobalKeyDown, true);
  }, [opened, onClose]);

  if (!opened) return null;

  const pos = computePopupPosition(anchor);

  const commitSelection = (idx: number) => {
    const row = visibleRows[idx];
    if (!row) return;
    onSelect(row.input);
    onClose();
  };

  return (
    <Portal>
      <div
        className="tl-picker-backdrop"
        onMouseDown={onClose}
        onContextMenu={(e) => { e.preventDefault(); onClose(); }}
      >
        <div
          role="dialog"
          aria-modal="true"
          aria-label="添加 Input"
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
              placeholder="搜索 Input..."
              value={query}
              onChange={(e) => {
                setQuery(e.currentTarget.value);
                setActiveIndex(0);
              }}
              onKeyDown={(e) => {
                if (e.nativeEvent.isComposing || e.keyCode === 229) return;
                if (e.key === 'ArrowDown') {
                  e.preventDefault();
                  if (visibleRows.length > 0) setActiveIndex((i) => (i + 1) % visibleRows.length);
                } else if (e.key === 'ArrowUp') {
                  e.preventDefault();
                  if (visibleRows.length > 0) setActiveIndex((i) => (i - 1 + visibleRows.length) % visibleRows.length);
                } else if (e.key === 'Enter') {
                  e.preventDefault();
                  commitSelection(activeIndex);
                } else if (e.key === 'Escape') {
                  e.preventDefault();
                  onClose();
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
            {visibleRows.length === 0 ? (
              <div className="tl-picker-empty">
                {inputs.length === 0 ? '无可用 Input' : '无匹配结果'}
              </div>
            ) : (
              visibleRows.map(({ input, depth }, idx) => (
                <button
                  key={input.typeId}
                  ref={(el) => { itemRefs.current[idx] = el; }}
                  type="button"
                  role="option"
                  aria-selected={idx === activeIndex}
                  className={`tl-picker-row${idx === activeIndex ? ' active' : ''}`}
                  style={{ paddingLeft: 10 + depth * 16 }}
                  onMouseEnter={() => setActiveIndex(idx)}
                  onClick={() => commitSelection(idx)}
                >
                  <span className="tl-picker-row-name">
                    {depth > 0 ? '└ ' : ''}{input.typeId}
                  </span>
                </button>
              ))
            )}
          </div>
        </div>
      </div>
    </Portal>
  );
}
