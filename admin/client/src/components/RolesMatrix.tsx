import { useCallback, useEffect, useMemo, useState } from 'react';
import { api, ApiFailure } from '../api';
import type { BlockGroupInfo, RoleAccessPolicy, RolesResponse } from '../types';
import {
  CAPABILITY_FLAGS,
  blockListToText,
  emptyPolicy,
  normalizePolicy,
  parseBlockList,
  roleNameValid,
  toggleGroup,
} from '../policy';

// Матрица ролей §13 (M7, ADR-0008): список политик слева, редактор справа.
// PUT/DELETE идут через прокси панели на Gateway /api/v1/admin/roles —
// Gateway остаётся единственным писателем role_access (ADR-0008).

interface Draft extends RoleAccessPolicy {
  draftBlocks: string;     // текстовое поле: разрешённые отдельные блоки
  draftDenied: string;     // текстовое поле: deny-блоки
}

const toDraft = (p: RoleAccessPolicy): Draft => ({
  ...p,
  allowedBlocks: [],
  deniedBlocks: [],
  draftBlocks: blockListToText(p.allowedBlocks),
  draftDenied: blockListToText(p.deniedBlocks),
});

const fromDraft = (d: Draft): RoleAccessPolicy =>
  normalizePolicy({
    ...d,
    allowedBlocks: parseBlockList(d.draftBlocks),
    deniedBlocks: parseBlockList(d.draftDenied),
  });

