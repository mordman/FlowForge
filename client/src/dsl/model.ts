// Модель канваса ⇄ DSL (§1.7): узлы с координатами, рёбра, VisualGroups (layout).
// Канвас оперирует CanvasModel; сохранение — toDsl(); загрузка — fromDsl().
import type { DslEdge, DslNode, VisualGroup, WorkflowDsl } from '../api/types';

export interface CanvasNode extends DslNode {
  x: number;
  y: number;
}

export interface CanvasEdge extends DslEdge {
  id: string;
}

export interface CanvasModel {
  workflowId: string;
  name: string;
  version: string;
  nodes: CanvasNode[];
  edges: CanvasEdge[];
  visualGroups: VisualGroup[];
  /** B11 (аудит 2026-12-29): исходный DSL — корневые секции, не редактируемые канвасом
   * (params/vars/settings/environments/eventHandlers, graph.groups, описание, layout),
   * переносятся в toDsl() без потерь. */
  source?: WorkflowDsl;
}

let edgeSeq = 0;
const nextEdgeId = () => `e${++edgeSeq}_${Date.now().toString(36)}`;

export function fromDsl(dsl: WorkflowDsl): CanvasModel {
  const nodes: CanvasNode[] = (dsl.graph?.nodes ?? []).map((n: DslNode) => ({
    ...n,
    x: typeof n.x === 'number' ? n.x : 40,
    y: typeof n.y === 'number' ? n.y : 40,
    config: n.config ?? {},
  }));
  const edges: CanvasEdge[] = (dsl.graph?.edges ?? []).map((e: DslEdge) => ({
    ...e,
    type: e.type ?? 'data',
    id: nextEdgeId(),
  }));
  return {
    workflowId: dsl.metadata?.id ?? '',
    name: dsl.metadata?.name ?? dsl.metadata?.id ?? '',
    version: dsl.metadata?.version ?? '1.0.0',
    nodes,
    edges,
    visualGroups: dsl.layout?.visualGroups ?? [],
    source: dsl,   // B11: корневые секции переживут сохранение
  };
}

export function toDsl(model: CanvasModel): WorkflowDsl {
  const nodes: DslNode[] = model.nodes.map((n) => ({
    id: n.id, type: n.type, version: n.version ?? '1.0.0', title: n.title,
    x: Math.round(n.x), y: Math.round(n.y), config: n.config,
    ...(n.itemMode ? { itemMode: n.itemMode } : {}),
    ...(n.onError ? { onError: n.onError } : {}),
    ...(n.activation ? { activation: n.activation } : {}),
    ...(n.executeOnce ? { executeOnce: true } : {}),
    ...(n.checkpoint === false ? { checkpoint: false } : {}),
    ...(n.idempotencyKey ? { idempotencyKey: n.idempotencyKey } : {}),
    ...(n.group ? { group: n.group } : {}),
    ...(n.notes ? { notes: n.notes } : {}),
    ...(n.policies ? { policies: n.policies } : {}),   // B11: node-политики не теряются
  }));
  const edges: DslEdge[] = model.edges.map((e) => ({
    from: e.from, to: e.to,
    ...(e.type && e.type !== 'data' ? { type: e.type } : {}),
    ...(e.condition ? { condition: e.condition } : {}),
    ...(e.expr ? { expr: e.expr } : {}),
  }));
  // B11 (аудит 2026-12-29): корневые секции исходного DSL (params/vars/settings/environments/
  // eventHandlers), graph.groups и описание сценария канвас не редактирует — переносим без потерь;
  // layout — визуальные группы редактора (пустые — из исходного DSL).
  const source = model.source;
  return {
    ...(source?.params ? { params: source.params } : {}),
    ...(source?.vars ? { vars: source.vars } : {}),
    ...(source?.settings ? { settings: source.settings } : {}),
    ...(source?.environments ? { environments: source.environments } : {}),
    ...(source?.eventHandlers ? { eventHandlers: source.eventHandlers } : {}),
    schemaVersion: source?.schemaVersion ?? '1.0',
    metadata: {
      id: model.workflowId, name: model.name, version: model.version,
      ...(source?.metadata?.description ? { description: source.metadata.description } : {}),
    },
    graph: {
      nodes, edges,
      ...(source?.graph?.groups ? { groups: source.graph.groups } : {}),
    },
    ...(model.visualGroups.length > 0
      ? { layout: { visualGroups: model.visualGroups } }
      : source?.layout ? { layout: source.layout } : {}),
  };
}

