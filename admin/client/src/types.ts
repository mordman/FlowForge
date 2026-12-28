// FlowForge Admin Panel (M7, ADR-0008) — контракты API панели.
// Форма полей соответствует camelCase-сериализации сервера (System.Text.Json Web defaults).

/** GET /admin/api/whoami — текущий пользователь панели + режим. */
export interface Whoami {
  authenticated: boolean;
  mode: string;               // none | keycloak
  login: string | null;
  roles: string[];
  note?: string;
}

/** Политика доступа роли к блокам и операциям платформы (§13, RbacAdmin.cs). */
export interface RoleAccessPolicy {
  role: string;
  description: string;
  allowAllBlocks: boolean;
  allowedGroups: string[];
  allowedBlocks: string[];
  deniedBlocks: string[];
  canEditWorkflows: boolean;
  canRunWorkflows: boolean;
  canManageCredentials: boolean;
  canManageRoles: boolean;
}

/** Справочник групп каталога блоков (registry, §5). */
export interface GroupRef {
  code: string;
  title: string;
}

/** GET admin/roles (через прокси) — политики + состояние хранилища. */
export interface RolesResponse {
  storage: 'db' | 'seed' | 'fallback';
  groups: GroupRef[];
  roles: RoleAccessPolicy[];
}

/** GET admin/block-groups — группы каталога со счётчиком блоков. */
export interface BlockGroupInfo {
  code: string;
  title: string;
  blocks: number;
}

/** GET admin/settings — настройки платформы (без секретов). */
export interface PlatformSettings {
  authenticationMode: string;
  keycloakAuthority: string | null;
  provider: string;
  environment: string;
  hardwareMode: string;
  tenantId: string;
  cors: string | null;
}

/** GET /admin/api/keycloak/users — пользователь realm с realm-ролями. */
export interface KeycloakUser {
  id: string;
  username: string;
  email: string | null;
  enabled: boolean;
  roles: string[];
}

/** GET auth/whoami Gateway (через прокси) — эффективные права текущего пользователя. */
export interface GatewayWhoami {
  authenticated: boolean;
  mode: string;
  login?: string;
  roles?: string[];
  permissions?: {
    canEditWorkflows: boolean;
    canRunWorkflows: boolean;
    canManageCredentials: boolean;
    canManageRoles: boolean;
  };
  blockAccess?: {
    allowAllBlocks: boolean;
    allowedGroups: string[];
    deniedBlocks: string[];
  };
}

/** Тело ошибки API (именованные контракты ошибок Gateway: RBAC_*, KEYCLOAK_NOT_CONFIGURED…). */
export interface ApiErrorBody {
  error?: string;
  message?: string;
  unknownGroups?: string[];
}
