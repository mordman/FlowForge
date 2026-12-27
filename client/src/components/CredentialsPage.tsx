// Креды (§7 write-only): список метаданных + создание/обновление (PUT /credentials/{id}).
// Чтение значений невозможно by design: GET возвращает только метаданные.
import React, { useCallback, useEffect, useState } from 'react';
import DataGrid, { Column, Paging } from 'devextreme-react/data-grid';
import TextBox from 'devextreme-react/text-box';
import SelectBox from 'devextreme-react/select-box';
import TextArea from 'devextreme-react/text-area';
import Button from 'devextreme-react/button';
import { t } from '../i18n';
import { useApp } from './App';
import type { CredentialDescriptor } from '../api/types';

const KINDS = ['basic', 'header', 'apiKey', 'oauth2-client-credentials', 'oauth2-auth-code', 'jwt', 'certificate', 'custom'];

export default function CredentialsPage() {
  const { api } = useApp();
  const [rows, setRows] = useState<CredentialDescriptor[]>([]);
  const [newId, setNewId] = useState('');
  const [kind, setKind] = useState('basic');
  const [fields, setFields] = useState('{\n  "username": "",\n  "password": ""\n}');
  const [message, setMessage] = useState<string | null>(null);

  const refresh = useCallback(async () => {
    try {
      setRows(await api.listCredentials());
    } catch {
      setRows([]);
    }
  }, [api]);

  useEffect(() => { void refresh(); }, [refresh]);

  const upsert = async () => {
    if (!newId.trim()) return;
    let parsed: Record<string, string>;
    try {
      parsed = JSON.parse(fields);
    } catch {
      setMessage(`${t('err.unknown')}: JSON полей некорректен`);
      return;
    }
    try {
      await api.upsertCredential(newId.trim(), kind, parsed);
      setMessage(`${t('creds.upsert')}: OK`);
      setNewId('');
      await refresh();
    } catch (e) {
      setMessage(`${t('err.unknown')}: ${(e as Error).message}`);
    }
  };

  return (
    <div style={{ padding: 16 }}>
      <h3 style={{ marginTop: 0 }}>{t('creds.title')}</h3>
      <div style={{ fontSize: 12, color: '#64748b', marginBottom: 10 }}>{t('creds.note')}</div>

      <DataGrid<CredentialDescriptor> dataSource={rows} keyExpr="id" showBorders columnAutoWidth>
        <Paging defaultPageSize={15} />
        <Column dataField="id" caption={t('creds.id')} />
        <Column dataField="kind" caption={t('creds.kind')} />
        <Column dataField="updatedAt" caption={t('creds.updated')} />
      </DataGrid>

      <div style={{ display: 'flex', flexDirection: 'column', gap: 8, marginTop: 16, maxWidth: 480 }}>
        <TextBox value={newId} onValueChanged={(e) => setNewId(e.value ?? '')} placeholder={t('creds.id')} />
        <SelectBox items={KINDS} value={kind} onValueChanged={(e) => setKind(e.value)} />
        <TextArea value={fields} height={140} onValueChanged={(e) => setFields(e.value ?? '')} placeholder={t('creds.fields')} />
        <Button text={t('creds.upsert')} type="default" onClick={() => void upsert()} />
        {message && <div style={{ fontSize: 12, color: '#0284c7' }}>{message}</div>}
      </div>
    </div>
  );
}
