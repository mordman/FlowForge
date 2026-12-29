// SignalR /hubs/runs — live-события запуска (§14): Subscribe(runId) → run-event.
import { HubConnectionBuilder } from '@microsoft/signalr';
import type { HubConnection } from '@microsoft/signalr';
import type { RunEventSignalr } from './types';
import { loadSettings } from '../state/settings';

export type RunEventListener = (ev: RunEventSignalr) => void;

export class RunsHubClient {
  private connection?: HubConnection;
  private starting?: Promise<void>;
  private readonly listeners = new Map<string, Set<RunEventListener>>();

  constructor(private baseUrl: string) {}

  private ensureConnection(): HubConnection {
    if (!this.connection) {
      this.connection = new HubConnectionBuilder()
        // K4/S3 (аудит 2026-12-29): хаб в keycloak-режиме требует авторизацию — токен
        // прилагается к SignalR-соединению (access_token в query, JwtBearer читает его)
        .withUrl(`${this.baseUrl.replace(/\/$/, '')}/hubs/runs`, {
          accessTokenFactory: () => loadSettings().token ?? '',
        })
        .withAutomaticReconnect([0, 2000, 5000, 10000, 30000])   // §10: ретраи с ростом пауз
        .build();
      this.connection.on('run-event', (ev: RunEventSignalr) => {
        this.listeners.get(ev.runId)?.forEach((l) => l(ev));
      });
      // Авто-reconnect выдаёт НОВЫЙ connectionId: членство в группах run-{id} на сервере
      // не восстанавливается, поэтому активные подписки нужно повторить.
      this.connection.onreconnected(() => { void this.resubscribeAll(); });
    }
    return this.connection;
  }

  private async resubscribeAll(): Promise<void> {
    if (!this.connection) return;
    for (const runId of [...this.listeners.keys()]) {
      try {
        await this.connection.send('Subscribe', runId);
      } catch {
        // повторим при следующей подписке или reconnect
      }
    }
  }

  private async ensureStarted(): Promise<HubConnection> {
    const connection = this.ensureConnection();
    // Один общий старт: параллельные подписки не устраивают гонку start()/send().
    if (connection.state === 'Disconnected') {
      this.starting = connection.start();
    }
    if (this.starting) await this.starting;
    return connection;
  }

  async subscribe(runId: string, listener: RunEventListener): Promise<() => void> {
    const set = this.listeners.get(runId) ?? new Set<RunEventListener>();
    set.add(listener);
    this.listeners.set(runId, set);
    const connection = await this.ensureStarted();
    await connection.send('Subscribe', runId);
    return () => {
      set.delete(listener);
      if (set.size === 0) this.listeners.delete(runId);
    };
  }

  dispose() {
    this.listeners.clear();
    this.connection?.stop().catch(() => undefined);
    this.connection = undefined;
    this.starting = undefined;
  }
}
