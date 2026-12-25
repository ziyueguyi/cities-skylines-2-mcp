import { spawnSync } from 'node:child_process';
import { strict as assert } from 'node:assert';
import { fileURLToPath } from 'node:url';
import { normalizeEvent } from '../src/providers.mjs';

const result = spawnSync('pwsh.exe', ['-NoProfile', '-NonInteractive', '-File', 'src/codex.ps1'], {
  cwd: fileURLToPath(new URL('../', import.meta.url)),
  input: JSON.stringify({ message: 'hello' }) + '\n',
  env: { ...process.env, CS2_CODEX_SCRIPT: 'test/mock-codex.ps1', CS2_AGENT_TOKEN: 'test-secret' },
  timeout: 15000,
  encoding: 'utf8'
});
if (result.error) throw result.error;
assert.equal(result.status, 0, result.stderr);
assert.equal(normalizeEvent('CODEX', {
  type: 'item.completed', item: { type: 'agent_message', text: 'hello' }
}).text, 'hello');
for (const [input, output] of [['item.started','tool_call'], ['item.completed','tool_result']]) {
  const event = normalizeEvent('CODEX', {
    type: input, item: { type: 'mcp_tool_call', id: 'call-1', tool: 'cs2_ping' }
  });
  assert.equal(event.type, output);
  assert.equal(event.callId, 'call-1');
}
console.log('Codex adapter offline checks passed');
