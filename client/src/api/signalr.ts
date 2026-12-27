// SignalR /hubs/runs — live-события запуска (§14): Subscribe(runId) → run-event.
import { HubConnectionBuilder } from '@microsoft/signalr';
import type { HubConnection } from '@microsoft/signalr';
import type { RunEventSignalr } from './types';

export type RunEventListener = (ev: RunEventSignalr) => void;

export class RunsHubClient {
  private connection?: HubConnection;
  private readonly listeners = new Map<string, Set<RunEventListener>>();

  constructor(private baseUrl: string) {}

  private ensureConnection(): HubConnection {
    if (!this.connection) {
      this.connection = new HubConnectionBuilder()
        .withUrl(`${this.baseUrl.replace(/\/$/, '')}/hubs/runs`)
        .withAutomaticReconnect([0, 2000, 5000, 10000, 30000])   // §10: ретраи с ростом пауз
        .build();
      this.connection.on('run-event', (ev: RunEventSignalr) => {
        this.listeners.get(ev.runId)?.forEach((l) => l(ev));
      });
    }
    return this.connection;
  }

  async subscribe(runId: string, listener: RunEventListener): Promise<() => void> {
    const set = this.listeners.get(runId) ?? new Set<RunEventListener>();
    set.add(listener);
    this.listeners.set(runId, set);
    const connection = this.ensureConnection();
    if (connection.state === 'Disconnected') {
      await connection.start();
    }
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
  }
}
