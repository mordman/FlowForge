// Список сценариев (§6): dxDataGrid — создать/открыть/импорт/экспорт/удаление.
import React, { useCallback, useEffect, useState } from 'react';
import DataGrid, { Column, Paging, Pager, Button as GridButton } from 'devextreme-react/data-grid';
import Button from 'devextreme-react/button';
import { t } from '../i18n';
import { useApp } from './App';
import type { WorkflowListItem, WorkflowDsl } from '../api/types';

export default function WorkflowsList({ onOpen }: { onOpen: (id: string) => void }) {
  const { api } = useApp();
  const [rows, setRows] = useState<WorkflowListItem[]>([]);
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);

  const refresh = useCallback(async () => {
    setBusy(true);
    try {
      setRows(await api.listWorkflows());
      setError(null);
    } catch (e) {
      setError(t('err.network'));
    } finally {
      setBusy(false);
    }
  }, [api]);

  useEffect(() => { void refresh(); }, [refresh]);

  const createWorkflow = async () => {
    const name = window.prompt(t('wf.name'), `wf-${Date.now().toString(36)}`);
    if (!name) return;
    const id = name.trim().toLowerCase().replace(/\s+/g, '-').replace(/[^a-z0-9._-]/g, '');
    const dsl: WorkflowDsl = {
      schemaVersion: '1.0',
      metadata: { id, name, version: '1.0.0' },
      graph: { nodes: [], edges: [] },
    };
    try {
      await api.createWorkflow(dsl);
      onOpen(id);
    } catch (e) {
      setError(`${t('err.unknown')}: ${(e as Error).message}`);
    }
  };

  const importDsl = async () => {
    const text = window.prompt('DSL JSON');
    if (!text) return;
    try {
      const dsl = JSON.parse(text) as WorkflowDsl;
      const exists = rows.some((r) => r.id === dsl.metadata.id);
      if (exists) {
        await api.updateWorkflow(dsl.metadata.id, dsl);
      } else {
        await api.createWorkflow(dsl);
      }
      await refresh();
    } catch (e) {
      setError(`${t('err.unknown')}: ${(e as Error).message}`);
    }
  };

  const exportWorkflow = async (id: string) => {
    const dsl = await api.exportWorkflow(id);
    const blob = new Blob([JSON.stringify(dsl, null, 2)], { type: 'application/json' });
    const url = URL.createObjectURL(blob);
    const a = document.createElement('a');
    a.href = url;
    a.download = `${id}.workflow.json`;
    a.click();
    URL.revokeObjectURL(url);
  };

  const status = (e: { component?: { selectedRowsData?: Array<{ id: string }> } }) => {
    return (e.component?.selectedRowsData?.[0]?.id ?? '') as string;
  };

  return (
    <div style={{ padding: 16 }}>
      <div style={{ display: 'flex', gap: 8, marginBottom: 12 }}>
        <Button text={t('wf.new')} icon="plus" type="default" onClick={createWorkflow} />
        <Button text={t('wf.import')} icon="import" onClick={importDsl} />
        <Button text={t('wf.delete')} icon="refresh" onClick={() => void refresh()} />
      </div>
      {error && <div style={{ color: '#dc2626', marginBottom: 8 }}>{error}</div>}
      <DataGrid<WorkflowListItem>
        dataSource={rows}
        keyExpr="id"
        showBorders
        columnAutoWidth
        hoverStateEnabled
        onRowDblClick={(e) => onOpen(e.data.id)}
      >
        <Paging defaultPageSize={15} />
        <Pager visible showPageSizeSelector allowedPageSizes={[10, 15, 30]} />
        <Column dataField="id" caption={t('wf.id')} />
        <Column dataField="name" caption={t('wf.name')} />
        <Column dataField="version" caption={t('wf.version')} width={90} />
        <Column type="buttons" width={200} caption="">
          <GridButton icon="edit" hint={t('wf.edit')} onClick={(e: { row?: { data: WorkflowListItem } }) => onOpen(e.row!.data.id)} />
          <GridButton icon="export" hint={t('wf.export')} onClick={(e: { row?: { data: WorkflowListItem } }) => void exportWorkflow(e.row!.data.id)} />
        </Column>
      </DataGrid>
      {rows.length === 0 && !busy && <div style={{ color: '#64748b', marginTop: 8 }}>{t('wf.none')}</div>}
    </div>
  );
}
