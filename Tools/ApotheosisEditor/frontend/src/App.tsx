import { createContext, useCallback, useContext, useEffect, useRef, useState } from 'react';
import { ActionIcon, Group, Menu, ScrollArea, Stack, Text, Tooltip } from '@mantine/core';
import {
  DockviewDefaultTab, DockviewReact, type DockviewApi, type DockviewReadyEvent,
  type DockviewTheme, type IDockviewHeaderActionsProps, type IDockviewPanelHeaderProps, type IDockviewPanelProps,
} from 'dockview';
import { ChevronDown, ChevronUp, X } from 'lucide-react';
import 'dockview/dist/styles/dockview.css';
import { AssetTreePanel } from './components/AssetTreePanel';
import { DocumentTabBar } from './components/DocumentTabBar';
import { LiveLinkPanel } from './components/LiveLinkPanel';
import {
  getPanelTitle, getWorkspaceLayoutKey, TopBar, WORKSPACE_PANELS, type WorkspaceLayoutKey,
} from './components/TopBar';
import { ViewportCanvas } from './components/ViewportCanvas';
import { useEditorModules } from './modules/registry';
import { useEditorStore, type EditorPanelId } from './store/editorStore';
import type { AnimationClipData, SkeletonData, TimelineData } from './types/assets';

const LAYOUT_STORAGE_PREFIX = 'apotheosis.v2.layout.';
const COLLAPSED_H = 29;
const DEFAULT_EXPANDED_VIEWPORT_H = 340;
const savedHeights = new WeakMap<IDockviewHeaderActionsProps['group'], number>();
const TabContextMenuCtx = createContext<((e: React.MouseEvent, panelId: string) => void) | null>(null);
const ViewportManualCollapseCtx = createContext<((collapsed: boolean) => void) | null>(null);

function layoutStorageKey(kind: WorkspaceLayoutKey): string {
  return `${LAYOUT_STORAGE_PREFIX}${kind}`;
}

const APOTHEOSIS_THEME: DockviewTheme = {
  name: 'apotheosis',
  className: 'dockview-theme-apotheosis',
};

function allowViewportGroupCollapse(group: IDockviewHeaderActionsProps['group']): void {
  // Dockview defaults group minimumHeight to 100px; relax it to 29px so viewport truly collapses to its title bar.
  group.api.setConstraints({ minimumHeight: COLLAPSED_H });
}

function toggleGroupCollapse(group: IDockviewHeaderActionsProps['group']): boolean {
  allowViewportGroupCollapse(group);
  const h = group.api.height;
  if (h <= COLLAPSED_H + 8) { group.api.setSize({ height: savedHeights.get(group) ?? DEFAULT_EXPANDED_VIEWPORT_H }); return false; }
  savedHeights.set(group, h);
  group.api.setSize({ height: COLLAPSED_H });
  return true;
}

function collapseViewportGroup(api: DockviewApi, hostHeight?: number): void {
  const vp = api.getPanel('viewport');
  const tl = api.getPanel('timeline');
  if (!vp || !tl || vp.group === tl.group) return;
  allowViewportGroupCollapse(vp.group);
  const h = vp.group.api.height;
  if (h > COLLAPSED_H + 8) {
    savedHeights.set(vp.group, h);
  } else if (!savedHeights.has(vp.group)) {
    const totalH = Math.max(400, api.height || hostHeight || 720);
    savedHeights.set(vp.group, Math.max(220, Math.min(380, Math.round(totalH * 0.36))));
  }
  vp.group.api.setSize({ height: COLLAPSED_H });
}

function expandViewportGroupIfCollapsed(api: DockviewApi, hostHeight?: number): void {
  const vp = api.getPanel('viewport');
  if (!vp) return;
  const totalH = api.height || hostHeight || 0;
  const h = vp.group.api.height;
  if (totalH > 120 && h > 0 && h <= COLLAPSED_H + 8) {
    const restoreH = savedHeights.get(vp.group) ?? Math.max(240, Math.min(420, Math.round(totalH * 0.56)));
    vp.group.api.setSize({ height: restoreH });
  }
}

