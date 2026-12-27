// Инспектор узла (§6): dxForm автогенерация из JSON Schema блока + вкладки
// (Параметры / Опции §1.4 / Закреплённые данные).
import React, { useEffect, useMemo, useState } from 'react';
import Tabs, { Item as TabItem } from 'devextreme-react/tab-panel';
import TextArea from 'devextreme-react/text-area';
import SelectBox from 'devextreme-react/select-box';
import CheckBox from 'devextreme-react/check-box';
import TextBox from 'devextreme-react/text-box';
import Form from 'devextreme-react/form';
import type { dxFormSimpleItem } from 'devextreme/ui/form';
import { t } from '../i18n';
import { schemaToFormItems } from '../dsl/schemaForm';
import type { BlockDescriptor } from '../api/types';
import type { CanvasNode } from '../dsl/model';
import { previewContextFor } from '../state/pinData';
import { ExpressionPreview } from './ExpressionPreview';

interface Props {
  node: CanvasNode | null;
  block: BlockDescriptor | undefined;
  workflowId: string;
  upstreamNodeId?: string | null;
  credentials: string[];
  onEvaluate(expression: string, context: Record<string, unknown>): Promise<string | null>;
}

const ITEM_MODES = ['allItems', 'perItem'];
const ON_ERROR = ['stopWorkflow', 'continueRegularOutput', 'continueErrorOutput'];
const ACTIVATION = ['any', 'all'];
const MISSING = ['wait', 'skip', 'empty'];

export default function NodeInspector(props: Props) {
  const { node } = props;
  const [tabIndex, setTabIndex] = useState(0);

  if (!node) {
    return (
      <div style={{ width: 330, borderLeft: '1px solid #e2e8f0', padding: 12, color: '#94a3b8', background: 'white' }}>
        {t('ed.properties')}
      </div>
    );
  }

  return (
    <div style={{ width: 330, borderLeft: '1px solid #e2e8f0', background: 'white', display: 'flex', flexDirection: 'column', height: '100%' }}>
      <div style={{ padding: '8px 10px', borderBottom: '1px solid #e2e8f0' }}>
        <div style={{ fontWeight: 700, fontSize: 13 }}>{node.title ?? node.id}</div>
        <div style={{ fontSize: 11, color: '#64748b' }}>{node.type} v{node.version ?? '1.0.0'}</div>
      </div>
      <Tabs selectedIndex={tabIndex} onSelectedIndexChange={setTabIndex} style={{ flex: 1 }}>
        <TabItem title={t('ed.properties')}>
          <PropertiesTab {...props} node={node} />
        </TabItem>
        <TabItem title={t('ed.options')}>
          <OptionsTab node={node} />
        </TabItem>
        <TabItem title={t('ed.pin')}>
          <PinTab node={node} workflowId={props.workflowId} />
        </TabItem>
      </Tabs>
    </div>
  );
}

function PropertiesTab({ node, block, credentials, onEvaluate, workflowId, upstreamNodeId }: Props & { node: CanvasNode }) {
  const [formItems] = useState<dxFormSimpleItem[]>(() =>
    block ? schemaToFormItems(block.schema?.properties ?? {}, credentials) : []);

  const formData = useMemo(() => ({ ...(node.config ?? {}) }), [node]);

  return (
    <div style={{ padding: 8, overflow: 'auto' }}>
      <TextBox
        defaultValue={node.title ?? ''}
        placeholder={t('ed.node.title')}
        onValueChanged={(e) => { node.title = e.value; }}
        width="100%"
        showClearButton
      />
      {formItems.length > 0 ? (
        <Form
          formData={formData}
          items={formItems}
          onFieldDataChanged={(e) => {
            node.config = { ...(node.config ?? {}), [e.dataField as string]: e.value };
          }}
          labelLocation="top"
        />
      ) : (
        <div style={{ fontSize: 11, color: '#94a3b8', padding: 8 }}>—</div>
      )}
      <ExpressionFields node={node} workflowId={workflowId} upstreamNodeId={upstreamNodeId} onEvaluate={onEvaluate} />
    </div>
  );
}

