import { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import { Menu, Text, Tooltip } from '@mantine/core';
import { Check, ChevronDown, Grid3X3, Maximize2, Monitor, Ruler, User } from 'lucide-react';
import { useEditorModules, type ViewportPointerEvent, type ViewportTransform } from '../modules/registry';
import { useEditorStore, type CameraPreset } from '../store/editorStore';

const TILE_PX = 16;
const MIN_ZOOM = 0.25;
const MAX_ZOOM = 16;
const ZOOM_PRESETS = [1, 2, 4, 5];
const SCALE_TILES = [0.25, 0.5, 1, 2, 5, 10, 20, 50, 100];

function computeGridStep(zoom: number): { minorPx: number; majorPx: number } {
  const ts = TILE_PX * zoom;
  if (ts >= 12) return { minorPx: TILE_PX, majorPx: TILE_PX * 10 };
  if (ts >= 3) return { minorPx: TILE_PX * 5, majorPx: TILE_PX * 20 };
  return { minorPx: TILE_PX * 10, majorPx: TILE_PX * 50 };
}

function computeScaleBar(zoom: number) {
  const { minorPx } = computeGridStep(zoom);
  const tiles = SCALE_TILES.find((t) => t * TILE_PX * zoom >= 64) ?? SCALE_TILES[SCALE_TILES.length - 1];
  return { barWidthPx: Math.round(tiles * TILE_PX * zoom), tiles, worldPx: tiles * TILE_PX, gridWorldPx: minorPx };
}

function fmt(v: number): string { return Number.isInteger(v) ? String(v) : v.toFixed(2).replace(/\.?0+$/, ''); }

function drawWorldRect(ctx: CanvasRenderingContext2D, view: ViewportTransform, w: number, h: number, stroke: string, fill: string | null, dash: number[], lw = 1) {
  const [x0, y0] = view.worldToScreen(-w / 2, -h / 2);
  const [x1, y1] = view.worldToScreen(w / 2, h / 2);
  const left = Math.min(x0, x1), top = Math.min(y0, y1), rw = Math.abs(x1 - x0), rh = Math.abs(y1 - y0);
  ctx.save();
  if (fill) { ctx.fillStyle = fill; ctx.fillRect(left, top, rw, rh); }
  ctx.strokeStyle = stroke; ctx.lineWidth = lw; ctx.setLineDash(dash);
  ctx.strokeRect(Math.round(left) + 0.5, Math.round(top) + 0.5, Math.round(rw), Math.round(rh));
  ctx.restore();
  return { left, top, rw, rh };
}

export function ViewportCanvas() {
  const viewport = useEditorStore((s) => s.viewport);
  const setViewport = useEditorStore((s) => s.setViewport);
  const activeKind = useEditorStore((s) => s.activeKind);
  const document = useEditorStore((s) => s.document);
  const modules = useEditorModules(activeKind);

  const wrapRef = useRef<HTMLDivElement>(null);
  const canvasRef = useRef<HTMLCanvasElement>(null);
  const [size, setSize] = useState({ width: 640, height: 360 });
  const [spaceHeld, setSpaceHeld] = useState(false);
  const dragRef = useRef({ panning: false, startX: 0, startY: 0, panX: 0, panY: 0 });

  useEffect(() => {
    const el = wrapRef.current;
    if (!el) return;
    const ro = new ResizeObserver((entries) => {
      const r = entries[0]?.contentRect;
      if (r) setSize({ width: Math.max(1, Math.floor(r.width)), height: Math.max(1, Math.floor(r.height)) });
    });
    ro.observe(el);
    return () => ro.disconnect();
  }, []);

  useEffect(() => {
    const onDown = (e: KeyboardEvent) => { if (e.code === 'Space' && !(e.target instanceof HTMLInputElement || e.target instanceof HTMLTextAreaElement)) setSpaceHeld(true); };
    const onUp = (e: KeyboardEvent) => { if (e.code === 'Space') setSpaceHeld(false); };
    const onBlur = () => { setSpaceHeld(false); dragRef.current.panning = false; };
    window.addEventListener('keydown', onDown); window.addEventListener('keyup', onUp); window.addEventListener('blur', onBlur);
    return () => { window.removeEventListener('keydown', onDown); window.removeEventListener('keyup', onUp); window.removeEventListener('blur', onBlur); };
  }, []);

  const view: ViewportTransform = useMemo(() => {
    const { zoom, panX, panY, mirrorX } = viewport;
    const cx = size.width * 0.5 + panX, cy = size.height * 0.5 + panY, sxSign = mirrorX ? -1 : 1;
    return {
      zoom, panX, panY, mirrorX, width: size.width, height: size.height,
      worldToScreen: (wx, wy) => [cx + wx * zoom * sxSign, cy + wy * zoom],
      screenToWorld: (sx, sy) => [((sx - cx) / zoom) * sxSign, (sy - cy) / zoom],
    };
  }, [viewport, size]);

  useEffect(() => {
    const canvas = canvasRef.current;
    if (!canvas) return;
    const dpr = window.devicePixelRatio || 1;
    canvas.width = Math.max(1, Math.floor(size.width * dpr));
    canvas.height = Math.max(1, Math.floor(size.height * dpr));
    const ctx = canvas.getContext('2d');
    if (!ctx) return;

    ctx.setTransform(dpr, 0, 0, dpr, 0, 0);
    ctx.fillStyle = '#2B2F36';
    ctx.fillRect(0, 0, size.width, size.height);
    const [ox, oy] = view.worldToScreen(0, 0);

    // 1. Terraria 16px = 1 Tile world grid + Red X / Green Y origin axes
    if (viewport.showGrid) {
      const { minorPx, majorPx } = computeGridStep(viewport.zoom);
      const [wx0, wy0] = view.screenToWorld(0, 0);
      const [wx1, wy1] = view.screenToWorld(size.width, size.height);
      const minX = Math.min(wx0, wx1), maxX = Math.max(wx0, wx1), minY = Math.min(wy0, wy1), maxY = Math.max(wy0, wy1);

      const drawGrid = (step: number, color: string) => {
        ctx.strokeStyle = color; ctx.lineWidth = 1; ctx.beginPath();
        for (let wx = Math.floor(minX / step) * step; wx <= maxX; wx += step) {
          const x = Math.round(view.worldToScreen(wx, 0)[0]) + 0.5;
          ctx.moveTo(x, 0); ctx.lineTo(x, size.height);
        }
        for (let wy = Math.floor(minY / step) * step; wy <= maxY; wy += step) {
          const y = Math.round(view.worldToScreen(0, wy)[1]) + 0.5;
          ctx.moveTo(0, y); ctx.lineTo(size.width, y);
        }
        ctx.stroke();
      };
      drawGrid(minorPx, 'rgba(255, 255, 255, 0.06)');
      drawGrid(majorPx, 'rgba(255, 255, 255, 0.14)');

      ctx.lineWidth = 1.25;
      ctx.strokeStyle = 'rgba(239, 83, 80, 0.8)'; ctx.beginPath(); ctx.moveTo(0, Math.round(oy) + 0.5); ctx.lineTo(size.width, Math.round(oy) + 0.5); ctx.stroke();
      ctx.strokeStyle = 'rgba(38, 166, 154, 0.85)'; ctx.beginPath(); ctx.moveTo(Math.round(ox) + 0.5, 0); ctx.lineTo(Math.round(ox) + 0.5, size.height); ctx.stroke();
      ctx.fillStyle = '#FFFFFF'; ctx.beginPath(); ctx.arc(ox, oy, 2.5, 0, Math.PI * 2); ctx.fill();
    }

    // 2. Player proportion silhouette (20x42 hitbox + 40x56 standing outline)
    if (viewport.showPlayerDummy) {
      const outer = drawWorldRect(ctx, view, 40, 56, 'rgba(148, 163, 184, 0.35)', 'rgba(148, 163, 184, 0.04)', [4, 4]);
      ctx.fillStyle = 'rgba(148, 163, 184, 0.11)';
      const parts: Array<[number, number, number, number]> = [[-7, -21, 14, 14], [-6, -7, 12, 16], [-6, 9, 5, 12], [1, 9, 5, 12]];
      for (const [wx, wy, ww, wh] of parts) {
        const [sx0, sy0] = view.worldToScreen(wx, wy), [sx1, sy1] = view.worldToScreen(wx + ww, wy + wh);
        ctx.fillRect(Math.min(sx0, sx1), Math.min(sy0, sy1), Math.abs(sx1 - sx0), Math.abs(sy1 - sy0));
      }
      drawWorldRect(ctx, view, 20, 42, 'rgba(56, 189, 248, 0.72)', 'rgba(56, 189, 248, 0.06)', [3, 3]);
      if (viewport.zoom >= 1.5) {
        ctx.fillStyle = 'rgba(148, 163, 184, 0.75)'; ctx.font = '10px Consolas, monospace';
        ctx.fillText('20×42 / 40×56', outer.left, outer.top - 4);
      }
    }

    // 3. Game camera safe frame (1920x1080 or 1280x720)
    if (viewport.showCameraFrame) {
      const [fw, fh] = viewport.cameraPreset === '1920x1080' ? [1920, 1080] : [1280, 720];
      const box = drawWorldRect(ctx, view, fw, fh, 'rgba(240, 160, 32, 0.72)', null, [8, 5], 1.25);
      drawWorldRect(ctx, view, fw * 0.9, fh * 0.9, 'rgba(240, 160, 32, 0.3)', null, [4, 4], 1);
      ctx.fillStyle = 'rgba(240, 160, 32, 0.85)'; ctx.font = '10.5px Consolas, monospace';
      ctx.fillText(`Camera ${viewport.cameraPreset}`, box.left + 6, box.top - 5);
    }

    // 4. Wave 2 module overlay hooks
    for (const mod of modules) {
      if (mod.renderViewportOverlay) { ctx.save(); mod.renderViewportOverlay({ ctx, view, activeKind, document }); ctx.restore(); }
    }
  }, [size, view, viewport, modules, activeKind, document]);

  const toPointerEvent = useCallback((e: React.PointerEvent<HTMLCanvasElement>): ViewportPointerEvent => {
    const r = e.currentTarget.getBoundingClientRect();
    const screenX = e.clientX - r.left, screenY = e.clientY - r.top;
    const [worldX, worldY] = view.screenToWorld(screenX, screenY);
    return { worldX, worldY, screenX, screenY, button: e.button, buttons: e.buttons, shiftKey: e.shiftKey, ctrlKey: e.ctrlKey, altKey: e.altKey, originalEvent: e };
  }, [view]);

  const onPointerDown = (e: React.PointerEvent<HTMLCanvasElement>) => {
    const shouldPan = e.button === 1 || (e.button === 0 && spaceHeld);
    if (!shouldPan) { const pe = toPointerEvent(e); for (const m of modules) if (m.onViewportPointerDown?.(pe)) return; }
    if (shouldPan) {
      e.preventDefault(); e.currentTarget.setPointerCapture(e.pointerId);
      dragRef.current = { panning: true, startX: e.clientX, startY: e.clientY, panX: viewport.panX, panY: viewport.panY };
    }
  };

  const onPointerMove = (e: React.PointerEvent<HTMLCanvasElement>) => {
    if (dragRef.current.panning) {
      setViewport({ panX: dragRef.current.panX + (e.clientX - dragRef.current.startX), panY: dragRef.current.panY + (e.clientY - dragRef.current.startY) });
      return;
    }
    const pe = toPointerEvent(e);
    for (const m of modules) if (m.onViewportPointerMove?.(pe)) return;
  };

  const onPointerUp = (e: React.PointerEvent<HTMLCanvasElement>) => {
    if (dragRef.current.panning) {
      dragRef.current.panning = false;
      if (e.currentTarget.hasPointerCapture(e.pointerId)) e.currentTarget.releasePointerCapture(e.pointerId);
      return;
    }
    const pe = toPointerEvent(e);
    for (const m of modules) if (m.onViewportPointerUp?.(pe)) return;
  };

  const onPointerCancelOrLostCapture = (e: React.PointerEvent<HTMLCanvasElement>) => {
    if (dragRef.current.panning) {
      dragRef.current.panning = false;
      if (e.currentTarget.hasPointerCapture(e.pointerId)) e.currentTarget.releasePointerCapture(e.pointerId);
    }
    const pe = toPointerEvent(e);
    for (const m of modules) if (m.onViewportPointerCancel?.(pe)) return;
  };

  const onWheel = (e: React.WheelEvent<HTMLCanvasElement>) => {
    e.preventDefault();
    const r = e.currentTarget.getBoundingClientRect();
    const sx = e.clientX - r.left, sy = e.clientY - r.top;
    const [wx, wy] = view.screenToWorld(sx, sy);
    const nextZoom = Math.max(MIN_ZOOM, Math.min(MAX_ZOOM, viewport.zoom * (e.deltaY < 0 ? 1.15 : 1 / 1.15)));
    const sxSign = viewport.mirrorX ? -1 : 1;
    setViewport({ zoom: nextZoom, panX: sx - size.width * 0.5 - wx * nextZoom * sxSign, panY: sy - size.height * 0.5 - wy * nextZoom });
  };

  const handleZoomSelect = (val: string) => {
    if (val === 'fit') {
      const [fw, fh] = viewport.cameraPreset === '1920x1080' ? [1920, 1080] : [1280, 720];
      const z = viewport.showCameraFrame
        ? Math.max(MIN_ZOOM, Math.min((size.width - 48) / fw, (size.height - 48) / fh))
        : Math.max(1, Math.min(6, Math.floor((size.height * 0.55) / 56)));
      setViewport({ zoom: z, panX: 0, panY: 0 });
    } else {
      const z = Number(val);
      if (Number.isFinite(z) && z > 0) setViewport({ zoom: z });
    }
  };

  const scaleInfo = computeScaleBar(viewport.zoom);
  const cycleCameraPreset = () => setViewport({ cameraPreset: (viewport.cameraPreset === '1920x1080' ? '1280x720' : '1920x1080') as CameraPreset });

  return (
    <div ref={wrapRef} className="viewport-wrap">
      <canvas
        ref={canvasRef} className="viewport-canvas"
        style={{ cursor: spaceHeld || dragRef.current.panning ? 'grab' : 'default' }}
        onPointerDown={onPointerDown} onPointerMove={onPointerMove} onPointerUp={onPointerUp}
        onPointerCancel={onPointerCancelOrLostCapture} onLostPointerCapture={onPointerCancelOrLostCapture} onWheel={onWheel}
      />

      <div className="viewport-top-bar">
        {modules.map((m) => (m.ViewportToolbar ? <m.ViewportToolbar key={m.id} /> : null))}
      </div>

      {/* Bottom-left compact dark translucent HUD capsule on #2B2F36 viewport */}
      <div className="viewport-hud-bl">
        <Menu position="top-start" offset={6} width={116}>
          <Menu.Target>
            <button type="button" className="viewport-hud-btn input-mono" aria-label="视口缩放倍率">
              <span>{Math.round(viewport.zoom * 100)}%</span>
              <ChevronDown size={11} />
            </button>
          </Menu.Target>
          <Menu.Dropdown>
            {ZOOM_PRESETS.map((z) => {
              const active = Math.abs(z - viewport.zoom) < 0.01;
              return (
                <Menu.Item
                  key={z}
                  rightSection={active ? <Check size={12} color="var(--accent)" /> : null}
                  onClick={() => handleZoomSelect(String(z))}
                >
                  <Text size="xs" ff="monospace">{z * 100}%</Text>
                </Menu.Item>
              );
            })}
            <Menu.Divider />
            <Menu.Item leftSection={<Maximize2 size={12} />} onClick={() => handleZoomSelect('fit')}>
              适配视口
            </Menu.Item>
          </Menu.Dropdown>
        </Menu>

        <Tooltip label={viewport.mirrorX ? '水平镜像：朝左 (L)' : '水平朝向：朝右 (R)'}>
          <button
            type="button"
            className={`viewport-hud-btn input-mono${viewport.mirrorX ? ' teal-active' : ''}`}
            style={{ fontWeight: 700 }}
            onClick={() => setViewport({ mirrorX: !viewport.mirrorX })}
            aria-label="切换水平镜像"
          >
            {viewport.mirrorX ? 'L' : 'R'}
          </button>
        </Tooltip>

        <div className="viewport-hud-sep" />

        <Tooltip label="Terraria 16px=1 Tile 网格与原点轴">
          <button
            type="button"
            className={`viewport-hud-btn${viewport.showGrid ? ' active' : ''}`}
            onClick={() => setViewport({ showGrid: !viewport.showGrid })}
            aria-label="切换世界网格"
          >
            <Grid3X3 size={13} />
          </button>
        </Tooltip>

        <Tooltip label="右下角动态比例尺">
          <button
            type="button"
            className={`viewport-hud-btn${viewport.showScaleBar ? ' active' : ''}`}
            onClick={() => setViewport({ showScaleBar: !viewport.showScaleBar })}
            aria-label="切换动态比例尺"
          >
            <Ruler size={13} />
          </button>
        </Tooltip>

        <Tooltip label="玩家比例剪影 (20×42 碰撞箱 + 40×56 站姿)">
          <button
            type="button"
            className={`viewport-hud-btn${viewport.showPlayerDummy ? ' active' : ''}`}
            onClick={() => setViewport({ showPlayerDummy: !viewport.showPlayerDummy })}
            aria-label="切换玩家比例剪影"
          >
            <User size={13} />
          </button>
        </Tooltip>

        <Tooltip label="游戏画幅安全框 (1920×1080 / 1280×720)">
          <button
            type="button"
            className={`viewport-hud-btn${viewport.showCameraFrame ? ' active' : ''}`}
            onClick={() => setViewport({ showCameraFrame: !viewport.showCameraFrame })}
            aria-label="切换画幅安全框"
          >
            <Monitor size={13} />
          </button>
        </Tooltip>

        {viewport.showCameraFrame && (
          <Tooltip label="切换 1920×1080 / 1280×720 画幅预设">
            <button type="button" className="viewport-hud-btn teal-active input-mono" onClick={cycleCameraPreset}>
              {viewport.cameraPreset === '1920x1080' ? '1080p' : '720p'}
            </button>
          </Tooltip>
        )}
      </div>

      {viewport.showScaleBar && (
        <div className="viewport-scale-br">
          <span>1 格 = {fmt(scaleInfo.gridWorldPx)} px ({fmt(scaleInfo.gridWorldPx / TILE_PX)} Tile)</span>
          <div style={{ display: 'flex', alignItems: 'center', gap: 6 }}>
            <span>{fmt(scaleInfo.worldPx)} px / {fmt(scaleInfo.tiles)} Tile</span>
            <div className="scale-bar-line" style={{ width: scaleInfo.barWidthPx }} />
          </div>
        </div>
      )}
    </div>
  );
}
