import { useCallback, useEffect, useState } from 'react';
import { api, auth, ApiFailure } from './api';
import type { Whoami } from './types';
import Dashboard from './components/Dashboard';
import RolesMatrix from './components/RolesMatrix';
import Users from './components/Users';

type Tab = 'dashboard' | 'roles' | 'users';

const TABS: { id: Tab; label: string }[] = [
  { id: 'dashboard', label: 'Обзор' },
  { id: 'roles', label: 'Роли и доступы §13' },
  { id: 'users', label: 'Пользователи Keycloak' },
];

// FlowForge Admin Panel (M7, ADR-0008): оболочка + OIDC-вход.
// none-режим: панель открыта (dev-паритет M0–M6); keycloak — вход через /admin/login.
export default function App() {
  const [tab, setTab] = useState<Tab>('dashboard');
  const [who, setWho] = useState<Whoami | null>(null);
  const [fatal, setFatal] = useState<string | null>(null);

  useEffect(() => {
    api.whoami()
      .then(setWho)
      .catch((e: unknown) =>
        setFatal(e instanceof ApiFailure ? `${e.code}: ${e.detail ?? ''}` : String(e)),
      );
  }, []);

  const reloadWho = useCallback(() => {
    api.whoami().then(setWho).catch(() => undefined);
  }, []);

  if (fatal)
    return (
      <div className="login-screen">
        <div className="logo">
          Flow<span className="ff">Forge</span>
        </div>
        <div className="notice error">Панель недоступна: {fatal}</div>
      </div>
    );

  if (who === null) return <div className="empty">Загрузка…</div>;

  // keycloak-режим без сессии — экран входа (дальше пускаем только после OIDC)
  if (!who.authenticated && who.mode === 'keycloak')
    return (
      <div className="login-screen">
        <div className="logo">
          Flow<span className="ff">Forge</span>
        </div>
        <div>Панель управления платформой — вход через Keycloak</div>
        <button className="primary" onClick={auth.login}>
          Войти (OIDC)
        </button>
        {who.note && <div className="muted">{who.note}</div>}
      </div>
    );

  const modeBadge =
    who.mode === 'keycloak'
      ? <span className="badge blue">keycloak</span>
      : <span className="badge amber">dev: none</span>;

  return (
    <div className="app">
      <header className="topbar">
        <span className="brand">
          Flow<span className="ff">Forge</span> — панель управления
        </span>
        {modeBadge}
        <span className="spacer" />
        <span className="userbox">
          {who.authenticated ? (
            <>
              <span className="login">{who.login}</span>
              <span className="roles">
                {who.roles.map((r) => (
                  <span key={r} className="badge gray">{r}</span>
                ))}
              </span>
              <button className="ghost" onClick={auth.logout}>Выйти</button>
            </>
          ) : (
            <span className="muted">dev-режим: панель открыта (AdminPanel:Mode=none)</span>
          )}
        </span>
      </header>

      {who.mode === 'none' && (
        <div className="content" style={{ paddingBottom: 0 }}>
          <div className="notice warn">
            dev-режим: Gateway и панель без Keycloak (Authentication:Mode=none / AdminPanel:Mode=none) —
            поверхность открыта, как в M0–M6. Для прод-конфигурации см. admin/README.md.
          </div>
        </div>
      )}

      <nav className="tabs">
        {TABS.map(({ id, label }) => (
          <button
            key={id}
            className={`tab${tab === id ? ' active' : ''}`}
            onClick={() => setTab(id)}
          >
            {label}
          </button>
        ))}
      </nav>

      <main className="content">
        {tab === 'dashboard' && <Dashboard mode={who.mode} />}
        {tab === 'roles' && <RolesMatrix onChanged={reloadWho} />}
        {tab === 'users' && <Users />}
      </main>
    </div>
  );
}
