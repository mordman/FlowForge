// Канвас (§6): кастомный SVG поверх DevExtreme-обвязки — обоснование в ADR-0006
// (live-бейджи статусов, VisualGroups-контейнеры, порты, pin-инспектор, 500 узлов).
import React, { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import type { VisualGroup } from '../api/types';
import type { CanvasEdge, CanvasModel, CanvasNode } from '../dsl/model';
import { NODE_H, NODE_W, groupBounds } from '../dsl/model';

export type NodeStatus = 'Pending' | 'Running' | 'Succeeded' | 'Failed' | 'Skipped' | string | undefined;

export interface NodeStatusInfo {
  status?: NodeStatus;
  ports?: Record<string, number>;
}

export interface CanvasHandlers {
  onNodeSelect(id: string | null): void;
  onMoveNode(id: string, x: number, y: number): void;
  onConnect(from: string, to: string): void;
  onGroup(selected: string[]): void;
  onUngroup(groupId: string): void;
  onToggleGroup(groupId: string): void;
  onDeleteNode(id: string): void;
  onOpenNode(id: string): void;
}

interface CanvasProps {
  model: CanvasModel;
  selected: string | null;
  selection: string[];
  nodeStatuses: Record<string, NodeStatusInfo>;
  handlers: CanvasHandlers;
}

const CATEGORY_COLORS: Record<string, string> = {
  FLW: '#64748b', ETL: '#0ea5e9', DB: '#8b5cf6', NET: '#0d9488', SND: '#f59e0b',
  RCV: '#84cc16', MQ: '#06b6d4', AUN: '#ef4444', AUZ: '#dc2626', TIM: '#7c3aed',
  VAR: '#10b981', SCR: '#eab308', OPS: '#3b82f6', SEC: '#f43f5e', FS: '#22c55e',
  ZIP: '#a855f7', DOC: '#ec4899', LLM: '#d946ef', HW: '#f97316', INT: '#14b8a6',
  CUSTOM: '#94a3b8',
};

export function categoryColor(type: string): string {
  const prefix = type.includes('.') ? type.split('.')[0] : 'CUSTOM';
  return CATEGORY_COLORS[prefix] ?? '#94a3b8';
}

const STATUS_STROKE: Record<string, string> = {
  Succeeded: '#16a34a', Failed: '#dc2626', Running: '#0284c7', Skipped: '#94a3b8',
  Pending: '#475569',
};

export default function Canvas({ model, selected, selection, nodeStatuses, handlers }: CanvasProps) {
  const [view, setView] = useState({ x: 0, y: 0, k: 1 });
  const [pendingLink, setPendingLink] = useState<string | null>(null);
  const svgRef = useRef<SVGSVGElement>(null);
  const dragRef = useRef<{ id: string; dx: number; dy: number } | null>(null);
  const panRef = useRef<{ x: number; y: number; vx: number; vy: number } | null>(null);

  const bounds = useMemo(() => {
    if (model.nodes.length === 0) return { minX: 0, minY: 0, maxX: 1600, maxY: 900 };
    const xs = model.nodes.flatMap((n) => [n.x, n.x + NODE_W]);
    const ys = model.nodes.flatMap((n) => [n.y, n.y + NODE_H]);
    return { minX: Math.min(...xs) - 100, minY: Math.min(...ys) - 100, maxX: Math.max(...xs) + 100, maxY: Math.max(...ys) + 100 };
  }, [model.nodes]);

  const toCanvas = useCallback((e: { clientX: number; clientY: number }) => {
    const rect = svgRef.current?.getBoundingClientRect();
    if (!rect) return { x: 0, y: 0 };
    return {
      x: (e.clientX - rect.left) / view.k - view.x,
      y: (e.clientY - rect.top) / view.k - view.y,
    };
  }, [view]);

  // …pan
  const onPanStart = (e: React.PointerEvent) => {
    if ((e.target as HTMLElement).dataset?.bg !== '1') return;
    panRef.current = { x: e.clientX, y: e.clientY, vx: view.x, vy: view.y };
    (e.target as Element).setPointerCapture(e.pointerId);
  };
  const onPanMove = (e: React.PointerEvent) => {
    if (!panRef.current) return;
    const dx = (e.clientX - panRef.current.x) / view.k;
    const dy = (e.clientY - panRef.current.y) / view.k;
    setView((v) => ({ ...v, x: panRef.current!.vx + dx, y: panRef.current!.vy + dy }));
  };
  const onPanEnd = () => { panRef.current = null; };

  // …drag узлов
  const onNodeDown = (e: React.PointerEvent, node: CanvasNode) => {
    e.stopPropagation();
    dragRef.current = { id: node.id, dx: e.clientX - node.x, dy: e.clientY - node.y };
    (e.currentTarget as Element).setPointerCapture(e.pointerId);
    handlers.onNodeSelect(node.id);
  };
  const onNodeMove = (e: React.PointerEvent) => {
    const d = dragRef.current;
    if (!d) return;
    const rect = svgRef.current!.getBoundingClientRect();
    const x = (e.clientX - rect.left) / view.k - view.x - (d.dx - 0) + 0;
    const y = (e.clientY - rect.top) / view.k - view.y - (d.dy - 0);
    handlers.onMoveNode(d.id, Math.max(0, x), Math.max(0, y));
  };
  const onNodeUp = () => { dragRef.current = null; };

  // связь: клик по порту → клик по узлу-приёмнику
  const onPortClick = (e: React.MouseEvent, id: string) => {
    e.stopPropagation();
    if (!pendingLink) setPendingLink(id);
    else if (pendingLink !== id) { handlers.onConnect(pendingLink, id); setPendingLink(null); }
  };
  const onNodeBodyClick = (e: React.MouseEvent, id: string) => {
    e.stopPropagation();
    if (pendingLink && pendingLink !== id) {
      handlers.onConnect(pendingLink, id);
      setPendingLink(null);
      return;
    }
    handlers.onNodeSelect(id);
  };
  const onBackgroundClick = () => {
    setPendingLink(null);
    handlers.onNodeSelect(null);
  };

  // zoom колесом
  useEffect(() => {
    const el = svgRef.current;
    if (!el) return;
    const onWheel = (ev: WheelEvent) => {
      ev.preventDefault();
      setView((v) => {
        const k = Math.min(2.5, Math.max(0.25, v.k * (ev.deltaY < 0 ? 1.08 : 1 / 1.08)));
        return { ...v, k };
      });
    };
    el.addEventListener('wheel', onWheel, { passive: false });
    return () => el.removeEventListener('wheel', onWheel);
  }, []);

  const groups: VisualGroup[] = model.visualGroups;
  const nodeById = new Map(model.nodes.map((n) => [n.id, n]));

  return (
    <div style={{ position: 'relative', width: '100%', height: '100%', overflow: 'hidden', background: '#f8fafc' }}>
      <svg
        ref={svgRef}
        style={{ width: '100%', height: '100%', cursor: panRef.current ? 'grabbing' : 'default', touchAction: 'none' }}
        onPointerDown={onPanStart}
        onPointerMove={(e) => { onPanMove(e); onNodeMove(e); }}
        onPointerUp={() => { onPanEnd(); onNodeUp(); }}
        onClick={onBackgroundClick}
        data-bg="1"
      >
        <g transform={`scale(${view.k}) translate(${view.x} ${view.y})`}>
          {/* фоновая сетка */}
          <defs>
            <pattern id="grid" width="24" height="24" patternUnits="userSpaceOnUse">
              <circle cx="1" cy="1" r="1" fill="#cbd5e1" />
            </pattern>
          </defs>
          <rect data-bg="1" x={bounds.minX} y={bounds.minY}
                 width={bounds.maxX - bounds.minX} height={bounds.maxY - bounds.minY}
                 fill="url(#grid)" />

          {/* VisualGroups (§6.1) — чисто визуальные контейнеры */}
          {groups.map((g) => {
            const b = groupBounds(model, g);
            return (
              <g key={g.id} onClick={(e) => { e.stopPropagation(); }}>
                <rect x={b.x} y={b.y} width={b.w} height={b.h} rx="10"
                      fill={g.color ?? '#e8f0fe'} fillOpacity="0.5" stroke="#94a3b8" strokeDasharray="6 4" />
                <text x={b.x + 10} y={b.y + 16} fontSize="13" fill="#475569" fontWeight="600">{g.title}</text>
                <g onClick={(e) => { e.stopPropagation(); handlers.onUngroup(g.id); }} style={{ cursor: 'pointer' }}>
                  <circle cx={b.x + b.w - 22} cy={b.y + 14} r="9" fill="#ef4444" fillOpacity="0.85" />
                  <text x={b.x + b.w - 22} y={b.y + 18} fontSize="11" fill="white" textAnchor="middle">✕</text>
                </g>
              </g>
            );
          })}

          {/* Рёбра */}
          {model.edges.map((e: CanvasEdge) => {
            const a = nodeById.get(e.from);
            const b = nodeById.get(e.to);
            if (!a || !b) return null;
            const x1 = a.x + NODE_W, y1 = a.y + NODE_H / 2;
            const x2 = b.x, y2 = b.y + NODE_H / 2;
            const mid = (x1 + x2) / 2;
            const d = `M ${x1} ${y1} C ${mid} ${y1}, ${mid} ${y2}, ${x2} ${y2}`;
            const isControl = e.type === 'control';
            return (
              <g key={e.id}>
                <path d={d} fill="none" stroke={isControl ? '#f97316' : '#0ea5e9'}
                      strokeWidth={isControl ? 2.5 : 2} strokeDasharray={isControl ? '8 4' : undefined} />
                {e.condition && e.condition !== 'onSuccess' && (
                  <text x={mid} y={(y1 + y2) / 2 - 6} fontSize="11" fill="#b45309" textAnchor="middle">
                    {e.condition}
                  </text>
                )}
              </g>
            );
          })}

          {/* pending link — резинка от порта */}
          {pendingLink && (() => {
            const a = nodeById.get(pendingLink);
            if (!a) return null;
            return (
              <circle cx={a.x + NODE_W} cy={a.y + NODE_H / 2} r="7" fill="#0ea5e9">
                <animate attributeName="r" values="5;9;5" dur="1.2s" repeatCount="indefinite" />
              </circle>
            );
          })()}

          {/* Узлы */}
          {model.nodes.map((n) => {
            const color = categoryColor(n.type);
            const st = nodeStatuses[n.id];
            const stroke = st?.status ? STATUS_STROKE[st.status] ?? '#475569' : '#e2e8f0';
            const isSelected = selected === n.id;
            const inSelection = selection.includes(n.id);
            return (
              <g key={n.id}
                 transform={`translate(${n.x} ${n.y})`}
                 style={{ cursor: 'grab' }}
                 onPointerDown={(e) => onNodeDown(e, n)}
                 onClick={(e) => onNodeBodyClick(e, n.id)}
                 onDoubleClick={(e) => { e.stopPropagation(); handlers.onOpenNode(n.id); }}>
                <rect width={NODE_W} height={NODE_H} rx="8"
                      fill="white"
                      stroke={isSelected ? '#0284c7' : stroke}
                      strokeWidth={isSelected || inSelection ? 2.5 : 1.5} />
                <rect width={NODE_W} height="4" rx="2" fill={color} />
                <text x="10" y="24" fontSize="12" fontWeight="700" fill="#0f172a">
                  {(n.title ?? n.id).slice(0, 22)}
                </text>
                <text x="10" y="42" fontSize="10" fill="#64748b">
                  {n.type}
                </text>
                {st?.status && (
                  <g transform={`translate(${NODE_W - 58} 8)`}>
                    <rect width="48" height="16" rx="8"
                          fill={st.status === 'Succeeded' ? '#16a34a' : st.status === 'Failed' ? '#dc2626' : st.status === 'Running' ? '#0284c7' : '#64748b'} />
                    <text x="24" y="11.5" fontSize="9" fill="white" textAnchor="middle">{st.status}</text>
                  </g>
                )}
                {/* порт-выход */}
                <circle cx={NODE_W} cy={NODE_H / 2} r="6" fill="#0ea5e9" stroke="white" strokeWidth="2"
                        style={{ cursor: 'crosshair' }}
                        onClick={(e) => onPortClick(e, n.id)} />
                {/* порт-вход */}
                <circle cx="0" cy={NODE_H / 2} r="6" fill="#fff" stroke="#0ea5e9" strokeWidth="2"
                        onClick={(e) => onPortClick(e, n.id)} />
                {st?.ports && Object.entries(st.ports).map(([port, count], i) => (
                  <text key={port} x={NODE_W - 8} y={NODE_H - 6 - i * 11} fontSize="9" fill="#0284c7" textAnchor="end">
                    {port}:{count}
                  </text>
                ))}
              </g>
            );
          })}
        </g>
      </svg>

      {/* миникарта */}
      <MiniMap model={model} view={view} bounds={bounds} />

      {/* кнопки зума */}
      <div style={{ position: 'absolute', right: 12, bottom: 12, display: 'flex', gap: 4 }}>
        {[
          { label: '+', k: 1.2 }, { label: '−', k: 1 / 1.2 },
        ].map(({ label, k }) => (
          <button key={label} onClick={() => setView((v) => ({ ...v, k: Math.min(2.5, Math.max(0.25, v.k * k)) }))}
                  style={{ width: 28, height: 28, borderRadius: 6, border: '1px solid #cbd5e1', background: 'white', cursor: 'pointer', fontWeight: 700 }}>
            {label}
          </button>
        ))}
        <button onClick={() => setView({ x: 0, y: 0, k: 1 })}
                style={{ width: 40, height: 28, borderRadius: 6, border: '1px solid #cbd5e1', background: 'white', cursor: 'pointer', fontSize: 11 }}>
          100%
        </button>
      </div>

      {pendingLink && (
        <div style={{ position: 'absolute', left: '50%', top: 8, transform: 'translateX(-50%)', background: '#0ea5e9', color: 'white', padding: '4px 12px', borderRadius: 12, fontSize: 12 }}>
          Связь: кликните узел-приёмник (Esc — отмена)
        </div>
      )}
    </div>
  );
}

function MiniMap({ model, view, bounds }: { model: CanvasModel; view: { x: number; y: number; k: number }; bounds: { minX: number; minY: number; maxX: number; maxY: number } }) {
  const w = 170, h = 110;
  const bw = bounds.maxX - bounds.minX || 1;
  const bh = bounds.maxY - bounds.minY || 1;
  const k = Math.min(w / bw, h / bh);
  const esc = (v: number, from: number) => (v - from) * k;
  return (
    <svg width={w} height={h} style={{ position: 'absolute', left: 12, bottom: 12, background: 'rgba(255,255,255,0.92)', border: '1px solid #e2e8f0', borderRadius: 8 }}>
      {model.visualGroups.map((g) => {
        const b = groupBounds(model, g);
        return <rect key={g.id} x={esc(b.x, bounds.minX)} y={esc(b.y, bounds.minY)} width={b.w * k} height={b.h * k} rx="3" fill={g.color ?? '#e8f0fe'} />;
      })}
      {model.edges.map((e) => {
        const a = model.nodes.find((n) => n.id === e.from);
        const b = model.nodes.find((n) => n.id === e.to);
        if (!a || !b) return null;
        return <line key={e.id} x1={esc(a.x + NODE_W / 2, bounds.minX)} y1={esc(a.y + NODE_H / 2, bounds.minY)}
                     x2={esc(b.x + NODE_W / 2, bounds.minX)} y2={esc(b.y + NODE_H / 2, bounds.minY)}
                     stroke="#94a3b8" strokeWidth="1" />;
      })}
      {model.nodes.map((n) => (
        <rect key={n.id} x={esc(n.x, bounds.minX)} y={esc(n.y, bounds.minY)} width={Math.max(3, NODE_W * k)} height={Math.max(2, NODE_H * k)}
              rx="1.5" fill={categoryColor(n.type)} />
      ))}
      <rect x="0" y="0" width={w} height={h} fill="none" stroke="#e2e8f0" />
    </svg>
  );
}