function CustomTab(props: IDockviewPanelHeaderProps) {
  const openTabMenu = useContext(TabContextMenuCtx);
  const onViewportManualCollapse = useContext(ViewportManualCollapseCtx);
  return (
    <DockviewDefaultTab
      {...props}
      hideClose
      onDoubleClick={props.api.id === 'viewport'
        ? () => {
          const nextCollapsed = toggleGroupCollapse(props.api.group);
          onViewportManualCollapse?.(nextCollapsed);
        }
        : undefined}
      onContextMenu={(e) => {
        e.preventDefault();
        e.stopPropagation();
        openTabMenu?.(e, props.api.id);
      }}
    />
  );
}

function RightHeaderActions(props: IDockviewHeaderActionsProps) {
  const onViewportManualCollapse = useContext(ViewportManualCollapseCtx);
  const isViewport = props.activePanel?.id === 'viewport';
  const [collapsed, setCollapsed] = useState(() => props.group.api.height > 0 && props.group.api.height <= COLLAPSED_H + 8);
  useEffect(() => {
    if (isViewport) allowViewportGroupCollapse(props.group);
    const syncHeight = (h: number) => {
      if (h > 0) setCollapsed(h <= COLLAPSED_H + 8);
    };
    syncHeight(props.group.api.height);
    const disposable = props.group.api.onDidDimensionsChange(({ height }) => syncHeight(height));
    return () => disposable.dispose();
  }, [props.group, isViewport]);
  if (!isViewport) return null;
  return (
    <Group h="100%" pr={4} gap={2} align="center">
      <Tooltip label={collapsed ? '展开视口' : '折叠收起视口'}>
        <ActionIcon
          variant="subtle"
          color="gray"
          w={20}
          h={20}
          onClick={() => {
            const nextCollapsed = toggleGroupCollapse(props.group);
            setCollapsed(nextCollapsed);
            onViewportManualCollapse?.(nextCollapsed);
          }}
          aria-label={collapsed ? '展开视口' : '折叠收起视口'}
        >
          {collapsed ? <ChevronDown size={13} /> : <ChevronUp size={13} />}
        </ActionIcon>
      </Tooltip>
    </Group>
  );
}

function OutlineSlotPanel() {
  const activeKind = useEditorStore((s) => s.activeKind);
  const document = useEditorStore((s) => s.document);
  const ModPanel = useEditorModules(activeKind).find((m) => m.OutlinePanel)?.OutlinePanel;
  if (ModPanel) return <ModPanel />;
  if (activeKind === 'skel' && document) {
    const skel = document as SkeletonData;
    return (
      <div className="panel">
        <ScrollArea style={{ flex: 1, minHeight: 0 }}>
          <Stack gap={6} p={10}>
            <Group justify="space-between"><Text size="xs" c="dimmed">骨架名</Text><Text size="xs" ff="monospace" fw={500}>{skel.Name}</Text></Group>
            <Group justify="space-between"><Text size="xs" c="dimmed">骨骼数</Text><Text size="xs" ff="monospace" fw={500}>{skel.Bones?.length ?? 0}</Text></Group>
            <Group justify="space-between"><Text size="xs" c="dimmed">挂点数</Text><Text size="xs" ff="monospace" fw={500}>{skel.Sockets?.length ?? 0}</Text></Group>
            <Text size="xs" c="dimmed" mt={4}>骨骼层级模块注册后将自动注入此面板</Text>
          </Stack>
        </ScrollArea>
      </div>
    );
  }
  return (
    <div className="panel">
      <div className="panel-empty">
        <Text size="xs" fw={500} c="dimmed">大纲 / 骨骼层级</Text>
        <Text size="xs" style={{ color: 'var(--text-dim)' }}>打开 .skel 或加载编辑模块后显示层级</Text>
      </div>
    </div>
  );
}

