import { appendFileSync } from 'node:fs';
import { join } from 'node:path';
process.stdin.on('data', chunk => {
  if (JSON.parse(chunk).message === 'hold') {
    setInterval(() => {}, 1000);
    return;
  }
  appendFileSync(join(process.env.CS2_TOOL_LOG_DIR, 'mcp-tools.jsonl'), JSON.stringify({
    at: new Date().toISOString(), operationId: process.env.CS2_OPERATION_ID,
    callId: 'mock-call', tool: 'cs2_ping'
  }) + '\n');
  console.log(JSON.stringify({ type: 'agent_text', text: 'mock ok' }));
  console.log(JSON.stringify({ type: 'completed', exitCode: 0 }));
});
