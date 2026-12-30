// §17 M5: нагрузочный профиль k6 — запуск против реального Gateway (вне CI):
//   FLOWFORGE_BASE=http://localhost:5000 k6 run load/k6/runs.js
// stages: ramp 4→16 VU (прогрев), плато 16 VU × 2 мин, ramp-down.
// Пороги: p95 запуска < 5 s, ошибок HTTP < 1%, незавершённых ранов < 1% (доля, не абсолют).
import http from 'k6/http';
import { check, sleep } from 'k6';
import { Counter, Rate } from 'k6/metrics';

const BASE = __ENV.FLOWFORGE_BASE || 'http://localhost:5000';
const unfinished = new Counter('flowforge_runs_unfinished');
// S15 (аудит 2026-12-29): count<10 — абсолютный порог: валиден при неизвестном числе VU;
// доля незавершённых корректно масштабируется с нагрузкой (4 VU и 16 VU — один порог)
const unfinishedRate = new Rate('flowforge_runs_unfinished_rate');

export const options = {
  stages: [
    { duration: '1m', target: 4 },
    { duration: '2m', target: 16 },
    { duration: '1m', target: 0 },
  ],
  thresholds: {
    http_req_failed: ['rate<0.01'],
    http_req_duration: ['p(95)<5000'],
    flowforge_runs_unfinished_rate: ['rate<0.01'],   // доля < 1% (раньше count<10 — абсолют)
  },
};

export default function () {
  const started = http.post(`${BASE}/api/v1/runs`,
    JSON.stringify({ workflowId: __ENV.FLOWFORGE_WORKFLOW || 'wf-load' }),
    { headers: { 'Content-Type': 'application/json' } });
  if (!check(started, { 'run принят (202)': r => r.status === 202 || r.status === 200 })) return;

  const runId = started.json('runId');
  for (let attempt = 0; attempt < 40; attempt++) {
    sleep(0.5);
    const state = http.get(`${BASE}/api/v1/runs/${runId}`);
    const status = state.status === 200 ? state.json('status') : null;
    if (status === 'Succeeded') { unfinishedRate.add(false); return; }
    if (status === 'Failed' || status === 'Cancelled') { unfinished.add(1); unfinishedRate.add(true); return; }
  }
  unfinished.add(1);   // не завершился за опросное окно
  unfinishedRate.add(true);
}
