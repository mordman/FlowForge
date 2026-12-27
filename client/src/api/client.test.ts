import { describe, expect, it } from 'vitest';
import { ApiError, FlowForgeApi } from './client';

function stubFetch(handler: (url: string, init?: RequestInit) => { status: number; body: string }) {
  const calls: Array<{ url: string; init?: RequestInit }> = [];
  (globalThis as { fetch: unknown }).fetch = async (url: string, init?: RequestInit) => {
    calls.push({ url, init });
    const { status, body } = handler(url, init);
    return new Response(body, { status, headers: { 'content-type': 'application/json' } });
  };
  return calls;
}

describe('FlowForgeApi', () => {
  it('listRuns строит query-параметры фильтров и пагинации', async () => {
    const calls = stubFetch(() => ({ status: 200, body: '{"total":0,"page":2,"pageSize":25,"items":[]}' }));
    const api = new FlowForgeApi({ baseUrl: 'http://x:1/' });
    await api.listRuns({ workflowId: 'wf-a', status: 'Failed', page: 2, pageSize: 25 });
    expect(calls[0].url).toBe('http://x:1/api/v1/runs?workflowId=wf-a&status=Failed&page=2&pageSize=25');
  });

  it('startRun — POST с workflowId', async () => {
    const calls = stubFetch(() => ({ status: 202, body: '{"runId":"run-x"}' }));
    const api = new FlowForgeApi({ baseUrl: 'http://x' });
    const r = await api.startRun('wf-a', { p: 1 }, 'test');
    expect(r.runId).toBe('run-x');
    expect(calls[0].init?.method).toBe('POST');
    expect(JSON.parse(calls[0].init!.body as string)).toEqual({ workflowId: 'wf-a', params: { p: 1 }, environment: 'test' });
  });

  it('ошибка сети → ApiError(0)', async () => {
    (globalThis as { fetch: unknown }).fetch = async () => { throw new TypeError('fail'); };
    const api = new FlowForgeApi({ baseUrl: 'http://x' });
    await expect(api.listBlocks()).rejects.toThrow(ApiError);
    try {
      await api.listBlocks();
    } catch (e) {
      expect((e as ApiError).status).toBe(0);
    }
  });

  it('HTTP 404 → ApiError(404) с телом', async () => {
    stubFetch(() => ({ status: 404, body: '{"error":"run не найден"}' }));
    const api = new FlowForgeApi({ baseUrl: 'http://x' });
    await expect(api.getRun('nope')).rejects.toThrow('run не найден');
  });

  it('Bearer-токен передаётся в заголовке', async () => {
    const calls = stubFetch(() => ({ status: 200, body: '[]' }));
    const api = new FlowForgeApi({ baseUrl: 'http://x', token: 'jwt-1' });
    await api.listWorkflows();
    expect((calls[0].init!.headers as Record<string, string>).authorization).toBe('Bearer jwt-1');
  });

  it('evaluateExpression — тело с expression+json', async () => {
    const calls = stubFetch(() => ({ status: 200, body: '{"result":42}' }));
    const api = new FlowForgeApi({ baseUrl: 'http://x' });
    await api.evaluateExpression('={{ $json.a }}', { a: 21 });
    expect(calls[0].url).toBe('http://x/api/v1/expressions/evaluate');
    expect(JSON.parse(calls[0].init!.body as string)).toEqual({ expression: '={{ $json.a }}', json: { a: 21 } });
  });
});
