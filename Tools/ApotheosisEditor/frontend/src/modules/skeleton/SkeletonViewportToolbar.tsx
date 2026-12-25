import { useEffect, type ReactNode } from 'react';
import { ActionIcon, Divider, Tooltip } from '@mantine/core';
import { Bone, MousePointer2, Move, RotateCw, Target } from 'lucide-react';
import { deleteSelectedNode, useSkeletonStore, type SkeletonToolMode } from './skeletonStore';

export function SkeletonViewportToolbar() {
  const toolMode = useSkeletonStore((s) => s.toolMode);
  const coordSpace = useSkeletonStore((s) => s.coordSpace);
  const ikNotice = useSkeletonStore((s) => s.ikNotice);
  const setToolMode = useSkeletonStore((s) => s.setToolMode);
  const toggleCoordSpace = useSkeletonStore((s) => s.toggleCoordSpace);

  useEffect(() => {
    const onKeyDown = (e: KeyboardEvent) => {
      if (e.ctrlKey || e.metaKey || e.altKey) return;
      if (
        e.target instanceof HTMLInputElement
        || e.target instanceof HTMLTextAreaElement
        || e.target instanceof HTMLSelectElement
        || (e.target instanceof HTMLElement && e.target.isContentEditable)
      ) return;
      const k = e.key.toLowerCase();
      if (k === 'q') setToolMode('select');
      else if (k === 'w') setToolMode('move');
      else if (k === 'e') setToolMode('rotate');
      else if (k === 'n') setToolMode('create');
      else if (k === 'i') setToolMode('ik');
      else if (e.key === 'Delete') { const sel = useSkeletonStore.getState().selected; if (sel) deleteSelectedNode(sel); }
    };
    window.addEventListener('keydown', onKeyDown);
    return () => window.removeEventListener('keydown', onKeyDown);
  }, [setToolMode]);

  const toolBtn = (mode: SkeletonToolMode, label: string, icon: ReactNode) => {
    const active = toolMode === mode;
    return (
      <Tooltip label={label} position="right" offset={8}>
        <ActionIcon
          variant="subtle"
          w={26}
          h={26}
          className="viewport-tool-ai"
          data-active={active ? 'indigo' : undefined}
          onClick={() => setToolMode(mode)}
          aria-label={label}
        >
          {icon}
        </ActionIcon>
      </Tooltip>
    );
  };

  const coordLabel = coordSpace === 'local'
    ? '当前：局部坐标系 (Local)，点击切换世界坐标系 (World)'
    : '当前：世界坐标系 (World)，点击切换局部坐标系 (Local)';

  return (
    <div style={{ display: 'flex', alignItems: 'flex-start', gap: 6 }}>
      <div className="viewport-float-bar">
        {toolBtn('select', '选择 (Q)', <MousePointer2 size={14} />)}
        {toolBtn('move', '平移 (W)', <Move size={14} />)}
        {toolBtn('rotate', '旋转 (E)', <RotateCw size={14} />)}
        <Divider w={18} my={2} color="rgba(255, 255, 255, 0.16)" />
        {toolBtn('create', '新建 / 绘制骨骼 (N)', <Bone size={14} />)}
        {toolBtn('ik', 'IK 目标（IK 交互后续专项调优）(I)', <Target size={14} />)}
        <Divider w={18} my={2} color="rgba(255, 255, 255, 0.16)" />
        <Tooltip label={coordLabel} position="right" offset={8}>
          <ActionIcon
            variant="subtle"
            w={26}
            h={26}
            className="viewport-tool-ai input-mono"
            data-active={coordSpace === 'local' ? 'teal' : undefined}
            style={{ fontWeight: 700, fontSize: 11.5 }}
            onClick={toggleCoordSpace}
            aria-label={coordLabel}
          >
            {coordSpace === 'local' ? 'L' : 'W'}
          </ActionIcon>
        </Tooltip>
      </div>
      {ikNotice && <div className="viewport-float-notice">{ikNotice}</div>}
    </div>
  );
}
