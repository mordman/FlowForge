import { defineConfig } from '@playwright/test';

// e2e-смоук клиента (§6): UI поднимается, каталог блоков рендерится из
// /api/v1/blocks (route-mock), палитра ищет блоки, канвас создаёт узел.
// Запуск: cd client && npx playwright install chromium && npx playwright test
export default defineConfig({
  testDir: '.',
  timeout: 60_000,
  use: {
    baseURL: 'http://127.0.0.1:4173',   // vite preview
  },
  webServer: {
    command: 'npm run preview -- --port 4173',
    url: 'http://127.0.0.1:4173',
    reuseExistingServer: true,
    timeout: 30_000,
  },
  reporter: [['list']],
});
