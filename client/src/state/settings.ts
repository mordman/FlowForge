// Настройки клиента: адрес Gateway, язык, токен, DevExtreme-ключ.
// B10 (аудит 2026-12-29): токен больше не в localStorage («ff:settings» жил вечно, без
// истечения и без очистки по 401 — кража через XSS была бессрочной). Теперь токен — в
// sessionStorage (умирает вместе с вкладкой) + кеш в памяти; по 401 API-слой зовёт clearToken().
// Полное решение — httpOnly-cookie на сервере; sessionStorage — сужение окна компрометации.
export interface ClientSettings {
  serverUrl: string;
  lang: 'ru' | 'en';
  token?: string;
}

const STORAGE_KEY = 'ff:settings';   // serverUrl/lang — некритичная часть, остаётся в localStorage
const TOKEN_KEY = 'ff:token';        // токен — sessionStorage + память

const DEFAULTS: ClientSettings = {
  serverUrl: typeof window === 'undefined' ? 'http://localhost:5000' : window.location.origin,
  lang: 'ru',
};

let cachedToken: string | null = null;

export function loadSettings(): ClientSettings {
  try {
    const raw = window.localStorage.getItem(STORAGE_KEY);
    const parsed = raw ? (JSON.parse(raw) as Partial<ClientSettings>) : {};
    return {
      serverUrl: parsed.serverUrl || DEFAULTS.serverUrl,
      lang: parsed.lang === 'en' ? 'en' : 'ru',
      token: readToken(),
    };
  } catch {
    return { ...DEFAULTS, token: readToken() };
  }
}

export function saveSettings(settings: ClientSettings) {
  try {
    window.localStorage.setItem(STORAGE_KEY, JSON.stringify({
      serverUrl: settings.serverUrl,
      lang: settings.lang,
    }));   // B10: токен в localStorage не пишется
  } catch {
    /* noop */
  }
  writeToken(settings.token);
}

/// B10: очистка протухшего токена — дергается API-слоем на 401.
export function clearToken() {
  writeToken(undefined);
}

function readToken(): string | undefined {
  if (cachedToken === null) {
    try {
      cachedToken = window.sessionStorage.getItem(TOKEN_KEY);
    } catch {
      cachedToken = '';
    }
  }
  return cachedToken ?? undefined;
}

function writeToken(token: string | undefined) {
  cachedToken = token ?? '';
  try {
    if (token) window.sessionStorage.setItem(TOKEN_KEY, token);
    else window.sessionStorage.removeItem(TOKEN_KEY);
  } catch {
    /* noop */
  }
}

// «Сброс» между тестами
export function resetSettingsCache() {
  try {
    window.localStorage.removeItem(STORAGE_KEY);
    window.sessionStorage.removeItem(TOKEN_KEY);
  } catch {
    /* noop */
  }
  cachedToken = null;
}
