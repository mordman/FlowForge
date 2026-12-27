// Вебхуки (§18-27): список маршрутов + test/prod URL с копированием.
import React, { useCallback, useEffect, useState } from 'react';
import DataGrid, { Column } from 'devextreme-react/data-grid';
import Button from 'devextreme-react/button';
import { t } from '../i18n';
import { useApp } from './App';
import type { WebhookRouteDto } from '../api/types';

export default function WebhooksPage() {
  const { api, settings } = useApp();
  const [rows, setRows] = useState<WebhookRouteDto[]>([]);
  const [error, setError] = useState<string | null>(null);

  const refresh = useCallback(async () => {
    try {
      setRows(await api.listWebhookRoutes());
      setError(null);
    } catch {
      setError(t('err.network'));
    }
  }, [api]);

  useEffect(() => { void refresh(); }, [refresh]);

  const copy = (text: string) => { void navigator.clipboard.writeText(text); };

  return (
    <div style={{ padding: 16 }}>
      <h3 style={{ marginTop: 0 }}>{t('hooks.title')}</h3>
      {error && <div style={{ color: '#dc2626', marginBottom: 8 }}>{error}</div>}
      <DataGrid<WebhookRouteDto> dataSource={rows} keyExpr="route" showBorders columnAutoWidth>
        <Column dataField="route" caption={t('hooks.route')} />
        <Column dataField="workflowId" caption={t('run.workflow')} />
        <Column dataField="nodeId" caption="node" />
        <Column dataField="method" caption={t('hooks.method')} width={90} />
        <Column dataField="responseMode" caption={t('hooks.mode')} width={130} />
        <Column caption={t('hooks.testUrl')} cellRender={(cell) => (
          <div style={{ display: 'flex', gap: 4, alignItems: 'center' }}>
            <code style={{ fontSize: 11 }}>{settings.serverUrl}/api/v1/webhooks/test/{cell.data.route}</code>
            <Button icon="copy" stylingMode="text" hint={t('hooks.copy')} onClick={() => copy(`${settings.serverUrl}/api/v1/webhooks/test/${cell.data.route}`)} />
          </div>
        )} />
        <Column caption={t('hooks.prodUrl')} cellRender={(cell) => (
          <div style={{ display: 'flex', gap: 4, alignItems: 'center' }}>
            <code style={{ fontSize: 11 }}>{settings.serverUrl}/api/v1/webhooks/{cell.data.route}</code>
            <Button icon="copy" stylingMode="text" hint={t('hooks.copy')} onClick={() => copy(`${settings.serverUrl}/api/v1/webhooks/${cell.data.route}`)} />
          </div>
        )} />
      </DataGrid>
      {rows.length === 0 && <div style={{ color: '#64748b', marginTop: 8 }}>{t('hooks.none')}</div>}
    </div>
  );
}
