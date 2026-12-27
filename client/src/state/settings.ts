// Настройки клиента (localStorage): адрес Gateway, язык, токен, DevExtreme-ключ.
export interface ClientSettings {
  serverUrl: string;
  lang: 'ru' | 'en';
  token?: string;
}

const STORAGE_KEY = 'ff:settings';

const DEFAULTS: ClientSettings = {
  serverUrl: typeof window === 'undefined' ? 'http://localhost:5000' : window.location.origin,
  lang: 'ru',
};

export function loadSettings(): ClientSettings {
  try {
    const raw = window.localStorage.getItem(STORAGE_KEY);
    if (!raw) return { ...DEFAULTS };
    const parsed = JSON.parse(raw) as Partial<ClientSettings>;
    return {
      serverUrl: parsed.serverUrl || DEFAULTS.serverUrl,
      lang: parsed.lang === 'en' ? 'en' : 'ru',
      token: parsed.token || undefined,
    };
  } catch {
    return { ...DEFAULTS };
  }
}

export function saveSettings(settings: ClientSettings) {
  window.localStorage.setItem(STORAGE_KEY, JSON.stringify({
    serverUrl: settings.serverUrl,
    lang: settings.lang,
    token: settings.token ?? '',
  }));
}

// «Сброс» между тестами
export function resetSettingsCache() {
  try {
    window.localStorage.removeItem(STORAGE_KEY);
  } catch {
    /* noop */
  }
}
