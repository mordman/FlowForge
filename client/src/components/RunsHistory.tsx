// История запусков (§6): GET /api/v1/runs — dxDataGrid, фильтры (сценарий/статус),
// пагинация серверная, детальный просмотр (RunPanel).
import React, { useCallback, useEffect, useState } from 'react';
import DataGrid, { Column, Paging, Pager, FilterRow } from 'devextreme-react/data-grid';
import SelectBox from 'devextreme-react/select-box';
import { t } from '../i18n';
import { useApp } from './App';
import RunPanel from './RunPanel';
import type { RunSummary, WorkflowListItem } from '../api/types';

const STATUSES = ['Pending', 'Running', 'Succeeded', 'Failed', 'Cancelled', 'Paused'];

interface Props {
  onOpenWorkflow(id: string): void;
}

export default function RunsHistory({ onOpenWorkflow }: Props) {
  const { api } = useApp();
  const [rows, setRows] = useState<RunSummary[]>([]);
  const [total, setTotal] = useState(0);
  const [page, setPage] = useState(1);
  const [status, setStatus] = useState<string | null>(null);
  const [workflows, setWorkflows] = useState<WorkflowListItem[]>([]);
  const [workflowId, setWorkflowId] = useState<string | null>(null);
  const [selectedRun, setSelectedRun] = useState<string | null>(null);

  useEffect(() => { void api.listWorkflows().then(setWorkflows).catch(() => undefined); }, [api]);

  const load = useCallback(async () => {
    try {
      const data = await api.listRuns({
        workflowId: workflowId ?? undefined,
        status: status ?? undefined,
        page,
        pageSize: 25,
      });
      setRows(data.items);
      setTotal(data.total);
    } catch {
      setRows([]);
    }
  }, [api, workflowId, status, page]);

  useEffect(() => { void load(); }, [load]);

  const statusColor = (s: string) =>
    s === 'Succeeded' ? '#16a34a' : s === 'Failed' ? '#dc2626' : s === 'Running' ? '#0284c7' : '#64748b';

  return (
    <div style={{ padding: 16 }}>
      <h3 style={{ marginTop: 0 }}>{t('run.history')}</h3>
      <div style={{ display: 'flex', gap: 10, marginBottom: 10, flexWrap: 'wrap' }}>
        <SelectBox items={[{ id: null, name: t('run.filter.all') }, ...workflows.map((w) => ({ id: w.id, name: w.name }))]}
          displayExpr="name" valueExpr="id" value={workflowId}
          onValueChanged={(e) => { setWorkflowId(e.value); setPage(1); }}
          placeholder={t('run.workflow')} width={220} />
        <SelectBox items={[t('run.filter.all'), ...STATUSES]}
          value={status ?? t('run.filter.all')}
          onValueChanged={(e) => { setStatus(e.value === t('run.filter.all') ? null : e.value); setPage(1); }}
          width={160} />
        <span style={{ alignSelf: 'center', color: '#64748b', fontSize: 12 }}>total: {total}</span>
      </div>
      <DataGrid<RunSummary>
        dataSource={rows}
        keyExpr="runId"
        showBorders
        hoverStateEnabled
        wordWrapEnabled
        onRowDblClick={(e) => setSelectedRun(e.data.runId)}
      >
        <FilterRow visible={false} />
        <Paging defaultPageSize={15} />
        <Pager visible showPageSizeSelector allowedPageSizes={[10, 25, 50]} />
        <Column dataField="runId" caption={t('run.id')} cellRender={(cell) => (
          <a href="#" onClick={(e) => { e.preventDefault(); setSelectedRun(cell.text); }} style={{ color: '#0284c7' }}>{cell.text}</a>
        )} />
        <Column dataField="workflowId" caption={t('run.workflow')} cellRender={(cell) => (
          <a href="#" onClick={(e) => { e.preventDefault(); onOpenWorkflow(cell.text); }} style={{ color: '#0284c7' }}>{cell.text}</a>
        )} />
        <Column dataField="workflowName" caption={t('wf.name')} />
        <Column dataField="status" caption={t('run.status')} width={110} cellRender={(cell) => (
          <span style={{ background: statusColor(cell.text), color: 'white', padding: '2px 10px', borderRadius: 10, fontSize: 11 }}>{cell.text}</span>
        )} />
        <Column dataField="startedAt" caption={t('run.started')} width={160}
                cellRender={(c) => new Date(c.text).toLocaleString()} />
        <Column dataField="nodesTotal" caption={t('run.nodes')} width={80}
                cellRender={(c) => `${c.data.nodesSucceeded}/${c.data.nodesTotal}${c.data.nodesFailed ? ` ⚠${c.data.nodesFailed}` : ''}`} />
        <Column dataField="error" caption={t('run.error')} />
      </DataGrid>
      {rows.length === 0 && <div style={{ color: '#64748b', marginTop: 8 }}>{t('run.empty')}</div>}

      {selectedRun && (
        <div style={{ position: 'fixed', left: 0, right: 0, bottom: 0, zIndex: 50, boxShadow: '0 -4px 24px rgba(0,0,0,.12)' }}>
          <RunPanel runId={selectedRun} onClose={() => setSelectedRun(null)}
                    onReRun={() => undefined} />
        </div>
      )}
    </div>
  );
}