function TimelineSlotPanel() {
  const activeKind = useEditorStore((s) => s.activeKind);
  const document = useEditorStore((s) => s.document);
  const ModPanel = useEditorModules(activeKind).find((m) => m.TimelinePanel)?.TimelinePanel;
  if (ModPanel) return <ModPanel />;
  if (activeKind === 'anim' && document) {
    const anim = document as AnimationClipData;
    return (
      <div className="panel">
        <div className="panel-empty">
          <Text size="xs" fw={500} c="dimmed">动画轨道：{anim.name || '未命名'}（{anim.tracks?.length ?? 0} 轨道 · {anim.duration}s）</Text>
          <Text size="xs" style={{ color: 'var(--text-dim)' }}>DopeSheet / 曲线模块注册后将自动注入此处</Text>
        </div>
      </div>
    );
  }
  if (activeKind === 'timeline' && document) {
    const tl = document as TimelineData;
    return (
      <div className="panel">
        <div className="panel-empty">
          <Text size="xs" fw={500} c="dimmed">时间轴：{tl.name || '未命名'}（{tl.inputs?.length ?? 0} 输入 · {tl.tracks?.length ?? 0} 全局轨 · {tl.duration ?? 0}s）</Text>
          <Text size="xs" style={{ color: 'var(--text-dim)' }}>时间轴轨道模块注册后将自动注入此处</Text>
        </div>
      </div>
    );
  }
  return (
    <div className="panel">
      <div className="panel-empty">
        <Text size="xs" fw={500} c="dimmed">时间轴 / 轨道工作区</Text>
        <Text size="xs" style={{ color: 'var(--text-dim)' }}>打开 .anim 或 .timeline 后显示关键帧与片段轨道</Text>
      </div>
    </div>
  );
}

function DetailSlotPanel() {
  const activeKind = useEditorStore((s) => s.activeKind);
  const activeAssetPath = useEditorStore((s) => s.activeAssetPath);
  const document = useEditorStore((s) => s.document);
  const ModPanel = useEditorModules(activeKind).find((m) => m.DetailPanel)?.DetailPanel;
  if (ModPanel) return <ModPanel />;
  if (!document || !activeKind) {
    return (
      <div className="panel">
        <div className="panel-empty">
          <Text size="xs" fw={500} c="dimmed">Detail 属性</Text>
          <Text size="xs" style={{ color: 'var(--text-dim)' }}>选中资产、骨骼或关键帧后在此编辑属性</Text>
        </div>
      </div>
    );
  }
  return (
    <div className="panel">
      <ScrollArea style={{ flex: 1, minHeight: 0 }}>
        <Stack gap={6} p={10}>
          <Group justify="space-between" wrap="nowrap"><Text size="xs" c="dimmed">路径</Text><Text size="xs" ff="monospace" fw={500} truncate>{activeAssetPath}</Text></Group>
          <Group justify="space-between"><Text size="xs" c="dimmed">类型</Text><Text size="xs" ff="monospace" fw={500}>.{activeKind}</Text></Group>
          {'version' in document && document.version != null && (
            <Group justify="space-between"><Text size="xs" c="dimmed">版本</Text><Text size="xs" ff="monospace" fw={500}>{document.version}</Text></Group>
          )}
        </Stack>
      </ScrollArea>
    </div>
  );
}

const PANEL_COMPONENTS: Record<string, React.FunctionComponent<IDockviewPanelProps>> = {
  assets: () => <AssetTreePanel />,
  outline: () => <OutlineSlotPanel />,
  viewport: () => <ViewportCanvas />,
  timeline: () => <TimelineSlotPanel />,
  detail: () => <DetailSlotPanel />,
  livelink: () => <LiveLinkPanel />,
};

function computeTimelineHeight(api: DockviewApi, layoutKey: WorkspaceLayoutKey, hostHeight?: number): number {
  const totalH = Math.max(400, api.height || hostHeight || 720);
  const ratio = layoutKey === 'timeline' ? 0.64 : 0.42;
  return Math.round(totalH * ratio);
}

