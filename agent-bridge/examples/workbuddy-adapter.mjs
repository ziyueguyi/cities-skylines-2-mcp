// WorkBuddy adapter example for the CS2 agent bridge.
//
// Contract: the bridge spawns this process with the operation environment
// (CS2_AGENT_SESSION, CS2_OPERATION_ID, CS2_SELECTION, CS2_TOOL_LOG_DIR, ...)
// and writes ONE JSON request line to stdin, e.g.
//   {"sessionId":"...","message":"...","selection":{...}}
// The adapter emits JSON events, one per line, on stdout:
//   {"type":"agent_text","text":"..."}  {"type":"tool_call","tool":"..."}
//   {"type":"tool_result","tool":"...","text":"..."}  {"type":"completed","exitCode":0}
//
// This example forwards the message to a real MCP child (mcp-server/dist/index.js)
// by reading the CS2_MCP_ENTRY environment variable, so the same environment the
// bridge injected is verified end to end against the running game.
import { spawn } from 'node:child_process';
import { createInterface } from 'node:readline';

const entry = process.env.CS2_MCP_ENTRY || '';
const request = await new Promise((resolve) => {
  const rl = createInterface({ input: process.stdin });
  rl.once('line', (line) => { try { resolve(JSON.parse(line)); } catch { resolve({ message: String(line || '') }); } });
});

const emit = (event) => process.stdout.write(JSON.stringify(event) + '\n');

if (!entry) {
  emit({ type: 'error', error: 'CS2_MCP_ENTRY is not set; point it at mcp-server/dist/index.js' });
  emit({ type: 'completed', exitCode: 1 });
  process.exit(0);
}

const child = spawn(process.execPath, [entry], {
  stdio: ['pipe', 'pipe', 'pipe'],
  env: { ...process.env, CS2_MCP_ENTRY: undefined },
});
child.stderr.on('data', () => {});
const send = (o) => child.stdin.write(JSON.stringify(o) + '\n');

let id = 0;
const pending = new Map();
const rl = createInterface({ input: child.stdout });
rl.on('line', (line) => {
  if (!line.trim()) return;
  let msg; try { msg = JSON.parse(line); } catch { return; }
  const resolve = pending.get(msg.id);
  if (resolve) { pending.delete(msg.id); resolve(msg); }
});

function call(method, params) {
  return new Promise((resolve) => { const mid = ++id; pending.set(mid, resolve); send({ jsonrpc: '2.0', id: mid, method, params }); });
}

emit({ type: 'agent_text', text: `session=${process.env.CS2_AGENT_SESSION || '?'} operation=${process.env.CS2_OPERATION_ID || '?'} selection=${process.env.CS2_SELECTION || 'none'}` });

const init = await call('initialize', { protocolVersion: '2024-11-05', capabilities: {}, clientInfo: { name: 'workbuddy-adapter', version: '1' } });
send({ jsonrpc: '2.0', method: 'notifications/initialized' });

const ping = await call('tools/call', { name: 'cs2_ping', arguments: {} });
const text = String(ping?.result?.content?.[0]?.text ?? JSON.stringify(ping?.error ?? ping)).slice(0, 400);
emit({ type: 'tool_result', tool: 'cs2_ping', text });

emit({ type: 'agent_text', text: `message received: ${request.message ?? ''}` });
emit({ type: 'completed', exitCode: ping?.result ? 0 : 1 });
child.kill();
process.exit(0);
