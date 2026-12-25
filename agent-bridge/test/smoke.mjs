import http from 'node:http';
import { spawn } from 'node:child_process';
import { once } from 'node:events';
import { strict as assert } from 'node:assert';
import { mkdtemp, appendFile } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import { join } from 'node:path';

process.env.CS2_AGENT_LOG_DIR = await mkdtemp(join(tmpdir(),'cs2-smoke-'));

let saveName;
let previousId;
let checks = 0;
let writes = 0;
let rejectSave = true;
let loads = 0;
let saveId = 'mock-save';
const game = http.createServer((req, res) => {
  if (req.url === '/game/saves') {
    res.writeHead(200, { 'Content-Type': 'application/json' });
    res.end(JSON.stringify({ saves: ++checks > 3 ? [{ name: saveName, id: saveId }] : [] }));
    return;
  }
  if (req.url === '/game/load?saveId=mock-save' && req.method === 'POST') {
    loads++;
    res.end(JSON.stringify({loading:true}));
    return;
  }
  if (req.url.startsWith('/game/save')) {
    writes++;
    if (rejectSave) {
      res.writeHead(409, { 'Content-Type': 'application/json' });
      res.end(JSON.stringify({error:'No city loaded'}));
      return;
    }
    res.writeHead(200, { 'Content-Type': 'application/json' });
    saveName = new URL(req.url, 'http://127.0.0.1').searchParams.get('name');
    res.end(JSON.stringify({ saving: true, name: saveName }));
    return;
  }
  res.writeHead(404); res.end();
});
game.listen(8642, '127.0.0.1');
await once(game, 'listening');

