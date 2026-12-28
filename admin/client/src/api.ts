import type {
  ApiErrorBody,
  BlockGroupInfo,
  GatewayWhoami,
  KeycloakUser,
  PlatformSettings,
  RoleAccessPolicy,
  RolesResponse,
  Whoami,
} from './types';

// API-клиент панели (M7, ADR-0008). Всё ходит в тот же origin:
//   /admin/api/*          — собственные эндпоинты панели (whoami, keycloak)
//   /admin/api/gateway/*  — прокси на Gateway /api/v1/* с переносом access-токена
// Ошибки — типизированные (code + status), UI показывает именованные контракты Gateway.

/** Ошибка API: HTTP-статус + именованный код (RBAC_EDIT_DENIED, KEYCLOAK_NOT_CONFIGURED…). */
export class ApiFailure extends Error {
  constructor(
    readonly status: number,
    readonly code: string,
    readonly detail?: string,
    readonly body: ApiErrorBody = {},
  ) {
    super(detail ? `${code}: ${detail}` : code);
  }
}

async function request<T>(url: string, init?: RequestInit): Promise<T> {
  const response = await fetch(url, init);
  const text = await response.text();
  let body: unknown = null;
  if (text) {
    try {
      body = JSON.parse(text);
    } catch {
      body = { error: `HTTP ${response.status}`, message: text.slice(0, 300) };
    }
  }
  if (!response.ok) {
    const err = (body ?? {}) as ApiErrorBody;
    throw new ApiFailure(
      response.status,
      err.error ?? `HTTP_${response.status}`,
      err.message,
      err,
    );
  }
  return body as T;
}

const jsonInit = (method: string, payload: unknown): RequestInit => ({
  method,
  headers: { 'Content-Type': 'application/json' },
  body: JSON.stringify(payload),
});

export const api = {
  /** Текущий пользователь панели + режим (none | keycloak). */
  whoami: (): Promise<Whoami> => request('/admin/api/whoami'),

  /** Эффективные права пользователя на Gateway (§13: union политик ролей). */
  gatewayWhoami: (): Promise<GatewayWhoami> =>
    request('/admin/api/gateway/auth/whoami'),

  /** Политики всех ролей + справочник групп + состояние хранилища. */
  roles: (): Promise<RolesResponse> =>
    request('/admin/api/gateway/admin/roles'),

  /** Каталог групп со счётчиками блоков (для матрицы доступов). */
  blockGroups: (): Promise<BlockGroupInfo[]> =>
    request('/admin/api/gateway/admin/block-groups'),

  /** Настройки платформы без секретов. */
  settings: (): Promise<PlatformSettings> =>
    request('/admin/api/gateway/admin/settings'),

  /** Создание/обновление политики роли (валидация имени/групп — на сервере). */
  saveRole: (policy: RoleAccessPolicy): Promise<{ role: string; saved: boolean }> =>
    request(`/admin/api/gateway/admin/roles/${encodeURIComponent(policy.role)}`, jsonInit('PUT', policy)),

  /** Удаление политики (роль Keycloak остаётся — пользователь с ней теряет доступы). */
  deleteRole: (role: string): Promise<{ role: string; deleted: boolean }> =>
    request(`/admin/api/gateway/admin/roles/${encodeURIComponent(role)}`, { method: 'DELETE' }),

  /** Пользователи realm с realm-ролями (501 KEYCLOAK_NOT_CONFIGURED — если нет сервисной учётки). */
  keycloakUsers: (): Promise<KeycloakUser[]> =>
    request('/admin/api/keycloak/users'),

  /** Назначить realm-роль пользователю. */
  assignRole: (userId: string, role: string): Promise<unknown> =>
    request(`/admin/api/keycloak/users/${encodeURIComponent(userId)}/roles/${encodeURIComponent(role)}`, { method: 'POST' }),

  /** Снять realm-роль у пользователя. */
  removeRole: (userId: string, role: string): Promise<unknown> =>
    request(`/admin/api/keycloak/users/${encodeURIComponent(userId)}/roles/${encodeURIComponent(role)}`, { method: 'DELETE' }),
};

/** OIDC-вход/выход — навигацией (эндпоинты admin/server, не JSON). */
export const auth = {
  login: (): void => { window.location.href = '/admin/login'; },
  logout: (): void => { window.location.href = '/admin/logout'; },
};
