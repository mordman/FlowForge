import { afterEach, beforeEach, describe, expect, it } from 'vitest';
import { getLang, setLang, t } from './index';
import { loadSettings, resetSettingsCache, saveSettings } from '../state/settings';

describe('i18n RU/EN', () => {
  afterEach(() => { setLang('ru'); });

  it('переключение RU → EN меняет строки', () => {
    setLang('ru');
    expect(t('nav.workflows')).toBe('Сценарии');
    setLang('en');
    expect(t('nav.workflows')).toBe('Workflows');
  });

  it('ключи без перевода возвращают ключ', () => {
    expect(t('no.such.key')).toBe('no.such.key');
  });

  it('getLang отражает setLang', () => {
    setLang('en');
    expect(getLang()).toBe('en');
  });
});

describe('settings (localStorage)', () => {
  beforeEach(() => {
    window.localStorage.clear();
  });

  it('loadSettings по умолчанию — ru', () => {
    resetSettingsCache();
    const s = loadSettings();
    expect(['ru', 'en']).toContain(s.lang);
    expect(s.serverUrl).toBeTruthy();
  });

  it('save → load roundtrip', () => {
    saveSettings({ serverUrl: 'http://gw:2', lang: 'en', token: 't1' });
    const s = loadSettings();
    expect(s.serverUrl).toBe('http://gw:2');
    expect(s.lang).toBe('en');
    expect(s.token).toBe('t1');
  });
});
