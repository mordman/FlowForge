// Оболочка приложения: сайдбар-навигация (dxList) + топбар (dxToolbar).
// Страницы: Сценарии / Редактор / Запуски / Креды / Вебхуки / Настройки.
import React, { useCallback, useEffect, useMemo, useState } from 'react';
import List from 'devextreme-react/list';
import Toolbar, { Item as ToolbarItem } from 'devextreme-react/toolbar';

import { t, setLang, getLang } from '../i18n';
import { loadSettings, saveSettings, type ClientSettings } from '../state/settings';
import { FlowForgeApi } from '../api/client';
import { RunsHubClient } from '../api/signalr';
import { initDevExtremeLicense } from '../devexpress-license';

import WorkflowsList from './WorkflowsList';
import EditorPage from './EditorPage';
import RunsHistory from './RunsHistory';
import CredentialsPage from './CredentialsPage';
import WebhooksPage from './WebhooksPage';
import SettingsPage from './SettingsPage';

type Page = 'workflows' | 'editor' | 'runs' | 'credentials' | 'webhooks' | 'settings';

export interface AppContextValue {
  api: FlowForgeApi;
  settings: ClientSettings;
  hub: RunsHubClient;
  openWorkflow(id: string): void;
}

export const AppContext = React.createContext<AppContextValue | null>(null);
export function useApp(): AppContextValue {
  const ctx = React.useContext(AppContext);
  if (!ctx) throw new Error('AppContext is not available');
  return ctx;
}

export default function App() {
  const [settings, setSettings] = useState<ClientSettings>(() => loadSettings());
  const [page, setPage] = useState<Page>('workflows');
  const [editingId, setEditingId] = useState<string | null>(null);
  const [lang, setLangState] = useState(getLang());

  useEffect(() => { initDevExtremeLicense(); }, []);

  const api = useMemo(
    () => new FlowForgeApi({ baseUrl: settings.serverUrl, token: settings.token }),
    [settings.serverUrl, settings.token],
  );
  const hub = useMemo(() => new RunsHubClient(settings.serverUrl), [settings.serverUrl]);

  const openWorkflow = useCallback((id: string) => {
    setEditingId(id);
    setPage('editor');
  }, []);

  const appContext = useMemo(() => ({ api, settings, hub, openWorkflow }), [api, settings, hub, openWorkflow]);

  const applySettings = useCallback((next: ClientSettings) => {
    saveSettings(next);
    window.location.reload();
  }, []);

  const navItems = [
    { id: 'workflows', text: t('nav.workflows'), icon: 'diagram' },
    { id: 'runs', text: t('nav.runs'), icon: 'field-run' },
    { id: 'credentials', text: t('nav.credentials'), icon: 'key' },
    { id: 'webhooks', text: t('nav.webhooks'), icon: 'link' },
    { id: 'settings', text: t('nav.settings'), icon: 'preferences' },
  ];

  return (
    <AppContext.Provider value={appContext}>
      <div style={{ height: '100vh', display: 'flex', flexDirection: 'column' }}>
        <div style={{ display: 'flex', borderBottom: '1px solid #e2e8f0', alignItems: 'center', height: 44, background: '#fff' }}>
          <button onClick={() => { setLang(lang === 'ru' ? 'en' : 'ru'); setLangState(lang === 'ru' ? 'en' : 'ru'); }}
                  style={{ marginLeft: 10, border: 'none', background: '#f1f5f9', borderRadius: 6, padding: '4px 10px', cursor: 'pointer', fontSize: 12 }}>
            {lang.toUpperCase()}
          </button>
          <div style={{ marginLeft: 10, fontSize: 14 }}>
            <b>{t('app.title')}</b> <span style={{ color: '#64748b' }}>· {t('app.subtitle')}</span>
          </div>
        </div>
        <div style={{ flex: 1, minHeight: 0, display: 'flex' }}>
          <div style={{ width: 210, borderRight: '1px solid #e2e8f0', background: '#fff', overflow: 'auto' }}>
            <List
              items={navItems}
              selectedItemKeys={[page]}
              onItemClick={(e) => { const item = e.itemData; if (item && item.id) { setPage(item.id as Page); } }}
              height="100%"
            />
          </div>
          <div style={{ flex: 1, minWidth: 0, overflow: 'auto', background: '#f8fafc' }}>
            {page === 'workflows' && <WorkflowsList onOpen={openWorkflow} />}
            {page === 'editor' && editingId && <EditorPage workflowId={editingId} onBack={() => setPage('workflows')} />}
            {page === 'runs' && <RunsHistory onOpenWorkflow={openWorkflow} />}
            {page === 'credentials' && <CredentialsPage />}
            {page === 'webhooks' && <WebhooksPage />}
            {page === 'settings' && <SettingsPage settings={settings} onSave={applySettings} />}
          </div>
        </div>
      </div>
    </AppContext.Provider>
  );
}
