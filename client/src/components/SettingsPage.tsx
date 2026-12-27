// Настройки клиента: адрес сервера, язык, Bearer-токен, ключ DevExtreme (§6 RU/EN, §15).
import React, { useState } from 'react';
import TextBox from 'devextreme-react/text-box';
import Button from 'devextreme-react/button';
import { t } from '../i18n';
import type { ClientSettings } from '../state/settings';

interface Props {
  settings: ClientSettings;
  onSave(next: ClientSettings): void;
}

export default function SettingsPage({ settings, onSave }: Props) {
  const [serverUrl, setServerUrl] = useState(settings.serverUrl);
  const [lang, setLang] = useState(settings.lang);
  const [token, setToken] = useState(settings.token ?? '');
  const [dxLicense, setDxLicense] = useState('');

  const save = () => {
    try {
      window.localStorage.setItem('ff:dx-license', dxLicense);
    } catch { /* noop */ }
    onSave({ serverUrl, lang, token: token || undefined });
  };

  const row = (label: string, node: React.ReactNode) => (
    <label style={{ display: 'grid', gap: 4, marginBottom: 12, maxWidth: 480, fontSize: 12, color: '#334155' }}>
      <b>{label}</b>
      {node}
    </label>
  );

  return (
    <div style={{ padding: 16 }}>
      <h3 style={{ marginTop: 0 }}>{t('nav.settings')}</h3>
      {row(t('set.server'), <TextBox value={serverUrl} onValueChanged={(e) => setServerUrl(e.value ?? '')} />)}
      {row(t('set.lang'), (
        <select value={lang} onChange={(e) => setLang(e.target.value as 'ru' | 'en')}
                style={{ padding: 8, borderRadius: 6, border: '1px solid #cbd5e1' }}>
          <option value="ru">Русский</option>
          <option value="en">English</option>
        </select>
      ))}
      {row(t('set.token'), <TextBox mode="password" value={token} onValueChanged={(e) => setToken(e.value ?? '')} />)}
      {row(`${t('set.dxLicense')} — ${t('set.dxLicense.note')}`, (
        <TextBox value={dxLicense} onValueChanged={(e) => setDxLicense(e.value ?? '')} placeholder="…" />
      ))}
      <Button text={t('set.save')} type="default" onClick={save} />
    </div>
  );
}
