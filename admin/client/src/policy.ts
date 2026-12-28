import type { RoleAccessPolicy } from './types';

// Чистая логика редактора политик §13 — зеркалит правила сервера (RbacAdmin.cs):
// имя роли ^[a-z0-9][a-z0-9-]{1,31}$, группы без дублей (case-insensitive),
// deny-приоритет над allow (подсказка в UI; исполнение — на Gateway).

/** Валидное имя роли (совпадает с regex сервера PUT /admin/roles/{role}). */
export const ROLE_NAME_RE = /^[a-z0-9][a-z0-9-]{1,31}$/;

export function roleNameValid(name: string): boolean {
  return ROLE_NAME_RE.test((name ?? '').trim());
}

/** Разбор CSV/списка из текстового поля блоков: trim, пустые — вон, дубли (без регистра) — вон. */
export function parseBlockList(input: string): string[] {
  const parts = (input ?? '')
    .split(/[\s,;]+/)
    .map((s) => s.trim())
    .filter((s) => s.length > 0);
  const seen = new Set<string>();
  return parts.filter((s) => {
    const key = s.toLowerCase();
    if (seen.has(key)) return false;
    seen.add(key);
    return true;
  });
}

/** Список → текст для поля ввода. */
export function blockListToText(list: string[] | undefined): string {
  return (list ?? []).join(', ');
}

/** Переключить группу в наборе (без регистра — как сервер сравнивает группы). */
export function toggleGroup(groups: readonly string[], code: string): string[] {
  const exists = groups.some((g) => g.toLowerCase() === code.toLowerCase());
  if (exists)
    return groups.filter((g) => g.toLowerCase() !== code.toLowerCase());
  return [...groups, code];
}

/** Нормализация политики перед PUT: trim + дедуп (case-insensitive) всех коллекций. */
export function normalizePolicy(policy: RoleAccessPolicy): RoleAccessPolicy {
  const dedup = (xs: readonly string[]): string[] => {
    const seen = new Set<string>();
    return xs
      .map((x) => x.trim())
      .filter((x) => {
        if (!x) return false;
        const key = x.toLowerCase();
        if (seen.has(key)) return false;
        seen.add(key);
        return true;
      });
  };
  return {
    ...policy,
    role: policy.role.trim(),
    description: policy.description ?? '',
    allowedGroups: dedup(policy.allowedGroups ?? []),
    allowedBlocks: dedup(policy.allowedBlocks ?? []),
    deniedBlocks: dedup(policy.deniedBlocks ?? []),
  };
}

/** Ключи-подписи capability-флагов (§13) для чекбоксов редактора. */
export const CAPABILITY_FLAGS = [
  { key: 'canEditWorkflows', label: 'Редактирование сценариев' },
  { key: 'canRunWorkflows', label: 'Запуск сценариев' },
  { key: 'canManageCredentials', label: 'Управление кредами' },
  { key: 'canManageRoles', label: 'Управление ролями' },
] as const;

export type CapabilityKey = (typeof CAPABILITY_FLAGS)[number]['key'];

/** Дефолтная пустая политика новой роли: закрытый мир — всё выключено. */
export function emptyPolicy(role: string): RoleAccessPolicy {
  return {
    role,
    description: '',
    allowAllBlocks: false,
    allowedGroups: [],
    allowedBlocks: [],
    deniedBlocks: [],
    canEditWorkflows: false,
    canRunWorkflows: false,
    canManageCredentials: false,
    canManageRoles: false,
  };
}
