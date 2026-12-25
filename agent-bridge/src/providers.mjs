import { spawn } from 'node:child_process';
import { resolve } from 'node:path';

export function providerCommand(name) {
  const key = name.toUpperCase().replace(/[^A-Z0-9]/g, '_');
  const command = process.env[`CS2_${key}_COMMAND`];
  if (!command) return null;
  const raw = process.env[`CS2_${key}_ARGS`] || '';
  return { command, args: raw.trim() ? raw.trim().split(/\s+/) : [] };
}

export function normalizeEvent(name, event) {
  if (name !== 'CODEX') return event;
  if (event.type === 'item.completed' && event.item?.type === 'agent_message')
    return {type:'agent_text', text:event.item.text};
  if (event.type === 'item.started' || event.type === 'item.completed') {
    const item = event.item;
    if (item?.type === 'mcp_tool_call') return {
      type: event.type === 'item.started' ? 'tool_call' : 'tool_result',
      callId:item.id, tool:item.tool, status:item.status, error:item.error?.message
    };
  }
  if (event.type === 'turn.failed') return {type:'error', error:event.error?.message};
  return event;
}

export function runProvider(name, request, onEvent) {
  const spec = providerCommand(name);
  if (!spec) throw new Error(`provider ${name} is not configured`);
  const child = spawn(spec.command, spec.args, {
    env: { ...process.env, CS2_OPERATION_ID: request.operationId,
      CS2_AGENT_SESSION: request.sessionId,
      CS2_TOOL_LOG_DIR: resolve(process.env.CS2_AGENT_LOG_DIR || 'logs'),
      CS2_SELECTION: JSON.stringify(request.selection ?? null) },
    stdio: ['pipe', 'pipe', 'pipe'], windowsHide: true
  });
  let pending = '';
  child.stdout.setEncoding('utf8');
  child.stdout.on('data', chunk => {
    pending += chunk;
    const lines = pending.split(/\r?\n/); pending = lines.pop() || '';
    for (const line of lines) if (line.trim()) {
      let event;
      try { event = normalizeEvent(name, JSON.parse(line)); }
      catch { event = { type: 'agent_text', text: line }; }
      if (['agent_text','tool_call','tool_result','provider_log','error'].includes(event?.type))
        onEvent(event);
    }
  });
  child.stderr.on('data', chunk => onEvent({ type: 'provider_log', text: String(chunk) }));
  child.on('error', error => onEvent({ type: 'error', error: error.message }));
  child.on('close', code => onEvent({ type: 'completed', exitCode: code }));
  child.stdin.end(JSON.stringify(request) + '\n');
  return child;
}