function addPanelToDefaultPosition(api: DockviewApi, id: string, layoutKey: WorkspaceLayoutKey, hostHeight?: number): void {
  const existing = api.getPanel(id);
  if (existing) { existing.api.setActive(); return; }
  const title = getPanelTitle(layoutKey, id);
  const get = (pid: string) => api.getPanel(pid);
  let panel;
  if (id === 'assets') {
    const outline = get('outline');
    panel = outline
      ? api.addPanel({ id, component: id, title, position: { referencePanel: outline, direction: 'within' } })
      : api.addPanel({ id, component: id, title, position: { direction: 'left' }, initialWidth: 250 });
  } else if (id === 'outline') {
    const assets = get('assets');
    panel = assets
      ? api.addPanel({ id, component: id, title, position: { referencePanel: assets, direction: 'within' } })
      : api.addPanel({ id, component: id, title, position: { direction: 'left' }, initialWidth: 250 });
  } else if (id === 'detail') {
    const livelink = get('livelink');
    panel = livelink
      ? api.addPanel({ id, component: id, title, position: { referencePanel: livelink, direction: 'within' } })
      : api.addPanel({ id, component: id, title, position: { direction: 'right' }, initialWidth: 310 });
  } else if (id === 'livelink') {
    const detail = get('detail');
    panel = detail
      ? api.addPanel({ id, component: id, title, position: { referencePanel: detail, direction: 'within' } })
      : api.addPanel({ id, component: id, title, position: { direction: 'right' }, initialWidth: 310 });
  } else if (id === 'timeline') {
    const timelineH = computeTimelineHeight(api, layoutKey, hostHeight);
    const viewport = get('viewport');
    panel = viewport
      ? api.addPanel({ id, component: id, title, position: { referencePanel: viewport, direction: 'below' }, initialHeight: timelineH })
      : api.addPanel({ id, component: id, title, position: { direction: 'below' }, initialHeight: timelineH });
    panel.group.api.setSize({ height: timelineH });
  } else if (id === 'viewport') {
    const timeline = get('timeline');
    if (timeline) {
      panel = api.addPanel({ id, component: id, title, minimumHeight: COLLAPSED_H, position: { referencePanel: timeline, direction: 'above' } });
    } else {
      const leftRef = get('assets') ?? get('outline');
      const rightRef = get('detail') ?? get('livelink');
      if (leftRef) panel = api.addPanel({ id, component: id, title, minimumHeight: COLLAPSED_H, position: { referencePanel: leftRef, direction: 'right' } });
      else if (rightRef) panel = api.addPanel({ id, component: id, title, minimumHeight: COLLAPSED_H, position: { referencePanel: rightRef, direction: 'left' } });
      else panel = api.addPanel({ id, component: id, title, minimumHeight: COLLAPSED_H });
    }
    allowViewportGroupCollapse(panel.group);
  } else {
    panel = api.addPanel({ id, component: id, title });
  }
  panel.api.setActive();
}

