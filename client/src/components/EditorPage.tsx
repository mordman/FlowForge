// Редактор сценария (§6): канвас + палитра + инспектор + тулбар + панель запуска.
// Горячие клавиши: Ctrl+S — сохранить, Ctrl+Z/Y — undo/redo, Ctrl+G — группа,
// Delete — удалить выбранный узел, Esc — снять связь/выделение.
import React, { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import Button from 'devextreme-react/button';

import { t } from '../i18n';
import { useApp } from './App';
import BlockPalette from './BlockPalette';
import NodeInspector from './NodeInspector';
import Canvas from '../canvas/Canvas';
import RunPanel from './RunPanel';
import {
  autoLayout, fromDsl, groupNodes, toDsl, ungroupNodes,
  type CanvasModel, type CanvasNode,
} from '../dsl/model';
import { UndoStack } from '../state/undoStack';
import type { BlockDescriptor, DslNode, RunEventSignalr } from '../api/types';

interface Props {
  workflowId: string;
  onBack(): void;
}

export default function EditorPage({ workflowId, onBack }: Props) {
  const { api, hub } = useApp();
  const [model, setModel] = useState<CanvasModel | null>(null);
  const [blocks, setBlocks] = useState<BlockDescriptor[]>([]);
  const [selected, setSelected] = useState<string | null>(null);
  const [selection, setSelection] = useState<string[]>([]);
  const [runId, setRunId] = useState<string | null>(null);
  const [mode, setMode] = useState<'test' | 'prod'>('test');
  const [message, setMessage] = useState<string | null>(null);
  const [saved, setSaved] = useState(true);
  const undo = useRef(new UndoStack<CanvasModel>());

  // Загрузка сценария + каталога
  useEffect(() => {
    void (async () => {
      try {
        const [dsl, blockList] = await Promise.all([api.getWorkflow(workflowId), api.listBlocks()]);
        const m = fromDsl(dsl);
        setModel(m);
        undo.current.push(m);
        setBlocks(blockList);
      } catch (e) {
        setMessage(`${t('err.network')}: ${(e as Error).message}`);
      }
    })();
  }, [api, workflowId]);

  // Горячие клавиши
  useEffect(() => {
    const onKey = (e: KeyboardEvent) => {
      if (!model) return;
      const ctrl = e.ctrlKey || e.metaKey;
      if (ctrl && e.key.toLowerCase() === 's') { e.preventDefault(); void save(); }
      else if (ctrl && e.key.toLowerCase() === 'z') { e.preventDefault(); doUndo(); }
      else if (ctrl && e.key.toLowerCase() === 'y') { e.preventDefault(); doRedo(); }
      else if (ctrl && e.key.toLowerCase() === 'g') { e.preventDefault(); doGroup(); }
      else if (e.key === 'Delete' && selected) { e.preventDefault(); deleteNode(selected); }
    };
    window.addEventListener('keydown', onKey);
    return () => window.removeEventListener('keydown', onKey);
  });

  // Драг-н-дроп из палитры на канвас
  const onDropBlock = useCallback((typeId: string, x: number, y: number) => {
    setModel((m) => {
      if (!m) return m;
      const block = blocks.find((b) => b.typeId === typeId);
      const id = `n${m.nodes.length + 1}_${Date.now().toString(36).slice(-4)}`;
      const node: CanvasNode = {
        id, type: typeId, version: block?.version ?? '1.0.0',
        title: block?.displayName ?? typeId.split('.').pop() ?? typeId,
        x, y: Math.max(0, y - 28), config: defaultsFromSchema(block),
      };
      const next = { ...m, nodes: [...m.nodes, node] };
      undo.current.push(next);
      return next;
    });
    setSaved(false);
  }, [blocks]);

  const defaultsFromSchema = (block?: BlockDescriptor): Record<string, unknown> => {
    if (!block?.schema?.properties) return {};
    const config: Record<string, unknown> = {};
    for (const [name, prop] of Object.entries(block.schema.properties)) {
      if (prop.default !== undefined) config[name] = prop.default;
    }
    return config;
  };

  const mutate = useCallback((fn: (m: CanvasModel) => CanvasModel, record = true) => {
    setModel((m) => {
      if (!m) return m;
      const next = fn(m);
      if (record) undo.current.push(next);
      return next;
    });
    setSaved(false);
  }, []);

  const save = useCallback(async () => {
    if (!model) return;
    const dsl = toDsl(model);
    try {
      await api.updateWorkflow(model.workflowId, dsl);
      setSaved(true);
      setMessage(`${t('ed.save')}: OK (${new Date().toLocaleTimeString()})`);
    } catch (e) {
      setMessage(`${t('err.unknown')}: ${(e as Error).message}`);
    }
  }, [api, model]);

  const run = useCallback(async () => {
    if (!model) return;
    if (!saved) await save();
    try {
      const started = await api.startRun(model.workflowId, {}, mode === 'test' ? 'test' : undefined);
      setRunId(started.runId);
      setMessage(`${t('run.title')}: ${started.runId} (${mode})`);
    } catch (e) {
      setMessage(`${t('err.unknown')}: ${(e as Error).message}`);
    }
  }, [api, model, mode, saved, save]);

  const doUndo = useCallback(() => {
    const prev = undo.current.undo();
    if (prev) { setModel(prev); setSaved(false); }
  }, []);

  const doRedo = useCallback(() => {
    const next = undo.current.redo();
    if (next) { setModel(next); setSaved(false); }
  }, []);

  const doGroup = useCallback(() => {
    const ids = selection.length > 0 ? selection : selected ? [selected] : [];
    if (ids.length === 0) return;
    const title = window.prompt(t('ed.group'), ids.join(', ').slice(0, 24)) ?? '';
    if (!title) return;
    mutate((m) => groupNodes(m, ids, title));
  }, [selection, selected, mutate]);

  const deleteNode = useCallback((id: string) => {
    mutate((m) => ({
      ...m,
      nodes: m.nodes.filter((n) => n.id !== id),
      edges: m.edges.filter((e) => e.from !== id && e.to !== id),
      visualGroups: m.visualGroups.map((g) => ({ ...g, children: g.children.filter((c) => c !== id) })),
    }));
    setSelected(null);
    setSelection([]);
  }, [mutate]);

  // мультивыделение кликами с Ctrl
  const onNodeSelect = useCallback((id: string | null) => {
    setSelected(id);
    setSelection(id ? [id] : []);
  }, []);

  const blockByType = useMemo(() => new Map(blocks.map((b) => [b.typeId, b])), [blocks]);
  const selectedNode = useMemo(
    () => model?.nodes.find((n) => n.id === selected) ?? null,
    [model, selected],
  );
  const upstreamOfSelected = useMemo(() => {
    if (!model || !selected) return null;
    const edge = model.edges.find((e) => e.to === selected);
    return edge?.from ?? null;
  }, [model, selected]);

  const nodeStatusesRef = useRef<Record<string, { status?: string; ports?: Record<string, number> }>>({});
  const [, forceStatus] = useState(0);
  useEffect(() => {
    if (!runId) return;
    let dispose: (() => void) | undefined;
    void (async () => {
      dispose = await hub.subscribe(runId, (ev: RunEventSignalr) => {
        if (ev.nodeId && ev.type === 'block.completed') {
          nodeStatusesRef.current[ev.nodeId] = {
            status: ev.message.includes('failed') || ev.message.includes('Fail') ? 'Failed' : 'Succeeded',
          };
          forceStatus((v) => v + 1);
        } else if (ev.nodeId && ev.type === 'block.started') {
          nodeStatusesRef.current[ev.nodeId] = { status: 'Running' };
          forceStatus((v) => v + 1);
        } else if (ev.type.startsWith('run.')) {
          setMessage(`${ev.type}: ${ev.message}`);
        }
      });
    })();
    return () => { dispose?.(); nodeStatusesRef.current = {}; };
  }, [runId, hub]);

  const evaluate = useCallback(async (expression: string, context: Record<string, unknown>) => {
    try {
      const r = await api.evaluateExpression(expression, context);
      return JSON.stringify(r.result) ?? 'null';
    } catch (e) {
      throw new Error(`${(e as Error).message}`);
    }
  }, [api]);

  if (!model) {
    return <div style={{ padding: 16 }}>{message ?? '…'}</div>;
  }

  const toolbarButton = (text: string, onClick: () => void, opts?: { primary?: boolean; disabled?: boolean; icon?: string }) => (
    <Button
      text={text}
      onClick={onClick}
      type={opts?.primary ? 'default' : 'normal'}
      disabled={opts?.disabled}
      icon={opts?.icon}
      stylingMode={opts?.primary ? 'contained' : 'outlined'}
    />
  );

  return (
    <div style={{ display: 'flex', flexDirection: 'column', height: '100%' }}>
      {/* Тулбар */}
      <div style={{ display: 'flex', gap: 6, padding: 6, background: 'white', borderBottom: '1px solid #e2e8f0', alignItems: 'center', flexWrap: 'wrap' }}>
        {toolbarButton('←', onBack)}
        <strong style={{ fontSize: 13 }}>{model.name}</strong>
        <span style={{ fontSize: 11, color: saved ? '#16a34a' : '#f59e0b' }}>{saved ? '●' : '○'}</span>
        <div style={{ flex: 1 }} />
        {toolbarButton(t('ed.save'), () => void save(), { primary: true, disabled: saved, icon: 'save' })}
        {toolbarButton(t('ed.undo'), doUndo, { icon: 'undo' })}
        {toolbarButton(t('ed.redo'), doRedo, { icon: 'redo' })}
        {toolbarButton(t('ed.group'), doGroup, { icon: 'group' })}
        {toolbarButton(t('ed.autoLayout'), () => mutate((m) => autoLayout(m)), { icon: 'layout' })}
        <select value={mode} onChange={(e) => setMode(e.target.value as 'test' | 'prod')}
                style={{ border: '1px solid #cbd5e1', borderRadius: 6, padding: '5px 8px' }}
                title={t('ed.pin.note')}>
          <option value="test">{t('ed.runTest')}</option>
          <option value="prod">{t('ed.runProd')}</option>
        </select>
        {toolbarButton(`${t('ed.run')} ▶`, () => void run(), { primary: true, icon: 'play' })}
      </div>

      {message && (
        <div style={{ padding: '4px 10px', background: '#f8fafc', fontSize: 12, color: '#475569', borderBottom: '1px solid #e2e8f0' }}>
          {message}
        </div>
      )}

      <div style={{ flex: 1, minHeight: 0, display: 'flex' }}>
        <BlockPalette blocks={blocks} onDropBlock={onDropBlock} />

        <div
          style={{ flex: 1, minWidth: 0, position: 'relative' }}
          onDragOver={(e) => e.preventDefault()}
          onDrop={(e) => {
            const typeId = e.dataTransfer.getData('text/plain');
            if (!typeId) return;
            const rect = (e.currentTarget as HTMLElement).getBoundingClientRect();
            onDropBlock(typeId, e.clientX - rect.left, e.clientY - rect.top);
          }}
        >
          <Canvas
            model={model}
            selected={selected}
            selection={selection}
            nodeStatuses={nodeStatusesRef.current}
            handlers={{
              onNodeSelect,
              onMoveNode: (id, x, y) => setModel((m) => m && ({ ...m, nodes: m.nodes.map((n) => (n.id === id ? { ...n, x, y } : n)) })),
              onConnect: (from, to) => mutate((m) => ({
                ...m,
                edges: [...m.edges.filter((e) => !(e.from === from && e.to === to)), { id: `${from}->${to}`, from, to }],
              })),
              onGroup: (ids) => { const title = window.prompt(t('ed.group')) ?? ''; if (title) mutate((m) => groupNodes(m, ids, title)); },
              onUngroup: (id) => mutate((m) => ungroupNodes(m, id)),
              onToggleGroup: () => undefined,
              onDeleteNode: deleteNode,
              onOpenNode: () => undefined,
            }}
          />
        </div>

        <NodeInspector
          node={selectedNode}
          block={selectedNode ? blockByType.get(selectedNode.type) : undefined}
          workflowId={workflowId}
          upstreamNodeId={upstreamOfSelected}
          credentials={[]}
          onEvaluate={evaluate}
        />
      </div>

      {runId && (
        <RunPanel runId={runId} onClose={() => setRunId(null)} onReRun={run} />
      )}
    </div>
  );
}
