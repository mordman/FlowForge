// Панель запуска (§6 «Просмотр запуска»): статусы узлов, выходы, события;
// cancel; авто-подписка SignalR /hubs/runs (live).
import React, { useEffect, useState } from 'react';
import Tabs, { Item as TabItem } from 'devextreme-react/tab-panel';
import { t } from '../i18n';
import { useApp } from './App';
import type { RunResponse } from '../api/types';

interface Props {
  runId: string;
  onClose(): void;
  onReRun(): void;
}

const TERMINAL = ['Succeeded', 'Failed', 'Cancelled'];

export default function RunPanel({ runId, onClose, onReRun }: Props) {
  const { api, hub } = useApp();
  const [state, setState] = useState<RunResponse | null>(null);
  const [tab, setTab] = useState(0);
  const [error, setError] = useState<string | null>(null);

  useEffect(() => {
    let disposed = false;
    let unsubscribe: (() => void) | undefined;

    const poll = async () => {
      try {
        const s = await api.getRun(runId);
        if (!disposed) setState(s);
      } catch (e) {
        if (!disposed) setError((e as Error).message);
      }
    };
    void poll();

    void (async () => {
      try {
        unsubscribe = await hub.subscribe(runId, () => { void poll(); });
      } catch {
        /* SignalR недоступен — остаётся поллинг ниже */
      }
    })();

    const timer = setInterval(() => { void poll(); }, 1500);
    return () => { disposed = true; clearInterval(timer); unsubscribe?.(); };
  }, [api, hub, runId]);

  if (!state && !error) return <div style={{ padding: 8, borderTop: '1px solid #e2e8f0' }}>…</div>;

  const statusColor = state && state.status === 'Succeeded' ? '#16a34a'
    : state && state.status === 'Failed' ? '#dc2626' : state && state.status === 'Running' ? '#0284c7' : '#64748b';

  return (
    <div style={{ borderTop: '1px solid #e2e8f0', background: 'white', height: 260, display: 'flex', flexDirection: 'column' }}>
      <div style={{ display: 'flex', alignItems: 'center', gap: 10, padding: '6px 10px', borderBottom: '1px solid #e2e8f0' }}>
        <span style={{ fontWeight: 700 }}>{t('run.title')}</span>
        <code>{runId}</code>
        <span style={{ background: statusColor, color: 'white', padding: '2px 10px', borderRadius: 10, fontSize: 11 }}>
          {state?.status ?? '…'}
        </span>
        {state?.error && <span style={{ color: '#dc2626', fontSize: 12 }}>{state.error}</span>}
        <div style={{ flex: 1 }} />
        {state && !TERMINAL.includes(state.status) && (
          <button onClick={() => void api.cancelRun(runId)} style={{ border: '1px solid #cbd5e1', borderRadius: 6, padding: '3px 10px', cursor: 'pointer' }}>
            {t('run.cancel')}
          </button>
        )}
        {state?.status === 'Paused' && (
          <button onClick={() => void api.resumeRun(runId)} style={{ border: '1px solid #cbd5e1', borderRadius: 6, padding: '3px 10px', cursor: 'pointer' }}>
            {t('run.resume')}
          </button>
        )}
        <button onClick={onReRun} style={{ border: '1px solid #cbd5e1', borderRadius: 6, padding: '3px 10px', cursor: 'pointer' }}>↻ {t('ed.run')}</button>
        <button onClick={onClose} style={{ border: '1px solid #cbd5e1', borderRadius: 6, padding: '3px 10px', cursor: 'pointer' }}>✕</button>
      </div>

      {error && <div style={{ color: '#dc2626', padding: 6 }}>{error}</div>}

      <Tabs selectedIndex={tab} onSelectedIndexChange={setTab} style={{ flex: 1 }}>
        <TabItem title={t('run.nodes')}>
          <table style={{ width: '100%', fontSize: 12, borderCollapse: 'collapse' }}>
            <thead>
              <tr style={{ textAlign: 'left', color: '#64748b' }}>
                <th style={{ padding: 4 }}>#</th><th>{t('ed.node.title')}</th><th>{t('run.status')}</th>
                <th>attempt</th><th>ports</th><th>{t('run.error')}</th>
              </tr>
            </thead>
            <tbody>
              {(state?.nodes ?? []).map((n) => (
                <tr key={n.nodeId} style={{ borderBottom: '1px solid #f1f5f9' }}>
                  <td style={{ padding: 4 }}>
                    <code style={{
                      background: n.status === 'Succeeded' ? '#f0fdf4' : n.status === 'Failed' ? '#fef2f2' : '#f8fafc',
                      padding: '1px 6px', borderRadius: 4,
                      color: n.status === 'Succeeded' ? '#15803d' : n.status === 'Failed' ? '#dc2626' : '#475569',
                    }}>{n.status}</code>
                  </td>
                  <td>{n.nodeId}</td>
                  <td>{n.attempt}</td>
                  <td>{Object.entries(n.ports ?? {}).map(([p, c]) => `${p}:${c}`).join(' ')}</td>
                  <td style={{ color: '#dc2626' }}>{n.error ?? ''}</td>
                </tr>
              ))}
            </tbody>
          </table>
        </TabItem>
        <TabItem title={t('run.events')}>
          <div style={{ fontSize: 12, maxHeight: 190, overflow: 'auto', padding: 4 }}>
            {(state?.events ?? []).slice().reverse().map((ev, i) => (
              <div key={i} style={{ padding: '2px 4px', borderBottom: '1px dashed #f1f5f9' }}>
                <span style={{ color: '#64748b', fontSize: 11 }}>{new Date(ev.at).toLocaleTimeString()}</span>{' '}
                <code style={{ color: ev.type.includes('fail') ? '#dc2626' : '#0284c7' }}>{ev.type}</code>{' '}
                {ev.nodeId && <b>{ev.nodeId}</b>} — {ev.message}
              </div>
            ))}
          </div>
        </TabItem>
      </Tabs>
    </div>
  );
}