function buildDefaultLayout(api: DockviewApi, layoutKey: WorkspaceLayoutKey, hostHeight?: number): void {
  api.clear();
  const title = (id: EditorPanelId) => getPanelTitle(layoutKey, id);

  if (layoutKey === 'empty') {
    const emptyVp = api.addPanel({ id: 'viewport', component: 'viewport', title: title('viewport'), minimumHeight: COLLAPSED_H });
    allowViewportGroupCollapse(emptyVp.group);
    api.addPanel({ id: 'assets', component: 'assets', title: title('assets'), position: { direction: 'left' }, initialWidth: 250 });
    api.addPanel({ id: 'livelink', component: 'livelink', title: title('livelink'), position: { direction: 'right' }, initialWidth: 310 });
    return;
  }

  const viewport = api.addPanel({ id: 'viewport', component: 'viewport', title: title('viewport'), minimumHeight: COLLAPSED_H });
  allowViewportGroupCollapse(viewport.group);

  // Skeleton layout gives Viewport 100% center height; anim docks ~42% bottom tracks; timeline collapses empty Viewport to 29px title bar
  if (layoutKey === 'anim' || layoutKey === 'timeline') {
    const totalH = Math.max(400, api.height || hostHeight || 720);
    const timelineH = layoutKey === 'timeline'
      ? Math.max(200, totalH - COLLAPSED_H)
      : computeTimelineHeight(api, layoutKey, hostHeight);
    const timeline = api.addPanel({
      id: 'timeline', component: 'timeline', title: title('timeline'),
      position: { referencePanel: viewport, direction: 'below' }, initialHeight: timelineH,
    });
    timeline.group.api.setSize({ height: timelineH });
    if (layoutKey === 'timeline') {
      allowViewportGroupCollapse(viewport.group);
      savedHeights.set(viewport.group, Math.max(220, Math.min(380, Math.round(totalH * 0.36))));
      viewport.group.api.setSize({ height: COLLAPSED_H });
    }
  }

  const hasOutline = WORKSPACE_PANELS[layoutKey].some((p) => p.id === 'outline');
  if (hasOutline) {
    const outline = api.addPanel({ id: 'outline', component: 'outline', title: title('outline'), position: { direction: 'left' }, initialWidth: 250 });
    api.addPanel({ id: 'assets', component: 'assets', title: title('assets'), position: { referencePanel: outline, direction: 'within' } });
    outline.api.setActive();
  } else {
    const assets = api.addPanel({ id: 'assets', component: 'assets', title: title('assets'), position: { direction: 'left' }, initialWidth: 250 });
    assets.api.setActive();
  }

  const detail = api.addPanel({ id: 'detail', component: 'detail', title: title('detail'), position: { direction: 'right' }, initialWidth: 310 });
  api.addPanel({ id: 'livelink', component: 'livelink', title: title('livelink'), position: { referencePanel: detail, direction: 'within' } });
  detail.api.setActive();
}

