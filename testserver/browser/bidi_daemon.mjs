// Small HTTP front end for a WebDriver BiDi browser (LibreWolf / Firefox, headless).
// Usage: node bidi_daemon.mjs <bidi websocket url> <http port>
// Listens on 127.0.0.1 only. POST endpoints (body = argument):
//   /eval      JavaScript expression evaluated in the current tab (promises are awaited), result as JSON
//   /nav       URL, navigates the current tab and waits for load
//   /click     {"x":..,"y":..} real mouse click in the current tab
//   /newtab    opens a tab, returns its context id        /use <id>   switches the current tab
//   /activate  <id> brings a tab to the front             /close <id> closes a tab
//   /size      {"w":..,"h":..} sets the viewport of the current tab
//   /ctx       id of the current tab                      /logs       console entries since the last call
import http from 'http';
const BIDI = process.argv[2];
const PORT = Number(process.argv[3]);
if (!BIDI || !PORT) { console.error('usage: node bidi_daemon.mjs <bidi ws url> <port>'); process.exit(2); }
const ws = new WebSocket(BIDI);
let id = 0;
const pending = new Map();
const logs = [];
ws.onmessage = (m) => {
  const d = JSON.parse(m.data);
  if (d.id && pending.has(d.id)) {
    const p = pending.get(d.id);
    pending.delete(d.id);
    d.type === 'error' ? p.rej(new Error(d.message)) : p.res(d.result);
  } else if (d.method === 'log.entryAdded') {
    logs.push({ t: Date.now() / 1000, c: d.params.source.context, l: d.params.level, x: d.params.text });
  }
};
const send = (method, params = {}) => new Promise((res, rej) => {
  const i = ++id;
  pending.set(i, { res, rej });
  ws.send(JSON.stringify({ id: i, method, params }));
});
await new Promise((r) => (ws.onopen = r));
await send('session.new', { capabilities: {} });
await send('session.subscribe', { events: ['log.entryAdded'] });
let ctx = (await send('browsingContext.getTree')).contexts[0].context;
const ser = (v) => {
  if (!v) return v;
  switch (v.type) {
    case 'undefined': return undefined;
    case 'null': return null;
    case 'array': return v.value.map(ser);
    case 'object': return Object.fromEntries(v.value.map(([k, x]) => [typeof k === 'string' ? k : k.value, ser(x)]));
    default: return v.value;
  }
};
http.createServer(async (rq, rs) => {
  let body = '';
  for await (const c of rq) body += c;
  try {
    let out;
    switch (rq.url) {
      case '/eval': {
        const r = await send('script.evaluate', { expression: body, target: { context: ctx }, awaitPromise: true, resultOwnership: 'none', serializationOptions: { maxObjectDepth: 6, maxDomDepth: 0 } });
        out = r.type === 'exception' ? { error: r.exceptionDetails.text } : ser(r.result);
        break;
      }
      case '/nav': out = await send('browsingContext.navigate', { context: ctx, url: body, wait: 'complete' }); break;
      case '/click': {
        const { x, y } = JSON.parse(body);
        out = await send('input.performActions', { context: ctx, actions: [{ type: 'pointer', id: 'm', parameters: { pointerType: 'mouse' }, actions: [{ type: 'pointerMove', x: Math.round(x), y: Math.round(y) }, { type: 'pointerDown', button: 0 }, { type: 'pointerUp', button: 0 }] }] });
        break;
      }
      case '/newtab': out = (await send('browsingContext.create', { type: 'tab' })).context; break;
      case '/use': ctx = body; out = ctx; break;
      case '/activate': out = await send('browsingContext.activate', { context: body }); break;
      case '/close': out = await send('browsingContext.close', { context: body }); break;
      case '/size': { const { w, h } = JSON.parse(body); out = await send('browsingContext.setViewport', { context: ctx, viewport: { width: w, height: h } }); break; }
      case '/shot': { // body: the PNG file to write (for looking at a page, e.g. the settings page)
        const r = await send('browsingContext.captureScreenshot', { context: ctx });
        (await import('fs')).writeFileSync(body, Buffer.from(r.data, 'base64'));
        out = 'ok';
        break;
      }
      case '/ctx': out = ctx; break;
      case '/logs': out = logs.splice(0); break;
      default: rs.statusCode = 404;
    }
    rs.end(JSON.stringify(out ?? null));
  } catch (e) {
    rs.statusCode = 500;
    rs.end(JSON.stringify({ error: String(e) }));
  }
}).listen(PORT, '127.0.0.1');
console.log('daemon up');
