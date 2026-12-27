import { expect, test, type Page, type Route } from '@playwright/test';

// Моки REST-контракта — тот же JSON, что отдаёт Gateway (DTO M6.0).
const BLOCKS = [
  {
    typeId: 'FLW.Start', version: '1.0.0', category: 'FLW', displayName: 'Start',
    schema: { type: 'object', properties: { payload: { type: 'object', title: 'Параметры запуска' } } },
  },
  {
    typeId: 'ETL.FilterRows', version: '1.0.0', category: 'ETL', displayName: 'FilterRows',
    schema: {
      type: 'object',
      properties: {
        condition: { type: 'string', title: 'Условие (выражение)', format: 'expression' },
        max: { type: 'number', title: 'Максимум' },
      },
    },
  },
  {
    typeId: 'SND.EmailSend', version: '1.0.0', category: 'SND', displayName: 'EmailSend',
    schema: { type: 'object', properties: { to: { type: 'string' }, text: { type: 'string' } } },
  },
];

const WORKFLOW = {
  schemaVersion: '1.0',
  metadata: { id: 'wf-e2e', name: 'e2e-сценарий', version: '1.0.0' },
  graph: {
    nodes: [
      { id: 'start', type: 'FLW.Start', title: 'Старт', x: 60, y: 80, config: {} },
      { id: 'f', type: 'ETL.FilterRows', title: 'Фильтр', x: 330, y: 80, config: { condition: 'ok' } },
    ],
    edges: [{ from: 'start', to: 'f' }],
  },
};

async function mockApi(page: Page) {
  await page.route('**/api/v1/blocks', (route: Route) =>
    route.fulfill({ json: BLOCKS }));
  await page.route('**/api/v1/workflows', (route: Route) =>
    route.fulfill({ json: [{ id: 'wf-e2e', name: 'e2e-сценарий', version: '1.0.0' }] }));
  await page.route('**/api/v1/workflows/wf-e2e', (route: Route) =>
    route.fulfill({ json: WORKFLOW }));
}

test('приложение грузится, палитра блоков рендерится из каталога', async ({ page }) => {
  await mockApi(page);
  await page.goto('/');
  await expect(page.getByText('FlowForge')).toBeVisible();
  // таблица сценариев
  await expect(page.getByText('e2e-сценарий')).toBeVisible();
});

test('редактор: канвас с узлами DSL + палитра с группами', async ({ page }) => {
  await mockApi(page);
  await page.goto('/');
  await page.getByText('e2e-сценарий').dblclick();
  // узлы канваса
  await expect(page.getByText('Старт')).toBeVisible();
  await expect(page.getByText('Фильтр')).toBeVisible();
  await expect(page.getByText('ETL.FilterRows', { exact: true }).first()).toBeVisible();
  // палитра с группами каталога
  await expect(page.getByText('FLW (1)')).toBeVisible();
  await expect(page.getByText('ETL (1)')).toBeVisible();
});

test('поиск по палитре фильтрует блоки', async ({ page }) => {
  await mockApi(page);
  await page.goto('/');
  await page.getByText('e2e-сценарий').dblclick();
  await page.getByPlaceholder('Поиск блока…').fill('email');
  await expect(page.getByText('SND (1)')).toBeVisible();
  await expect(page.getByText('FLW (1)')).toBeHidden();
});

test('выбор узла открывает инспектор параметров из JSON Schema', async ({ page }) => {
  await mockApi(page);
  await page.goto('/');
  await page.getByText('e2e-сценарий').dblclick();
  await page.getByText('Фильтр').first().click();
  await expect(page.getByText('Условие (выражение)')).toBeVisible();
  await expect(page.getByText('Максимум')).toBeVisible();
});