// ── VisualGroups (§6.1): Ctrl+G — обернуть выбранные узлы в визуальную группу.
export function groupNodes(model: CanvasModel, nodeIds: string[], title: string, color = '#e8f0fe'): CanvasModel {
  if (nodeIds.length === 0) return model;
  const id = `vg${model.visualGroups.length + 1}`;
  const group: VisualGroup = { id, title, color, collapsed: false, children: [...nodeIds] };
  return { ...model, visualGroups: [...model.visualGroups, group] };
}

export function ungroupNodes(model: CanvasModel, groupId: string): CanvasModel {
  return { ...model, visualGroups: model.visualGroups.filter((g) => g.id !== groupId) };
}

export function toggleGroupCollapsed(model: CanvasModel, groupId: string): CanvasModel {
  return {
    ...model,
    visualGroups: model.visualGroups.map((g) =>
      g.id === groupId ? { ...g, collapsed: !g.collapsed } : g),
  };
}

// Вложенность: дети переносятся при повторной группировке (подгруппы §6.1)
export function groupBounds(model: CanvasModel, group: VisualGroup) {
  const members = model.nodes.filter((n) => group.children.includes(n.id));
  if (members.length === 0) return { x: 0, y: 0, w: 0, h: 0 };
  const minX = Math.min(...members.map((n) => n.x));
  const minY = Math.min(...members.map((n) => n.y));
  const maxX = Math.max(...members.map((n) => n.x + NODE_W));
  const maxY = Math.max(...members.map((n) => n.y + NODE_H));
  return { x: minX - PAD, y: minY - PAD - HEADER, w: maxX - minX + 2 * PAD, h: maxY - minY + 2 * PAD + HEADER };
}

export const NODE_W = 168;
export const NODE_H = 56;
const PAD = 14;
const HEADER = 26;

// ── Авто-раскладка: волны по зависимости (топологический порядок), слои слева-направо.
export function autoLayout(model: CanvasModel): CanvasModel {
  const indeg = new Map<string, number>();
  model.nodes.forEach((n) => indeg.set(n.id, 0));
  model.edges.forEach((e) => {
    if (indeg.has(e.to)) indeg.set(e.to, (indeg.get(e.to) ?? 0) + 1);
  });
  const layer = new Map<string, number>();
  let frontier = model.nodes.filter((n) => (indeg.get(n.id) ?? 0) === 0).map((n) => n.id);
  frontier.forEach((id) => layer.set(id, 0));
  let depth = 0;
  while (frontier.length > 0) {
    depth += 1;
    const next: string[] = [];
    for (const id of frontier) {
      for (const e of model.edges.filter((e2) => e2.from === id)) {
        if (!layer.has(e.to)) {
          const d = (indeg.get(e.to) ?? 1) - 1;
          indeg.set(e.to, d);
          if (d <= 0) {
            layer.set(e.to, depth);
            next.push(e.to);
          }
        }
      }
    }
    frontier = next;
    if (depth > 50) break;
  }
  // Не вошедшие в слои (циклы) — в последний слой
  model.nodes.forEach((n) => { if (!layer.has(n.id)) layer.set(n.id, depth + 1); });

  const byLayer = new Map<number, string[]>();
  for (const [id, l] of layer) {
    byLayer.set(l, [...(byLayer.get(l) ?? []), id]);
  }
  const nodes = model.nodes.map((n) => {
    const l = layer.get(n.id) ?? 0;
    const column = byLayer.get(l) ?? [];
    const row = column.indexOf(n.id);
    return {
      ...n,
      x: 60 + l * (NODE_W + 70),
      y: 60 + row * (NODE_H + 40),
    };
  });
  return { ...model, nodes };
}
