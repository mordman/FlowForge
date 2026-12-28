import { useEffect, useState } from 'react';
import { api, ApiFailure } from '../api';
import type {
  BlockGroupInfo,
  GatewayWhoami,
  PlatformSettings,
  RolesResponse,
} from '../types';

// Обзор платформы (M7): настройки без секретов, группы каталога со счётчиками,
// состояние хранилища политик, эффективные права текущего пользователя на Gateway.

interface State {
  settings: PlatformSettings | null;
  groups: BlockGroupInfo[] | null;
  roles: RolesResponse | null;
  gw: GatewayWhoami | null;
  error: string | null;
}

const STORAGE_LABELS: Record<string, string> = {
  db: 'БД (role_access)',
  seed: 'сид дефолтов (пустая таблица)',
  fallback: 'дефолты в памяти (старая схема БД)',
};

export default function Dashboard({ mode }: { mode: string }) {
  const [state, setState] = useState<State>({
    settings: null, groups: null, roles: null, gw: null, error: null,
  });

  useEffect(() => {
    let cancelled = false;
    Promise.all([
      api.settings().catch((e: unknown) => e),
      api.blockGroups().catch((e: unknown) => e),
      api.roles().catch((e: unknown) => e),
      api.gatewayWhoami().catch((e: unknown) => e),
    ]).then(([settings, groups, roles, gw]) => {
      if (cancelled) return;
      const failed = [settings, groups, roles, gw].find(
        (r) => r instanceof ApiFailure,
      ) as ApiFailure | undefined;
      setState({
        settings: settings instanceof ApiFailure ? null : (settings as PlatformSettings),
        groups: groups instanceof ApiFailure ? null : (groups as BlockGroupInfo[]),
        roles: roles instanceof ApiFailure ? null : (roles as RolesResponse),
        gw: gw instanceof ApiFailure ? null : (gw as GatewayWhoami),
        error: failed ? `${failed.code}: ${failed.detail ?? ''}` : null,
      });
    });
    return () => { cancelled = true; };
  }, []);

  if (state.error) return <div className="notice error">Gateway недоступен: {state.error}</div>;
  if (!state.settings || !state.groups || !state.roles) return <div className="empty">Загрузка…</div>;

  const { settings, groups, roles } = state;
  const totalBlocks = groups.reduce((sum, g) => sum + g.blocks, 0);

  return (
    <div className="grid cols-2">
      <section className="card">
        <h3>Платформа</h3>
        <dl className="kv">
          <dt>Режим аутентификации</dt>
          <dd><span className={`badge ${settings.authenticationMode === 'none' ? 'amber' : 'blue'}`}>{settings.authenticationMode}</span></dd>
          <dt>Keycloak (issuer)</dt>
          <dd>{settings.keycloakAuthority ?? <span className="muted">— (none)</span>}</dd>
          <dt>Провайдер персистентности</dt>
          <dd><code className="inline">{settings.provider}</code></dd>
          <dt>Окружение</dt>
          <dd>{settings.environment}</dd>
          <dt>Тенант</dt>
          <dd>{settings.tenantId}</dd>
          <dt>Режим HW</dt>
          <dd>{settings.hardwareMode}</dd>
          <dt>CORS (AllowedOrigins)</dt>
          <dd>{settings.cors ?? <span className="muted">любые (dev)</span>}</dd>
          <dt>Политики ролей</dt>
          <dd>
            <span className={`badge ${roles.storage === 'db' ? 'green' : 'amber'}`}>{roles.storage}</span>{' '}
            {STORAGE_LABELS[roles.storage] ?? roles.storage} · {roles.roles.length} ролей
          </dd>
        </dl>
      </section>

      <section className="card">
        <h3>Права текущего пользователя (Gateway, §13)</h3>
        {state.gw?.authenticated ? (
          <>
            <div className="userbox" style={{ marginBottom: 12 }}>
              <span className="login">{state.gw.login}</span>
              <span className="roles">
                {(state.gw.roles ?? []).map((r) => <span key={r} className="badge gray">{r}</span>)}
              </span>
            </div>
            <dl className="kv">
              <dt>Редактирование сценариев</dt>
              <dd>{state.gw.permissions?.canEditWorkflows ? <span className="badge green">да</span> : <span className="badge red">нет</span>}</dd>
              <dt>Запуск сценариев</dt>
              <dd>{state.gw.permissions?.canRunWorkflows ? <span className="badge green">да</span> : <span className="badge red">нет</span>}</dd>
              <dt>Управление кредами</dt>
              <dd>{state.gw.permissions?.canManageCredentials ? <span className="badge green">да</span> : <span className="badge red">нет</span>}</dd>
              <dt>Управление ролями</dt>
              <dd>{state.gw.permissions?.canManageRoles ? <span className="badge green">да</span> : <span className="badge red">нет</span>}</dd>
              <dt>Блоки</dt>
              <dd>
                {state.gw.blockAccess?.allowAllBlocks
                  ? <span className="badge green">все группы</span>
                  : <>
                      {(state.gw.blockAccess?.allowedGroups ?? []).map((g) =>
                        <span key={g} className="badge blue">{g}</span>)}
                      {state.gw.blockAccess?.deniedBlocks?.length ? (
                        <span className="badge red">deny: {state.gw.blockAccess.deniedBlocks.join(', ')}</span>
                      ) : null}
                      {!(state.gw.blockAccess?.allowedGroups ?? []).length ? (
                        <span className="muted">— (закрытый мир)</span>
                      ) : null}
                    </>}
              </dd>
            </dl>
          </>
        ) : (
          <div className="notice info">
            {mode === 'none'
              ? 'Gateway в режиме none — пользователь анонимен: полный каталог и dev-поведение M0–M6 (гварды не применяются).'
              : 'Сессия Gateway не аутентифицирована (прокси не перенёс токен?) — см. admin/README.md, раздел «Диагностика».'}
          </div>
        )}
      </section>

      <section className="card" style={{ gridColumn: '1 / -1' }}>
        <h3>Группы каталога блоков ({totalBlocks} блоков / {groups.length} групп)</h3>
        <div className="groups-grid">
          {groups.map((g) => (
            <div key={g.code} className="check" style={{ cursor: 'default' }}>
              <span className="badge gray" style={{ minWidth: 46, textAlign: 'center' }}>{g.code}</span>
              <span>
                {g.title}
                <span className="muted"> · {g.blocks}</span>
              </span>
            </div>
          ))}
        </div>
        <hr className="divider" />
        <div className="muted">
          Матрица доступа ролей к этим группам — вкладка «Роли и доступы §13» (deny-приоритет,
          объединение политик ролей пользователя, закрытый мир — см. ADR-0008).
        </div>
      </section>
    </div>
  );
}
