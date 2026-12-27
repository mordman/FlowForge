// DevExtreme license (§15 ТЗ): ключ подставляется без правок кода.
// 1) сборка: VITE_DEVEXTREME_LICENSE=xxx npm run build
// 2) рантайм: window.localStorage['ff:dx-license'] = 'xxx' (Настройки → «Ключ DevExtreme»)
// 3) dev: файл client/.env.local со строкой VITE_DEVEXTREME_LICENSE=xxx
// Без ключа библиотека работает (trial-водяной знак) — лицензия добавляется позже.

type DxGlobal = { config?: (opts: Record<string, unknown>) => void };

function applyLicense(license?: string) {
  if (!license) return;
  const dx = (window as unknown as { DevExpress?: DxGlobal }).DevExpress;
  dx?.config?.({ license });
}

export function initDevExtremeLicense() {
  // 1) build-time
  applyLicense(import.meta.env.VITE_DEVEXTREME_LICENSE as string | undefined);
  // 2) runtime (localStorage — позволяет ввести ключ без пересборки)
  try {
    const stored = window.localStorage.getItem('ff:dx-license');
    if (stored) applyLicense(stored);
  } catch {
    /* localStorage недоступен — ключ только через env */
  }
}
