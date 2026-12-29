// REST-клиент FlowForge (Gateway /api/v1). Base URL и токен — из настроек.
import { clearToken } from '../state/settings';
import type {
  BlockDescriptor, CredentialDescriptor, ExpressionEvaluateResult,
  RunsPage, RunResponse, RunSummary, WebhookRouteDto, WorkflowDsl, WorkflowListItem,
} from './types';

export class ApiError extends Error {
  constructor(public status: number, message: string) {
    super(message);
  }
}

export interface ApiConfig {
  baseUrl: string;
  token?: string;
}

export class FlowForgeApi {
  constructor(private config: ApiConfig) {}

  private async request<T>(path: string, init?: RequestInit): Promise<T> {
    const url = `${this.config.baseUrl.replace(/\/$/, '')}${path}`;
    const headers: Record<string, string> = { 'content-type': 'application/json' };
    if (this.config.token) headers.authorization = `Bearer ${this.config.token}`;
    let response: Response;
    try {
      response = await fetch(url, { ...init, headers });
    } catch {
      throw new ApiError(0, 'network');
    }
    if (!response.ok) {
      // B10 (аудит 2026-12-29): 401 — токен протух/отозван: вычищаем из хранилища и конфига,
      // чтобы не слать его вечно и не держать украденный бессрочно
      if (response.status === 401 && this.config.token) {
        clearToken();
        this.config.token = undefined;
      }
      const text = await response.text().catch(() => '');
      throw new ApiError(response.status, text || `${response.status}`);
    }
    if (response.status === 204 || response.headers.get('content-length') === '0') {
      return undefined as T;
    }
    return (await response.json()) as T;
  }

  // ── Каталог блоков
  listBlocks(): Promise<BlockDescriptor[]> {
    return this.request<BlockDescriptor[]>('/api/v1/blocks');
  }

  // ── Сценарии
  listWorkflows(): Promise<WorkflowListItem[]> {
    return this.request<WorkflowListItem[]>('/api/v1/workflows');
  }

  getWorkflow(id: string): Promise<WorkflowDsl> {
    return this.request<WorkflowDsl>(`/api/v1/workflows/${encodeURIComponent(id)}`);
  }

  createWorkflow(dsl: WorkflowDsl): Promise<{ id: string }> {
    return this.request<{ id: string }>('/api/v1/workflows', { method: 'POST', body: JSON.stringify(dsl) });
  }

  updateWorkflow(id: string, dsl: WorkflowDsl): Promise<{ id: string; version: string }> {
    return this.request<{ id: string; version: string }>(`/api/v1/workflows/${encodeURIComponent(id)}`, {
      method: 'PUT', body: JSON.stringify(dsl),
    });
  }

  exportWorkflow(id: string): Promise<WorkflowDsl> {
    return this.request<WorkflowDsl>(`/api/v1/workflows/${encodeURIComponent(id)}/export`);
  }

  // ── Запуски
  startRun(workflowId: string, params?: Record<string, unknown>, environment?: string): Promise<{ runId: string }> {
    return this.request<{ runId: string }>('/api/v1/runs', {
      method: 'POST',
      body: JSON.stringify({ workflowId, params: params ?? {}, ...(environment ? { environment } : {}) }),
    });
  }

  getRun(runId: string): Promise<RunResponse> {
    return this.request<RunResponse>(`/api/v1/runs/${encodeURIComponent(runId)}`);
  }

  listRuns(opts: { workflowId?: string; status?: string; page?: number; pageSize?: number } = {}): Promise<RunsPage> {
    const q = new URLSearchParams();
    if (opts.workflowId) q.set('workflowId', opts.workflowId);
    if (opts.status) q.set('status', opts.status);
    q.set('page', String(opts.page ?? 1));
    q.set('pageSize', String(opts.pageSize ?? 25));
    return this.request<RunsPage>(`/api/v1/runs?${q}`);
  }

  cancelRun(runId: string): Promise<unknown> {
    return this.request(`/api/v1/runs/${encodeURIComponent(runId)}/cancel`, { method: 'POST' });
  }

  resumeRun(runId: string): Promise<RunResponse> {
    return this.request<RunResponse>(`/api/v1/runs/${encodeURIComponent(runId)}/resume`, { method: 'POST' });
  }

  // ── Выражения (превью в редакторе)
  evaluateExpression(expression: string, json?: Record<string, unknown>): Promise<ExpressionEvaluateResult> {
    return this.request<ExpressionEvaluateResult>('/api/v1/expressions/evaluate', {
      method: 'POST',
      body: JSON.stringify({ expression, json: json ?? {} }),
    });
  }

  // ── Креды (write-only §7)
  listCredentials(): Promise<CredentialDescriptor[]> {
    return this.request<CredentialDescriptor[]>('/api/v1/credentials');
  }

  upsertCredential(id: string, kind: string, fields: Record<string, string>): Promise<unknown> {
    return this.request(`/api/v1/credentials/${encodeURIComponent(id)}`, {
      method: 'PUT',
      body: JSON.stringify({ kind, fields }),
    });
  }

  // ── Вебхуки
  listWebhookRoutes(): Promise<WebhookRouteDto[]> {
    return this.request<WebhookRouteDto[]>('/api/v1/webhooks');
  }
}
