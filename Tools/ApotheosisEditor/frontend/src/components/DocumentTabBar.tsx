import { useEffect, useRef, useState } from 'react';
import { Menu, Tooltip } from '@mantine/core';
import { X } from 'lucide-react';
import { tabHasUnsavedChanges, useEditorStore } from '../store/editorStore';
import { AssetKindIcon } from './AssetKindIcon';

function basenameOf(path: string): string {
  const idx = Math.max(path.lastIndexOf('/'), path.lastIndexOf('\\'));
  return idx >= 0 ? path.slice(idx + 1) : path;
}

export function DocumentTabBar() {
  const openTabs = useEditorStore((s) => s.openTabs);
  const linkedDocs = useEditorStore((s) => s.linkedDocs);
  const activeAssetPath = useEditorStore((s) => s.activeAssetPath);
  const switchTab = useEditorStore((s) => s.switchTab);
  const closeTab = useEditorStore((s) => s.closeTab);
  const closeOtherTabs = useEditorStore((s) => s.closeOtherTabs);

  const listRef = useRef<HTMLDivElement>(null);
  const activeTabRef = useRef<HTMLDivElement>(null);
  const [ctxMenu, setCtxMenu] = useState<{ x: number; y: number; path: string } | null>(null);

  useEffect(() => {
    activeTabRef.current?.scrollIntoView({ block: 'nearest', inline: 'nearest' });
  }, [activeAssetPath, openTabs.length]);

  const onWheel = (e: React.WheelEvent<HTMLDivElement>) => {
    const el = listRef.current;
    if (!el || el.scrollWidth <= el.clientWidth) return;
    if (Math.abs(e.deltaY) > Math.abs(e.deltaX)) {
      el.scrollLeft += e.deltaY;
    }
  };

  return (
    <nav className="doc-tabbar" aria-label="已打开文档标签栏">
      {openTabs.length === 0 ? (
        <div className="doc-tabbar-empty">
          从左侧资产树打开文件，或点击顶栏「新建」开始编辑
        </div>
      ) : (
        <div ref={listRef} className="doc-tabbar-scroll" onWheel={onWheel}>
          {openTabs.map((tab) => {
            const isActive = tab.path === activeAssetPath;
            const isDirty = tabHasUnsavedChanges({ openTabs, linkedDocs }, tab);
            const fileName = basenameOf(tab.path);
            return (
              <Tooltip key={tab.path} label={tab.path} openDelay={450}>
                <div
                  ref={isActive ? activeTabRef : undefined}
                  role="tab"
                  aria-selected={isActive}
                  className={`doc-tab${isActive ? ' active' : ''}${isDirty ? ' dirty' : ''}`}
                  onClick={() => switchTab(tab.path)}
                  onMouseDown={(e) => { if (e.button === 1) e.preventDefault(); }}
                  onAuxClick={(e) => {
                    if (e.button === 1) {
                      e.preventDefault();
                      closeTab(tab.path);
                    }
                  }}
                  onContextMenu={(e) => {
                    e.preventDefault();
                    e.stopPropagation();
                    setCtxMenu({ x: Math.max(1, e.clientX), y: Math.max(1, e.clientY), path: tab.path });
                  }}
                >
                  <AssetKindIcon kind={tab.kind} size={14} />
                  <span className="doc-tab-name">{fileName}</span>
                  {isDirty && <span className="doc-tab-dirty" title="有未保存更改" />}
                  <button
                    type="button"
                    className="doc-tab-close"
                    aria-label={`关闭 ${fileName}`}
                    title="关闭标签页 (Ctrl+W)"
                    onMouseDown={(e) => e.stopPropagation()}
                    onClick={(e) => {
                      e.stopPropagation();
                      closeTab(tab.path);
                    }}
                  >
                    <X size={12} />
                  </button>
                </div>
              </Tooltip>
            );
          })}
        </div>
      )}

      <Menu
        opened={ctxMenu !== null}
        onChange={(open) => { if (!open) setCtxMenu(null); }}
        position="bottom-start"
        offset={0}
        floatingStrategy="fixed"
        width={164}
        middlewares={{ flip: true, shift: { crossAxis: true, padding: 8 } }}
      >
        <Menu.Target>
          <div style={{ position: 'fixed', left: ctxMenu?.x ?? -9999, top: ctxMenu?.y ?? -9999, width: 0, height: 0, pointerEvents: 'none' }} />
        </Menu.Target>
        <Menu.Dropdown>
          <Menu.Item onClick={() => { if (ctxMenu) closeTab(ctxMenu.path); setCtxMenu(null); }}>
            关闭标签页
          </Menu.Item>
          <Menu.Item
            disabled={openTabs.length <= 1}
            onClick={() => { if (ctxMenu) closeOtherTabs(ctxMenu.path); setCtxMenu(null); }}
          >
            关闭其他标签页
          </Menu.Item>
        </Menu.Dropdown>
      </Menu>
    </nav>
  );
}
