import { useCallback, useEffect, useState } from 'react';
import { api, ApiFailure } from '../api';
import type { KeycloakUser, RoleAccessPolicy } from '../types';

// Пользователи realm Keycloak и их realm-роли (M7, ADR-0008).
// Сервисная учётка панели (AdminPanel:Keycloak:AdminClientId/Secret, право manage-users) —
// без неё сервер панели отвечает 501 KEYCLOAK_NOT_CONFIGURED (fail-safe, не fail-open).

const PLATFORM_ROLES = ['admin', 'developer', 'integrator', 'analyst', 'viewer'];

export default function Users() {
  const [users, setUsers] = useState<KeycloakUser[] | null>(null);
  const [roles, setRoles] = useState<RoleAccessPolicy[]>([]);
  const [notConfigured, setNotConfigured] = useState<string | null>(null);
  const [notice, setNotice] = useState<{ kind: 'ok' | 'error'; text: string } | null>(null);
  const [busyKey, setBusyKey] = useState<string | null>(null);
  const [selectedRole, setSelectedRole] = useState(PLATFORM_ROLES[0]);

  const reload = useCallback(async () => {
    setNotConfigured(null);
    try {
      const [list, policies] = await Promise.all([
        api.keycloakUsers(),
        api.roles().then((r) => r.roles).catch(() => [] as RoleAccessPolicy[]),
      ]);
      setUsers(list);
      setRoles(policies);
    } catch (e) {
      if (e instanceof ApiFailure && e.status === 501) {
        setNotConfigured(e.detail ?? 'сервисная учётка Keycloak не настроена');
        setUsers([]);
      } else {
        const f = e instanceof ApiFailure ? e : null;
        setNotice({ kind: 'error', text: f ? `${f.code}: ${f.detail ?? ''}` : String(e) });
      }
    }
  }, []);

  useEffect(() => { void reload(); }, [reload]);

  const act = async (user: KeycloakUser, role: string, assign: boolean) => {
    setBusyKey(`${user.id}:${role}`);
    setNotice(null);
    try {
      if (assign) await api.assignRole(user.id, role);
      else await api.removeRole(user.id, role);
      setNotice({ kind: 'ok', text: `${assign ? 'Назначена' : 'Снята'} роль ${role} — ${user.username}` });
      await reload();
    } catch (e) {
      const f = e instanceof ApiFailure ? e : null;
      setNotice({ kind: 'error', text: f ? `${f.code}: ${f.detail ?? ''}` : String(e) });
    } finally {
      setBusyKey(null);
    }
  };

  const assignable = Array.from(
    new Set([
      ...PLATFORM_ROLES,
      ...roles.map((p) => p.role).filter((r) => !PLATFORM_ROLES.includes(r)),
    ]),
  );

  if (notConfigured)
    return (
      <div className="notice warn">
        Keycloak Admin REST не настроен (501 KEYCLOAK_NOT_CONFIGURED): {notConfigured}
        {'\n'}Задайте AdminPanel:Keycloak:AdminClientId/AdminClientSecret (клиент с правом manage-users)
        и перезапустите admin/server. На dev-стенде Keycloak с готовым realm —
        docker compose -f deploy/docker-compose.yml --profile security up -d (см. admin/README.md).
      </div>
    );

  return (
    <>
      {notice && <div className={`notice ${notice.kind}`}>{notice.text}</div>}

      <div className="card">
        <h3>Пользователи realm ({users?.length ?? 0}) и назначение ролей</h3>
        {users === null ? (
          <div className="empty">Загрузка…</div>
        ) : users.length === 0 ? (
          <div className="empty">Пользователей не найдено (realm пуст)</div>
        ) : (
          <>
            <div className="toolbar">
              <label className="muted" style={{ marginRight: 8 }}>Роль для назначения:</label>
              <select
                value={selectedRole}
                onChange={(e) => setSelectedRole(e.target.value)}
                style={{ width: 'auto' }}
              >
                {assignable.map((r) => (
                  <option key={r} value={r}>{r}</option>
                ))}
              </select>
              <span className="muted">
                выбирается из платформенных ролей §13 и ролей, у которых есть политика (вкладка «Роли и доступы §13»)
              </span>
            </div>

            <table>
              <thead>
                <tr>
                  <th>Пользователь</th>
                  <th>Email</th>
                  <th>Активен</th>
                  <th>Realm-роли</th>
                  <th style={{ width: 200 }}>Действия</th>
                </tr>
              </thead>
              <tbody>
                {users.map((u) => {
                  const has = u.roles.includes(selectedRole);
                  return (
                    <tr key={u.id}>
                      <td><strong>{u.username}</strong></td>
                      <td>{u.email ?? <span className="muted">—</span>}</td>
                      <td>{u.enabled
                        ? <span className="badge green">да</span>
                        : <span className="badge red">нет</span>}</td>
                      <td>
                        {u.roles.length === 0
                          ? <span className="muted">— (закрытый мир: без политик всё запрещено)</span>
                          : u.roles.map((r) => (
                              <span key={r} className="badge blue" style={{ marginRight: 4 }}>{r}</span>
                            ))}
                      </td>
                      <td>
                        <button
                          className={has ? 'danger' : 'primary'}
                          disabled={busyKey === `${u.id}:${selectedRole}`}
                          onClick={() => void act(u, selectedRole, !has)}
                        >
                          {has ? `Снять ${selectedRole}` : `Назначить ${selectedRole}`}
                        </button>
                      </td>
                    </tr>
                  );
                })}
              </tbody>
            </table>

            <div className="muted" style={{ marginTop: 12 }}>
              Роли realm из реестра §13: admin · developer · integrator · analyst · viewer.
              Политики доступа этих ролей к блокам — вкладка «Роли и доступы §13»
              (Gateway — единственный писатель role_access, ADR-0008).
            </div>
          </>
        )}
      </div>
    </>
  );
}