export default function RolesMatrix({ onChanged }: { onChanged: () => void }) {
  const [data, setData] = useState<RolesResponse | null>(null);
  const [counts, setCounts] = useState<BlockGroupInfo[]>([]);
  const [selected, setSelected] = useState<string | null>(null);
  const [draft, setDraft] = useState<Draft | null>(null);
  const [busy, setBusy] = useState(false);
  const [notice, setNotice] = useState<{ kind: 'ok' | 'error' | 'info'; text: string } | null>(null);
  const [newRole, setNewRole] = useState('');

  const reload = useCallback(async (keepRole?: string) => {
    try {
      const [roles, groups] = await Promise.all([api.roles(), api.blockGroups()]);
      setData(roles);
      setCounts(groups);
      const role = keepRole && roles.roles.some((p) => p.role === keepRole)
        ? keepRole
        : (roles.roles[0]?.role ?? null);
      setSelected(role);
      const current = roles.roles.find((p) => p.role === role);
      setDraft(current ? toDraft(current) : null);
      setNotice(null);
    } catch (e) {
      const f = e instanceof ApiFailure ? e : null;
      setNotice({ kind: 'error', text: f ? `Gateway: ${f.code}${f.detail ? ` — ${f.detail}` : ''}` : String(e) });
    }
  }, []);

  useEffect(() => { void reload(); }, [reload]);

  const select = (p: RoleAccessPolicy) => {
    setSelected(p.role);
    setDraft(toDraft(p));
    setNotice(null);
  };

  const save = async () => {
    if (!draft) return;
    setBusy(true);
    setNotice(null);
    try {
      await api.saveRole(fromDraft(draft));
      setNotice({ kind: 'ok', text: `Политика «${draft.role}» сохранена (кеш политик Gateway инвалидирован)` });
      await reload(draft.role);
      onChanged();
    } catch (e) {
      const f = e instanceof ApiFailure ? e : null;
      setNotice({
        kind: 'error',
        text: f
          ? `${f.code}${f.detail ? ` — ${f.detail}` : ''}${f.body.unknownGroups ? ` (неизвестные группы: ${f.body.unknownGroups.join(', ')})` : ''}`
          : String(e),
      });
    } finally {
      setBusy(false);
    }
  };

  const remove = async () => {
    if (!selected) return;
    if (!window.confirm(`Удалить политику роли «${selected}»? Роль Keycloak останется — её пользователи потеряют доступы (закрытый мир).`))
      return;
    setBusy(true);
    try {
      await api.deleteRole(selected);
      setNotice({ kind: 'ok', text: `Политика «${selected}» удалена` });
      await reload();
    } catch (e) {
      const f = e instanceof ApiFailure ? e : null;
      setNotice({ kind: 'error', text: f ? `${f.code}: ${f.detail ?? ''}` : String(e) });
    } finally {
      setBusy(false);
    }
  };

  const createRole = async () => {
    if (!roleNameValid(newRole)) {
      setNotice({ kind: 'error', text: `Имя роли «${newRole}» невалидно: строчные латиница/цифры/дефис, 2–32 символа (совпадает с именем роли Keycloak)` });
      return;
    }
    const exists = data?.roles.some((p) => p.role === newRole);
    if (exists) {
      setNotice({ kind: 'error', text: `Роль «${newRole}» уже есть в списке` });
      return;
    }
    setSelected(newRole);
    setDraft(toDraft(emptyPolicy(newRole)));
    setNotice({ kind: 'info', text: `Черновик политики «${newRole}»: закрытый мир — всё запрещено. Настройте группы/права и сохраните (PUT создаёт политику).` });
  };

  const update = (patch: Partial<Draft>) => setDraft((d) => (d ? { ...d, ...patch } : d));

  const groupCount = useMemo(
    () => new Map(counts.map((g) => [g.code.toLowerCase(), g.blocks])),
    [counts],
  );

  if (!data) return <div className="empty">Загрузка политик…</div>;

  const isNew = draft !== null && !data.roles.some((p) => p.role === draft.role);

  return (
    <div className="roles-layout">
      <aside className="card">
        <h3>Роли ({data.roles.length}) · хранилище: {data.storage}</h3>
        {data.roles.map((p) => (
          <button
            key={p.role}
            className={`role-item${selected === p.role ? ' selected' : ''}`}
            onClick={() => select(p)}
          >
            <span className={`badge ${p.allowAllBlocks ? 'green' : 'gray'}`}>
              {p.allowAllBlocks ? 'ALL' : String(p.allowedGroups.length || '0').padStart(2, '0')}
            </span>
            {p.role}
            {p.canManageRoles && <span className="lock" title="управляет ролями">★</span>}
          </button>
        ))}
        <hr className="divider" />
        <div className="field">
          <label>Новая роль (имя роли Keycloak)</label>
          <input
            type="text"
            placeholder="напр. qa-automation"
            value={newRole}
            onChange={(e) => setNewRole(e.target.value)}
          />
        </div>
        <button className="primary" style={{ width: '100%' }} onClick={() => void createRole()}>
          + Создать политику
        </button>
      </aside>

      <section className="card">
        {!draft ? (
          <div className="empty">Выберите роль слева или создайте новую</div>
        ) : (
          <>
            <div className="toolbar">
              <h3 style={{ margin: 0, flexGrow: 1 }}>
                Политика роли <code className="inline">{draft.role}</code>
                {isNew && <span className="badge amber" style={{ marginLeft: 8 }}>черновик</span>}
              </h3>
              <button className="primary" disabled={busy} onClick={() => void save()}>Сохранить</button>
              {!isNew && <button className="danger" disabled={busy} onClick={() => void remove()}>Удалить</button>}
            </div>

            {notice && <div className={`notice ${notice.kind}`}>{notice.text}</div>}

            <div className="field">
              <label>Описание</label>
              <textarea
                value={draft.description}
                onChange={(e) => update({ description: e.target.value })}
                placeholder="назначение роли — видно только в панели"
              />
            </div>

            <div className="field">
              <label>Возможности платформы (§13)</label>
              {CAPABILITY_FLAGS.map(({ key, label }) => (
                <label key={key} className="check">
                  <input
                    type="checkbox"
                    checked={draft[key]}
                    onChange={(e) => update({ [key]: e.target.checked } as Partial<Draft>)}
                  />
                  {label}
                </label>
              ))}
            </div>

            <hr className="divider" />

            <div className="field">
              <label className="check" style={{ marginBottom: 0 }}>
                <input
                  type="checkbox"
                  checked={draft.allowAllBlocks}
                  onChange={(e) => update({ allowAllBlocks: e.target.checked })}
                />
                Все блоки каталога (AllowAllBlocks)
                <span className="hint">— приоритетнее групп; deny-блоки всё равно запрещают</span>
              </label>
            </div>

            <div className="field">
              <label>Разрешённые группы блоков ({draft.allowedGroups.length})</label>
              <div className="groups-grid">
                {data.groups.map((g) => {
                  const on = draft.allowedGroups.some(
                    (x) => x.toLowerCase() === g.code.toLowerCase(),
                  );
                  return (
                    <label key={g.code} className="check">
                      <input
                        type="checkbox"
                        checked={on}
                        onChange={() =>
                          update({ allowedGroups: toggleGroup(draft.allowedGroups, g.code) })
                        }
                      />
                      <span className="badge gray">{g.code}</span>
                      <span>
                        {g.title}
                        <span className="muted"> · {groupCount.get(g.code.toLowerCase()) ?? 0}</span>
                      </span>
                    </label>
                  );
                })}
              </div>
            </div>

            <div className="grid cols-2" style={{ marginTop: 12 }}>
              <div className="field">
                <label>Разрешённые отдельные блоки (CSV)</label>
                <input
                  type="text"
                  placeholder="FS.ReadFile, LLM.Chat, …"
                  value={draft.draftBlocks}
                  onChange={(e) => update({ draftBlocks: e.target.value })}
                />
                <span className="hint">TypeId блоков поверх групп; дубли и регистр нормализуются</span>
              </div>
              <div className="field">
                <label>Запрещённые блоки — deny (CSV)</label>
                <input
                  type="text"
                  placeholder="HW.Motor, …"
                  value={draft.draftDenied}
                  onChange={(e) => update({ draftDenied: e.target.value })}
                />
                <span className="hint">deny-приоритет: запрещает даже при AllowAllBlocks</span>
              </div>
            </div>

            <div className="muted">
              Модель §13: эффективные права пользователя — объединение политик его ролей (union);
              deny-блок приоритетнее любого разрешения; роль без политики — закрытый мир (всё запрещено).
              Имя роли совпадает с realm-ролью Keycloak (ADR-0008).
            </div>
          </>
        )}
      </section>
    </div>
  );
}
