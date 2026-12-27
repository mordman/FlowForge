// Pin data (§6 «Режим Тест с закреплёнными данными»): сэмпл items по узлам,
// хранится клиентски (localStorage), подставляется ТОЛЬКО в тестовые превью
// и просмотр выходов узлов — прод-запуски не затрагивает.
import type { DslNode } from '../api/types';

export interface PinnedItem {
  json: Record<string, unknown>;
}

const key = (workflowId: string) => `ff:pin:${workflowId}`;
const AUTO_PIN_KEY = (workflowId: string) => `ff:pin-auto:${workflowId}`;

export function loadPinData(workflowId: string): Record<string, PinnedItem[]> {
  try {
    const raw = window.localStorage.getItem(key(workflowId));
    return raw ? JSON.parse(raw) : {};
  } catch {
    return {};
  }
}

export function savePinData(workflowId: string, data: Record<string, PinnedItem[]>) {
  window.localStorage.setItem(key(workflowId), JSON.stringify(data));
}

export function clearPinData(workflowId: string) {
  try {
    window.localStorage.removeItem(key(workflowId));
  } catch {
    /* noop */
  }
}

// Автопин: результаты узлов последнего тест-запуска (используются как
// входные сэмплы для превью выражений последующих узлов — как в n8n).
export function loadAutoPin(workflowId: string): Record<string, PinnedItem[]> {
  try {
    const raw = window.localStorage.getItem(AUTO_PIN_KEY(workflowId));
    return raw ? JSON.parse(raw) : {};
  } catch {
    return {};
  }
}

export function saveAutoPin(workflowId: string, data: Record<string, PinnedItem[]>) {
  try {
    window.localStorage.setItem(AUTO_PIN_KEY(workflowId), JSON.stringify(data));
  } catch {
    /* noop */
  }
}

// Контекст предпросмотра выражения узла: pin узла → иначе авто-pin узла → {}
export function previewContextFor(
  workflowId: string,
  node: DslNode,
  upstream?: string | null,
): Record<string, unknown> {
  const manual = loadPinData(workflowId)[node.id]?.[0]?.json;
  if (manual) return manual;
  if (upstream) {
    const auto = loadAutoPin(workflowId)[upstream]?.[0]?.json;
    if (auto) return auto;
  }
  return {};
}