function ExpressionFields({ node, workflowId, upstreamNodeId, onEvaluate }: {
  node: CanvasNode; workflowId: string; upstreamNodeId?: string | null;
  onEvaluate(expression: string, context: Record<string, unknown>): Promise<string | null>;
}) {
  const exprFields = Object.entries(node.config ?? {})
    .filter(([, v]) => typeof v === 'string' && /{{/.test(v as string))
    .slice(0, 3);

  if (exprFields.length === 0) return null;

  return (
    <div style={{ marginTop: 10, borderTop: '1px dashed #e2e8f0', paddingTop: 8 }}>
      {exprFields.map(([field, value]) => (
        <ExpressionPreview
          key={field}
          label={field}
          expression={String(value)}
          context={previewContextFor(workflowId, node, upstreamNodeId)}
          onEvaluate={onEvaluate}
        />
      ))}
    </div>
  );
}

function OptionsTab({ node }: { node: CanvasNode }) {
  const set = (patch: Partial<CanvasNode>) => { Object.assign(node, patch); };
  const label = (text: string) => <div style={{ fontSize: 11, color: '#64748b', marginBottom: 2 }}>{text}</div>;
  return (
    <div style={{ padding: 10, display: 'grid', gap: 10 }}>
      <div>
        {label('itemMode')}
        <SelectBox items={ITEM_MODES} defaultValue={node.itemMode ?? 'allItems'}
          onValueChanged={(e) => set({ itemMode: e.value })} />
      </div>
      <div>
        {label('onError')}
        <SelectBox items={ON_ERROR} defaultValue={node.onError ?? 'stopWorkflow'}
          onValueChanged={(e) => set({ onError: e.value })} />
      </div>
      <div>
        {label('activation')}
        <SelectBox items={ACTIVATION} defaultValue={node.activation ?? 'any'}
          onValueChanged={(e) => set({ activation: e.value })} />
      </div>
      <div>
        {label('missingBranchPolicy')}
        <SelectBox items={MISSING} defaultValue={node.missingBranchPolicy ?? 'wait'}
          onValueChanged={(e) => set({ missingBranchPolicy: e.value })} />
      </div>
      <CheckBox text="executeOnce" defaultValue={!!node.executeOnce} onValueChanged={(e) => set({ executeOnce: e.value })} />
      <CheckBox text="checkpoint" defaultValue={node.checkpoint !== false} onValueChanged={(e) => set({ checkpoint: e.value })} />
      <TextBox placeholder="idempotencyKey (выражение)" defaultValue={node.idempotencyKey ?? ''}
        onValueChanged={(e) => set({ idempotencyKey: e.value || undefined })} />
      <TextBox placeholder="group (ExecutionGroup)" defaultValue={node.group ?? ''}
        onValueChanged={(e) => set({ group: e.value || undefined })} />
    </div>
  );
}

function PinTab({ node, workflowId }: { node: CanvasNode; workflowId: string }) {
  const [value, setValue] = useState<string>(() => JSON.stringify(loadNodePin(workflowId, node.id), null, 2));
  useEffect(() => { setValue(JSON.stringify(loadNodePin(workflowId, node.id), null, 2)); }, [node.id, workflowId]);

  return (
    <div style={{ padding: 10 }}>
      <div style={{ fontSize: 11, color: '#64748b', marginBottom: 6 }}>{t('ed.pin.note')}</div>
      <TextArea defaultValue={value} height={220} onValueChanged={(e) => setValue(e.value ?? '')} />
      <button
        style={{ marginTop: 8, border: '1px solid #cbd5e1', background: '#f8fafc', borderRadius: 6, padding: '6px 14px', cursor: 'pointer' }}
        onClick={() => {
          try {
            const parsed = JSON.parse(value || '{}');
            saveNodePin(workflowId, node.id, parsed);
          } catch {
            /* некорректный JSON не сохраняется */
          }
        }}
      >
        {t('ed.save')}
      </button>
    </div>
  );
}

function pinKey(workflowId: string) { return `ff:pin:${workflowId}`; }

function loadNodePin(workflowId: string, nodeId: string): unknown {
  try {
    const all = JSON.parse(window.localStorage.getItem(pinKey(workflowId)) ?? '{}');
    return (all as Record<string, unknown>)[nodeId] ?? {};
  } catch {
    return {};
  }
}

function saveNodePin(workflowId: string, nodeId: string, value: unknown) {
  try {
    const all = JSON.parse(window.localStorage.getItem(pinKey(workflowId)) ?? '{}');
    (all as Record<string, unknown>)[nodeId] = value;
    window.localStorage.setItem(pinKey(workflowId), JSON.stringify(all));
  } catch {
    /* noop */
  }
}