export function App() {
  const apiRef = useRef<DockviewApi | null>(null);
  const hostRef = useRef<HTMLElement | null>(null);
  const currentLayoutKeyRef = useRef<WorkspaceLayoutKey>('empty');
  const isSwitchingLayoutRef = useRef(false);
  // Tracks whether the user manually expanded the Viewport in .timeline mode during this session.
  const timelineViewportUserExpandedRef = useRef(false);
  const lastTimelineViewportHeightRef = useRef<number | null>(null);
  const activeKind = useEditorStore((s) => s.activeKind);
  const initRpc = useEditorStore((s) => s.initRpc);
  const setLayoutHandlers = useEditorStore((s) => s.setLayoutHandlers);
  const setOpenPanelIds = useEditorStore((s) => s.setOpenPanelIds);
  const [tabCtx, setTabCtx] = useState<{ x: number; y: number; panelId: string } | null>(null);

  const openTabMenu = useCallback((e: React.MouseEvent, panelId: string) => {
    setTabCtx({ x: Math.max(1, e.clientX), y: Math.max(1, e.clientY), panelId });
  }, []);

  const snapshotTimelineViewportHeight = useCallback((api: DockviewApi, layoutKey: WorkspaceLayoutKey) => {
    if (layoutKey !== 'timeline') {
      lastTimelineViewportHeightRef.current = null;
      return;
    }
    const vp = api.getPanel('viewport');
    const tl = api.getPanel('timeline');
    lastTimelineViewportHeightRef.current = vp && tl && vp.group !== tl.group && vp.group.api.height > 0
      ? vp.group.api.height
      : null;
  }, []);

  const handleViewportManualCollapse = useCallback((collapsed: boolean) => {
    if (currentLayoutKeyRef.current === 'timeline') {
      timelineViewportUserExpandedRef.current = !collapsed;
      const api = apiRef.current;
      if (api) snapshotTimelineViewportHeight(api, 'timeline');
    }
  }, [snapshotTimelineViewportHeight]);

  const syncViewportCollapseForKey = useCallback((api: DockviewApi, layoutKey: WorkspaceLayoutKey, hostHeight?: number) => {
    const vp = api.getPanel('viewport');
    if (vp) allowViewportGroupCollapse(vp.group);
    if (layoutKey === 'timeline') {
      if (!timelineViewportUserExpandedRef.current) collapseViewportGroup(api, hostHeight);
    } else if (layoutKey === 'anim' || layoutKey === 'skel') {
      expandViewportGroupIfCollapsed(api, hostHeight);
    }
    snapshotTimelineViewportHeight(api, layoutKey);
  }, [snapshotTimelineViewportHeight]);

  const syncPanelTitles = useCallback((api: DockviewApi, layoutKey: WorkspaceLayoutKey) => {
    for (const panel of api.panels) {
      const title = getPanelTitle(layoutKey, panel.id);
      if (panel.title !== title) panel.api.setTitle(title);
    }
  }, []);

  const applyLayoutForKey = useCallback((api: DockviewApi, layoutKey: WorkspaceLayoutKey) => {
    const allowedIds = new Set<string>(WORKSPACE_PANELS[layoutKey].map((p) => p.id));
    const el = hostRef.current;
    isSwitchingLayoutRef.current = true;
    try {
      if (el && el.clientWidth > 0 && el.clientHeight > 0) api.layout(el.clientWidth, el.clientHeight);
      const saved = window.localStorage.getItem(layoutStorageKey(layoutKey));
      let restored = false;
      if (saved) {
        try {
          api.fromJSON(JSON.parse(saved));
          let prunedOutline = false;
          for (const panel of [...api.panels]) {
            if (!allowedIds.has(panel.id)) {
              if (panel.id === 'outline') prunedOutline = true;
              panel.api.close();
            }
          }
          if (prunedOutline && allowedIds.has('assets') && !api.getPanel('assets')) {
            addPanelToDefaultPosition(api, 'assets', layoutKey, el?.clientHeight);
          }
          syncPanelTitles(api, layoutKey);
          restored = api.panels.length > 0;
        } catch {
          restored = false;
        }
      }
      if (!restored) buildDefaultLayout(api, layoutKey, el?.clientHeight);
      const vp = api.getPanel('viewport');
      if (vp) allowViewportGroupCollapse(vp.group);
      if (el && el.clientWidth > 0 && el.clientHeight > 0) api.layout(el.clientWidth, el.clientHeight);
      syncViewportCollapseForKey(api, layoutKey, el?.clientHeight);
    } finally {
      isSwitchingLayoutRef.current = false;
    }
    setOpenPanelIds(api.panels.map((p) => p.id));
  }, [setOpenPanelIds, syncPanelTitles, syncViewportCollapseForKey]);

  useEffect(() => { initRpc(); }, [initRpc]);

  useEffect(() => {
    const api = apiRef.current;
    if (!api) return;
    const nextKey = getWorkspaceLayoutKey(activeKind);
    const prevKey = currentLayoutKeyRef.current;
    if (nextKey === prevKey) {
      syncPanelTitles(api, nextKey);
      return;
    }
    if (api.panels.length > 0) {
      try { window.localStorage.setItem(layoutStorageKey(prevKey), JSON.stringify(api.toJSON())); } catch { /* ignore */ }
    }
    currentLayoutKeyRef.current = nextKey;
    applyLayoutForKey(api, nextKey);
  }, [activeKind, applyLayoutForKey, syncPanelTitles]);

  useEffect(() => {
    const onKeyDown = (e: KeyboardEvent) => {
      if (e.isComposing || e.keyCode === 229 || e.defaultPrevented) return;
      if (!(e.ctrlKey || e.metaKey) || e.altKey) return;
      const inInput = e.target instanceof HTMLInputElement || e.target instanceof HTMLTextAreaElement || (e.target instanceof HTMLElement && e.target.isContentEditable);
      const inModal = Boolean(window.document.querySelector('[role="dialog"][aria-modal="true"]'));
      const inMenu = e.target instanceof Element && Boolean(e.target.closest('[role="menu"], [role="menuitem"]'));
      const store = useEditorStore.getState();

      // Use physical e.code so shortcuts keep working regardless of active IME or keyboard layout.
      if (e.code === 'KeyS' && !e.shiftKey) {
        e.preventDefault();
        void store.saveAsset();
      } else if (e.code === 'KeyZ' && !e.shiftKey && !inInput && !inModal && !inMenu) {
        e.preventDefault();
        store.undo();
      } else if ((e.code === 'KeyY' || (e.code === 'KeyZ' && e.shiftKey)) && !inInput && !inModal && !inMenu) {
        e.preventDefault();
        store.redo();
      } else if (e.code === 'KeyW' && !e.shiftKey && store.activeAssetPath) {
        e.preventDefault();
        store.closeTab(store.activeAssetPath);
      } else if ((e.code === 'Tab' || e.key === 'Tab') && e.ctrlKey) {
        e.preventDefault();
        const { openTabs, activeAssetPath } = store;
        if (openTabs.length > 1) {
          const curIdx = openTabs.findIndex((t) => t.path === activeAssetPath);
          const step = e.shiftKey ? -1 : 1;
          const nextIdx = curIdx < 0 ? 0 : (curIdx + step + openTabs.length) % openTabs.length;
          store.switchTab(openTabs[nextIdx].path);
        }
      }
    };
    window.addEventListener('keydown', onKeyDown);
    return () => window.removeEventListener('keydown', onKeyDown);
  }, []);

  const handleReady = useCallback((event: DockviewReadyEvent) => {
    const api = event.api;
    apiRef.current = api;
    const initialKey = getWorkspaceLayoutKey(useEditorStore.getState().activeKind);
    currentLayoutKeyRef.current = initialKey;
    applyLayoutForKey(api, initialKey);

    // Ensure layout matches settled container size after initial CSS/font pass
    requestAnimationFrame(() => {
      const el = hostRef.current;
      isSwitchingLayoutRef.current = true;
      try {
        if (el && el.clientWidth > 0 && el.clientHeight > 0) api.layout(el.clientWidth, el.clientHeight);
        syncViewportCollapseForKey(api, currentLayoutKeyRef.current, el?.clientHeight);
      } finally {
        isSwitchingLayoutRef.current = false;
      }
    });

    const syncPanels = () => {
      if (isSwitchingLayoutRef.current) return;
      setOpenPanelIds(api.panels.map((p) => p.id));
    };
    api.onDidAddPanel(syncPanels);
    api.onDidRemovePanel(syncPanels);
    api.onDidLayoutChange(() => {
      if (isSwitchingLayoutRef.current) return;
      setOpenPanelIds(api.panels.map((p) => p.id));
      if (currentLayoutKeyRef.current === 'timeline') {
        const vp = api.getPanel('viewport');
        const tl = api.getPanel('timeline');
        if (vp && tl && vp.group !== tl.group && vp.group.api.height > 0) {
          const prevH = lastTimelineViewportHeightRef.current;
          const curH = vp.group.api.height;
          lastTimelineViewportHeightRef.current = curH;
          // Only treat as manual expand/collapse when viewport height actually crosses the collapse threshold.
          if (prevH !== null && Math.abs(curH - prevH) > 2) {
            const wasCollapsed = prevH <= COLLAPSED_H + 8;
            const isCollapsed = curH <= COLLAPSED_H + 8;
            if (wasCollapsed && !isCollapsed) timelineViewportUserExpandedRef.current = true;
            else if (!wasCollapsed && isCollapsed) timelineViewportUserExpandedRef.current = false;
          }
        }
      }
      if (api.panels.length > 0) {
        try { window.localStorage.setItem(layoutStorageKey(currentLayoutKeyRef.current), JSON.stringify(api.toJSON())); } catch { /* ignore */ }
      }
    });
    setLayoutHandlers({
      focusPanel: (id) => {
        const key = currentLayoutKeyRef.current;
        if (!WORKSPACE_PANELS[key].some((p) => p.id === id)) return;
        addPanelToDefaultPosition(api, id, key, hostRef.current?.clientHeight);
        if (id === 'viewport' && key === 'timeline') {
          timelineViewportUserExpandedRef.current = true;
          expandViewportGroupIfCollapsed(api, hostRef.current?.clientHeight);
          snapshotTimelineViewportHeight(api, 'timeline');
        }
      },
      togglePanel: (id) => {
        const key = currentLayoutKeyRef.current;
        if (!WORKSPACE_PANELS[key].some((p) => p.id === id)) return;
        const existing = api.getPanel(id);
        if (existing) existing.api.close();
        else {
          addPanelToDefaultPosition(api, id, key, hostRef.current?.clientHeight);
          if (id === 'viewport' && key === 'timeline') {
            timelineViewportUserExpandedRef.current = true;
            expandViewportGroupIfCollapsed(api, hostRef.current?.clientHeight);
            snapshotTimelineViewportHeight(api, 'timeline');
          }
        }
      },
      closePanel: (id) => { api.getPanel(id)?.api.close(); },
      resetLayout: () => {
        const key = currentLayoutKeyRef.current;
        if (key === 'timeline') timelineViewportUserExpandedRef.current = false;
        window.localStorage.removeItem(layoutStorageKey(key));
        isSwitchingLayoutRef.current = true;
        try {
          const el = hostRef.current;
          if (el && el.clientWidth > 0 && el.clientHeight > 0) api.layout(el.clientWidth, el.clientHeight);
          buildDefaultLayout(api, key, el?.clientHeight);
          syncViewportCollapseForKey(api, key, el?.clientHeight);
        } finally {
          isSwitchingLayoutRef.current = false;
        }
        setOpenPanelIds(api.panels.map((p) => p.id));
        try { window.localStorage.setItem(layoutStorageKey(key), JSON.stringify(api.toJSON())); } catch { /* ignore */ }
      },
    });
  }, [applyLayoutForKey, setLayoutHandlers, setOpenPanelIds, snapshotTimelineViewportHeight, syncViewportCollapseForKey]);

  return (
    <div className="app-shell">
      <TopBar />
      <DocumentTabBar />
      <main ref={hostRef} className="workspace-host">
        <ViewportManualCollapseCtx.Provider value={handleViewportManualCollapse}>
          <TabContextMenuCtx.Provider value={openTabMenu}>
            <DockviewReact
              theme={APOTHEOSIS_THEME}
              components={PANEL_COMPONENTS}
              defaultTabComponent={CustomTab}
              rightHeaderActionsComponent={RightHeaderActions}
              onReady={handleReady}
            />
          </TabContextMenuCtx.Provider>
        </ViewportManualCollapseCtx.Provider>
      </main>
      <Menu
        opened={tabCtx !== null}
        onChange={(open) => { if (!open) setTabCtx(null); }}
        position="bottom-start"
        offset={0}
        floatingStrategy="fixed"
        width={148}
        middlewares={{ flip: true, shift: { crossAxis: true, padding: 8 } }}
      >
        <Menu.Target>
          <div style={{ position: 'fixed', left: tabCtx?.x ?? -9999, top: tabCtx?.y ?? -9999, width: 0, height: 0, pointerEvents: 'none' }} />
        </Menu.Target>
        <Menu.Dropdown>
          <Menu.Item
            leftSection={<X size={13} />}
            onClick={() => {
              if (tabCtx) apiRef.current?.getPanel(tabCtx.panelId)?.api.close();
              setTabCtx(null);
            }}
          >
            关闭面板
          </Menu.Item>
        </Menu.Dropdown>
      </Menu>
    </div>
  );
}