const provider = process.execPath;
const root = (await import('node:url')).fileURLToPath(new URL('../', import.meta.url));
const bridge = spawn(provider, ['src/server.mjs'], { cwd: root, env: { ...process.env, CS2_MODE:'construction', CS2_ALLOW_RESTORE:'true', CS2_BACKUP_LIMIT: '1', CS2_AUTO_BACKUP: 'true', CS2_AGENT_PORT: '8651', CS2_BRIDGE_URL: 'http://127.0.0.1:8642', CS2_AGENT_PROVIDER: 'MOCK', CS2_MOCK_COMMAND: provider, CS2_MOCK_ARGS: 'test/mock-provider.mjs' } });
try {
for (let attempt = 0; ; attempt++) {
  try {
    if ((await fetch('http://127.0.0.1:8651/health')).ok) break;
  } catch (error) {
    if (attempt >= 100 || bridge.exitCode !== null) throw error;
  }
  await new Promise(resolve => setTimeout(resolve, 100));
}
const post = (path, data) => fetch('http://127.0.0.1:8651/' + path, {
  method: 'POST', body: JSON.stringify(data)
});
const sessionId = 'smoke-city';
const failed = await post('chat', {sessionId, message:'hello'});
assert.equal(failed.status,503);
const failure = await failed.json();
const history = await fetch(`http://127.0.0.1:8651/logs?operationId=${failure.operationId}`);
const events = (await history.json()).events;
assert.equal(events.length,1);
assert.equal(events[0].type,'backup_failed');
assert.equal(events[0].backup.error,'No city loaded');
assert.equal((await post('operations/active',{sessionId,operationId:failure.operationId})).status,409);
rejectSave = false;
const response = await post('chat', {sessionId, provider:'MOCK', message:'hello'});
assert.equal(response.status, 202);
const result = await response.json();
assert.ok(result.operationId);
previousId = result.operationId;
assert.equal(result.backup.ok, true);
assert.equal(result.backup.saveId, 'mock-save');
assert.equal(checks, 4);
const blocked = await fetch('http://127.0.0.1:8651/chat', {
  method: 'POST', body: JSON.stringify({ sessionId: 'second', message: 'hello' })
});
assert.equal(blocked.status, 503);
assert.equal(writes, 2);
assert.equal((await post('operations/active',{sessionId,operationId:'stale'})).status,409);
const logs = await fetch(`http://127.0.0.1:8651/logs?operationId=${result.operationId}`);
assert.ok((await logs.json()).count >= 2);
const stream = await fetch('http://127.0.0.1:8651/events?sessionId=smoke-city');
const reader = stream.body.getReader();
let initial = '';
while (!initial.includes('data: ')) initial += Buffer.from((await reader.read()).value).toString();
assert.match(initial, /"type":"session_state"/);
await reader.cancel();
for (let i = 0; i < 50; i++) {
  const response = await fetch(`http://127.0.0.1:8651/logs?export=${result.operationId}&sessionId=smoke-city`);
  const events = (await response.json()).events;
  if (events.some(event => event.kind === 'tool' && event.tool === 'cs2_ping')) break;
  assert.ok(i < 49, 'Missing tool log');
  await new Promise(resolve => setTimeout(resolve, 100));
}
const restore = {operationId:result.operationId,confirm:true};
assert.equal((await post('operations/restore',{...restore,confirm:false})).status,400);
await post('stop',{sessionId});
saveId = 'different-save';
assert.equal((await post('operations/restore',restore)).status,409);
assert.equal(loads,0);
saveId = 'mock-save';
assert.equal((await post('operations/restore',restore)).status,200);
assert.equal(loads,1);
} finally {
  bridge.kill();
  game.close();
}
await appendFile(join(process.env.CS2_AGENT_LOG_DIR,'job.jsonl'),'{"type":"interrupted');
const second = spawn(provider, ['src/server.mjs'], {
  cwd:root, env:{...process.env, CS2_MODE:undefined, CS2_ALLOW_RESTORE:'true', CS2_AGENT_PORT:'8652', CS2_AGENT_TOKEN:'test-token',
    CS2_AGENT_PROVIDER:'MOCK', CS2_MOCK_COMMAND:provider, CS2_MOCK_ARGS:'test/mock-provider.mjs'}
});
try {
  const send = (path, data) => fetch('http://127.0.0.1:8652/' + path, {
    method:'POST', headers:{'X-CS2-Agent-Token':'test-token'}, body:JSON.stringify({sessionId:'restart-test',...data})
  });
  for (let i = 0; ; i++) {
    try { if ((await fetch('http://127.0.0.1:8652/health')).status === 401) break; }
    catch (error) { if (i >= 100 || second.exitCode !== null) throw error; }
    await new Promise(resolve => setTimeout(resolve, 100));
  }
  const polygon = [{x:0,z:0},{x:100,z:0},{x:0,z:100}];
  assert.equal((await fetch('http://127.0.0.1:8652/logs')).status,401);
  const recent = await fetch('http://127.0.0.1:8652/operations/recent?limit=20', {
    headers:{'X-CS2-Agent-Token':'test-token'}
  });
  const previous = (await recent.json()).operations.find(op => op.operationId === previousId);
  assert.equal(previous.backup.saveId,'mock-save');
  assert.ok(['completed','stopped'].includes(previous.status));
  assert.equal((await fetch('http://127.0.0.1:8652/logs',{headers:{
    'X-CS2-Agent-Token':'test-token',Origin:'https://example.org'
  }})).status,403);
  assert.equal((await send('selection',{stayInside:true,polygon})).status,200);
  assert.equal((await send('selection',{stayInside:'false'})).status,400);
  assert.equal((await send('selection',{stayInside:true,polygon:[]})).status,400);
  const first = await (await send('chat',{message:'hold'})).json();
  assert.equal((await send('selection',{stayInside:false})).status,409);
  assert.equal(first.backup.reason,'readonly');
  assert.equal((await send('operations/restore',{operationId:previousId,confirm:true})).status,403);
  assert.equal((await send('stop',{})).status,202);
  const next = await (await send('chat',{message:'hold'})).json();
  assert.notEqual(first.operationId,next.operationId);
  await new Promise(resolve => setTimeout(resolve, 250));
  assert.equal((await send('operations/active',{operationId:first.operationId})).status,409);
  assert.equal((await send('operations/active',{operationId:next.operationId})).status,200);
  assert.equal((await send('events',{operationId:next.operationId,type:'operation_started'})).status,400);
  assert.equal((await send('events',{operationId:first.operationId,type:'agent_text'})).status,409);
  assert.equal((await send('events',{operationId:next.operationId,type:'agent_text',text:'ok'})).status,202);
  const id = (await import('node:crypto')).randomUUID();
  const ticket = {operationId:next.operationId, id, path:'/build/demolish', expires:Date.now()+60000};
  const fs = await import('node:fs/promises');
  const base = (await import('node:path')).join(process.env.CS2_AGENT_LOG_DIR || 'logs',id);
  await fs.writeFile(base+'.pending',JSON.stringify(ticket),{flag:'wx'});
  assert.equal((await send('approval',{...ticket,operationId:first.operationId,decision:'approve'})).status,409);
  assert.equal((await send('approval',{...ticket,decision:'request'})).status,200);
  assert.equal((await send('approval',{...ticket,decision:'reject'})).status,200);
  assert.equal((await send('approval',{...ticket,decision:'approve'})).status,409);
  const expired = {...ticket,id:(await import('node:crypto')).randomUUID(),expires:Date.now()-1};
  await fs.writeFile(join(process.env.CS2_AGENT_LOG_DIR,expired.id+'.pending'),JSON.stringify(expired));
  assert.equal((await send('approval',{...expired,decision:'approve'})).status,409);
  assert.equal(JSON.parse(await fs.readFile(base+'.rejected','utf8')).operationId,next.operationId);
  assert.equal((await send('stop',{})).status,202);
  const restored = await fetch('http://127.0.0.1:8652/logs?operationId='+next.operationId,{
    headers:{'X-CS2-Agent-Token':'test-token'}
  });
  assert.ok((await restored.json()).events.some(event => event.type === 'stop_requested'));
} finally {
  second.kill();
}
console.log('agent-bridge smoke test passed');
