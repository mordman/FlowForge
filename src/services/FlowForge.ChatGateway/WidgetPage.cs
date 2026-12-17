namespace FlowForge.ChatGateway;

/// <summary>/widget (§4.16): встраиваемый iframe-виджет чата — самодостаточная
/// страница (без внешних CDN): создаёт сессию, шлёт сообщения, long-polling истории.</summary>
public sealed partial class WidgetPage
{
    public const string Html = """
<!doctype html>
<html lang="ru"><head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width, initial-scale=1">
<title>FlowForge чат</title>
<style>
  :root { color-scheme: light; }
  body { font: 14px/1.45 system-ui, sans-serif; margin: 0; display: flex;
         flex-direction: column; height: 100vh; background: #f6f8fa; }
  header { padding: 10px 14px; background: #24292f; color: #fff; font-weight: 600; }
  #log { flex: 1; overflow-y: auto; padding: 12px; }
  .msg { max-width: 80%; margin: 6px 0; padding: 8px 12px; border-radius: 12px;
         background: #fff; box-shadow: 0 1px 2px rgba(0,0,0,.08); word-wrap: break-word; }
  .msg.user { margin-left: auto; background: #dbeafe; }
  .msg.assistant { background: #fff; }
  form { display: flex; gap: 8px; padding: 10px; background: #fff; border-top: 1px solid #d0d7de; }
  input { flex: 1; padding: 9px 12px; border: 1px solid #d0d7de; border-radius: 8px; font: inherit; }
  button { padding: 9px 16px; border: 0; border-radius: 8px; background: #1f6feb; color: #fff; font: inherit; cursor: pointer; }
</style></head>
<body>
<header>💬 Чат поддержки</header>
<div id="log"></div>
<form id="f"><input id="q" placeholder="Напишите сообщение…" autocomplete="off"><button>➤</button></form>
<script>
const qs = new URLSearchParams(location.search);
const wf = qs.get('workflowId'), node = qs.get('nodeId');
let session = qs.get('session'), last = new Date(0);
const log = document.getElementById('log');
function add(role, text) {
  const d = document.createElement('div');
  d.className = 'msg ' + role; d.textContent = text;
  log.appendChild(d); log.scrollTop = log.scrollHeight;
}
async function ensureSession() {
  if (session) return;
  const r = await fetch(`/api/v1/chats/${wf}/${node}`, { method: 'POST',
    headers: { 'content-type': 'application/json' }, body: '{}' });
  const d = await r.json();
  session = d.sessionId;
  history.replaceState(null, '', `?workflowId=${wf}&nodeId=${node}&session=${session}`);
}
async function poll() {
  if (!session) return;
  const r = await fetch(`/api/v1/chats/${session}/history?since=${encodeURIComponent(last.toISOString())}`);
  if (!r.ok) return;
  const d = await r.json();
  for (const m of d.messages) { add(m.role, m.text); last = new Date(m.at); }
}
document.getElementById('f').addEventListener('submit', async e => {
  e.preventDefault();
  const q = document.getElementById('q');
  const text = q.value.trim(); if (!text) return;
  q.value = '';
  add('user', text); last = new Date();
  await fetch(`/api/v1/chats/${wf}/${node}/messages`, { method: 'POST',
    headers: { 'content-type': 'application/json' },
    body: JSON.stringify({ sessionId: session, text }) });
});
ensureSession().then(poll);
setInterval(poll, 1500);
</script>
</body></html>
""";
}
