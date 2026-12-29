import { describe, expect, it } from 'vitest';
import { autoLayout, fromDsl, groupNodes, toDsl, ungroupNodes } from './model';
import type { WorkflowDsl } from '../api/types';

const dsl: WorkflowDsl = {
  schemaVersion: '1.0',
  metadata: { id: 'wf-1', name: 'Сценарий', version: '1.2.0' },
  graph: {
    nodes: [
      { id: 'start', type: 'FLW.Start', version: '1.0.0', title: 'Старт', x: 10, y: 20, config: {} },
      { id: 'etl', type: 'ETL.FilterRows', config: { condition: 'ok' }, x: 300, y: 20, itemMode: 'perItem', onError: 'continueErrorOutput' },
    ],
    edges: [
      { from: 'start', to: 'etl', type: 'data' },
    ],
  },
  layout: { visualGroups: [{ id: 'vg1', title: 'Подготовка', color: '#eef', collapsed: false, children: ['start'] }] },
};

describe('DSL ⇄ канвас', () => {
  it('fromDsl читает узлы/рёбра/группы', () => {
    const m = fromDsl(dsl);
    expect(m.nodes).toHaveLength(2);
    expect(m.nodes[1].itemMode).toBe('perItem');
    expect(m.edges[0].from).toBe('start');
    expect(m.visualGroups).toHaveLength(1);
    expect(m.workflowId).toBe('wf-1');
  });

  it('toDsl — roundtrip без потери опций §1.4', () => {
    const m = fromDsl(dsl);
    const back = toDsl(m);
    expect(back.metadata.id).toBe('wf-1');
    expect(back.graph.nodes.find((n) => n.id === 'etl')?.itemMode).toBe('perItem');
    expect(back.graph.nodes.find((n) => n.id === 'etl')?.onError).toBe('continueErrorOutput');
    expect(back.layout?.visualGroups).toHaveLength(1);
  });

  it('B11: roundtrip не теряет корневые секции DSL, expr рёбер и node-политики', () => {
    const full: WorkflowDsl = {
      ...dsl,
      params: [{ name: 'path', type: 'string', required: true }],
      vars: [{ name: 'threshold', scope: 'run', value: 10 }],
      settings: { executionTimeoutMs: 600000, maxConcurrency: 4, timezone: 'Europe/Moscow' },
      eventHandlers: [{ event: 'run.failed', action: 'run', workflowId: 'wf-err' }],
      environments: { dev: { path: '/dev' } },
      graph: {
        nodes: [
          { ...dsl.graph.nodes[0], policies: { timeoutMs: 5000 } },
          dsl.graph.nodes[1],
        ],
        edges: [{ from: 'start', to: 'etl', condition: 'expression', expr: '={{ $json.ok }}' }],
      },
    };
    const back = toDsl(fromDsl(full));
    expect(back.params).toEqual(full.params);
    expect(back.vars).toEqual(full.vars);
    expect(back.settings).toEqual(full.settings);
    expect(back.eventHandlers).toEqual(full.eventHandlers);
    expect(back.environments).toEqual(full.environments);
    expect(back.graph.edges[0].expr).toBe('={{ $json.ok }}');
    expect(back.graph.edges[0].condition).toBe('expression');
    expect(back.graph.nodes[0].policies).toEqual({ timeoutMs: 5000 });
  });

  it('toDsl опускает опциональные поля (чистый DSL)', () => {
    const m = fromDsl(dsl);
    const back = toDsl(m);
    const start = back.graph.nodes.find((n) => n.id === 'start')!;
    expect(start.itemMode).toBeUndefined();
    expect(start.onError).toBeUndefined();
    expect(back.graph.edges[0].type).toBeUndefined(); // data — по умолчанию
  });

  it('control-рёбра сохраняют condition', () => {
    const m = fromDsl({ ...dsl, graph: { nodes: dsl.graph.nodes, edges: [{ from: 'start', to: 'etl', type: 'control', condition: 'onFailure' }] } });
    const back = toDsl(m);
    expect(back.graph.edges[0].condition).toBe('onFailure');
    expect(back.graph.edges[0].type).toBe('control');
  });

  it('пустой DSL — пустая модель', () => {
    const m = fromDsl({ schemaVersion: '1.0', metadata: { id: 'x', name: 'x', version: '1.0.0' }, graph: { nodes: [], edges: [] } });
    expect(m.nodes).toHaveLength(0);
    expect(toDsl(m).graph.nodes).toHaveLength(0);
  });
});

describe('VisualGroups §6.1', () => {
  it('groupNodes добавляет группу с детьми', () => {
    const m = fromDsl(dsl);
    const g = groupNodes(m, ['start', 'etl'], 'Этап');
    expect(g.visualGroups).toHaveLength(2);
    expect(g.visualGroups[1].children).toEqual(['start', 'etl']);
  });

  it('ungroupNodes убирает группу', () => {
    const m = fromDsl(dsl);
    expect(ungroupNodes(m, 'vg1').visualGroups).toHaveLength(0);
  });
});

describe('autoLayout', () => {
  it('источник левее приёмника', () => {
    const chain = fromDsl({
      schemaVersion: '1.0',
      metadata: { id: 'w', name: 'w', version: '1' },
      graph: {
        nodes: [
          { id: 'a', type: 'FLW.Start', config: {} },
          { id: 'b', type: 'ETL.MapFields', config: {} },
          { id: 'c', type: 'SND.EmailSend', config: {} },
        ],
        edges: [{ from: 'a', to: 'b' }, { from: 'b', to: 'c' }],
      },
    });
    const laid = autoLayout(chain);
    const x = (id: string) => laid.nodes.find((n) => n.id === id)!.x;
    expect(x('a')).toBeLessThan(x('b'));
    expect(x('b')).toBeLessThan(x('c'));
  });
});
