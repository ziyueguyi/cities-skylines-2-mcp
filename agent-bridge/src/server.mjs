import http from 'node:http';
import { randomUUID } from 'node:crypto';
import { appendFile, mkdir, readFile, rename } from 'node:fs/promises';
import { join } from 'node:path';
import { runProvider } from './providers.mjs';
const port=Number(process.env.CS2_AGENT_PORT||8650), logDir=process.env.CS2_AGENT_LOG_DIR||join(process.cwd(),'logs');
const subscribers=new Map(), running=new Map(), selections=new Map(); await mkdir(logDir,{recursive:true});
const operations=new Map();
// Keep an interrupted tail separate from the next complete record.
for (const kind of ['chat','job','mcp-tools']) {
  const file = join(logDir, kind + '.jsonl');
  try {
    const content = await readFile(file,'utf8');
    if (content && !content.endsWith('\n')) await appendFile(file,'\n');
  } catch (error) {
    if (error.code !== 'ENOENT') throw error;
  }
}
function rememberOperation(op) {
  operations.set(op.operationId,op);
  if (operations.size > 1000) operations.delete(operations.keys().next().value);
}
for (const row of await readLogs('job')) {
  if (row.type === 'operation_started') {
    const {operationId,sessionId,cityId,provider,startedAt,backup} = row;
    rememberOperation({operationId,sessionId,cityId,provider,startedAt,backup,status:'interrupted'});
  }
  const op = operations.get(row.operationId);
  if (!op) continue;
  if (row.type === 'error') op.error = row.error;
  if (row.type === 'launch_failed') {
    op.status = 'failed';
    op.error = row.error;
    op.durationMs = row.durationMs;
  }
  if (row.type === 'completed' || row.type === 'stop_requested') {
    op.status = row.type === 'stop_requested' ? 'stopped' : row.exitCode === 0 ? 'completed' : 'failed';
    op.durationMs = row.durationMs ?? Date.parse(row.at) - Date.parse(op.startedAt);
  }
}
const gameBridge=(process.env.CS2_BRIDGE_URL||'http://127.0.0.1:8642').replace(/\/+$/, '');
if (!/^http:\/\/(?:localhost|127\.0\.0\.1)(?::\d+)?$/i.test(gameBridge))
  throw new Error('CS2_BRIDGE_URL must be a loopback HTTP origin');
function gameFetch(url, options) {
  return fetch(url, {...options, redirect:'error'});
}
const backupLimit = Number(process.env.CS2_BACKUP_LIMIT ?? 0);
const mode = process.env.CS2_MODE ?? 'readonly';
if (!['readonly','construction'].includes(mode))
  throw new Error('CS2_MODE must be readonly or construction');
if (!Number.isSafeInteger(backupLimit) || backupLimit < 0)
  throw new Error("CS2_BACKUP_LIMIT must be a nonnegative integer");
let backupQueue = Promise.resolve();
function queueBackup(sessionId, operationId, backupId = operationId) {
  const task = backupQueue.then(() => autoBackup(sessionId, operationId, backupId));
  backupQueue = task.catch(() => {});
  return task;
}
async function autoBackup(sessionId, operationId, backupId){
  if (mode === "readonly") return {enabled:false, reason:"readonly"};
  if((process.env.CS2_AUTO_BACKUP||'true').toLowerCase()==='false') return {enabled:false};
  const name=`CS2MCP Agent ${backupId}`;
  try{
    if (running.get(sessionId)?.operationId !== operationId) throw new Error("Cancelled");
    if (backupLimit) {
      const list = await gameFetch(`${gameBridge}/game/saves`, {
        headers: {'X-CS2MCP-Token': process.env.CS2MCP_TOKEN || ''},
        signal: AbortSignal.timeout(10000)
      });
      if (!list.ok) throw new Error("Cannot check backup limit");
      const { saves } = await list.json();
      const count = saves.filter(save => /^CS2MCP Agent [0-9a-f-]{36}$/i.test(save.name)).length;
      if (count >= backupLimit) throw new Error("Backup limit reached");
    }
    const r=await gameFetch(`${gameBridge}/game/save?name=${encodeURIComponent(name)}`,{method:'POST',headers:{Host:new URL(gameBridge).host,'X-CS2MCP-Token':process.env.CS2MCP_TOKEN||''},signal:AbortSignal.timeout(12000)});
    const data=await r.json();
    if (!r.ok || data.saving !== true) throw new Error(data.error || "Save request rejected");
    const deadline = Date.now() + 45000;
    while (Date.now() < deadline) {
      const list = await gameFetch(`${gameBridge}/game/saves`, {
        headers: {'X-CS2MCP-Token': process.env.CS2MCP_TOKEN || ''},
        signal: AbortSignal.timeout(10000)
      });
      if (list.ok) {
        const { saves } = await list.json();
        const matches = saves.filter(save => save.name === name && save.id);
        if (matches.length === 1)
          return {enabled:true,ok:true,name,saveId:matches[0].id,sessionId,operationId};
        if (matches.length > 1) throw new Error("Ambiguous backup");
      }
      await new Promise(resolve => setTimeout(resolve, 500));
    }
    throw new Error("Backup did not appear in the save list");
  }catch(error){return {enabled:true,ok:false,name,error:error.message,sessionId,operationId};}
}
async function log(kind,value){await appendFile(join(logDir,`${kind}.jsonl`),JSON.stringify({at:new Date().toISOString(),kind,...value})+'\n','utf8');}
async function readLogs(kind) {
  try {
    const text = await readFile(join(logDir, kind + '.jsonl'), 'utf8');
    const rows = [];
    for (const line of text.split(/\r?\n/)) {
      if (!line.trim()) continue;
      try { rows.push(JSON.parse(line)); }
      catch (error) {
        if (!(error instanceof SyntaxError)) throw error;
        console.warn('Skipping malformed record in ' + kind + '.jsonl');
      }
    }
    return rows;
  } catch (error) {
    if (error.code === 'ENOENT') return [];
    throw error;
  }
}
function send(res,status,value){res.writeHead(status,{'Content-Type':'application/json; charset=utf-8','Cache-Control':'no-store'});res.end(JSON.stringify(value));}
function publish(sessionId,event){const payload='data: '+JSON.stringify(event)+'\n\n';for(const [id,s] of subscribers){if(s.sessionId===sessionId)s.res.write(payload);if(s.expires<Date.now()){s.res.end();subscribers.delete(id);}}}
async function body(req) {
  const chunks = [];
  let size = 0;
  for await (const chunk of req) {
    size += chunk.length;
    if (size > 1024 * 1024) throw Object.assign(new Error('Request too large'), {status:413});
    chunks.push(chunk);
  }
  try {
    const data = JSON.parse(Buffer.concat(chunks).toString('utf8'));
    if (!data || Array.isArray(data) || typeof data !== 'object') throw new Error();
    return data;
  } catch {
    throw Object.assign(new Error('Expected JSON object'), {status:400});
  }
}
function validSelection(value) {
  if (!value || typeof value.stayInside !== 'boolean') return false;
  const {polygon = [], entities = []} = value;
  return Array.isArray(polygon) && polygon.length <= 256 &&
    (!value.stayInside || polygon.length >= 3) &&
    polygon.every(point => Number.isFinite(point?.x) && Number.isFinite(point?.z)) &&
    Array.isArray(entities) && entities.every(id => typeof id === 'string' && /^\d+:\d+$/.test(id));
}
const server=http.createServer(async(req,res)=>{try{
 const token = process.env.CS2_AGENT_TOKEN;
 const actualPort = server.address().port;
 // Loopback clients only. A same-origin browser page (the /ui chat) does send
 // an Origin header, so allow the local page origins as well.
 const allowedOrigins = [`http://127.0.0.1:${actualPort}`, `http://localhost:${actualPort}`];
 const originOk = !req.headers.origin || allowedOrigins.includes(req.headers.origin);
 if (!originOk || ![`127.0.0.1:${actualPort}`, `localhost:${actualPort}`].includes(req.headers.host))
   return send(res,403,{error:'Loopback clients only'});
 if (token && req.headers['x-cs2-agent-token'] !== token)
   return send(res,401,{error:'Invalid agent token'});
 if (req.method === 'POST' && req.url === '/chat') {
   const input = await body(req);
   const provider = input.provider || process.env.CS2_AGENT_PROVIDER || 'CODEX';
   if (!['CODEX','WORKBUDDY',process.env.CS2_AGENT_PROVIDER].includes(provider))
     return send(res,403,{error:'Provider not allowed'});
   if (running.has(input.sessionId)) return send(res,409,{error:'Session busy'});
   input.selection = selections.get(input.sessionId) ?? input.selection;
   if (input.selection != null && !validSelection(input.selection))
     return send(res,400,{error:'Invalid selection'});
   req.chatInput = input;
 }
 if (req.method === 'POST' && req.url === '/approval') {
   const {sessionId, operationId, id, decision} = await body(req);
   if (typeof id !== 'string' || !/^[0-9a-f-]{36}$/.test(id) ||
       !['request','approve','reject'].includes(decision))
     return send(res,400,{error:'Invalid approval'});
   const active = running.get(sessionId);
   if (!active?.child || active.operationId !== operationId)
     return send(res,409,{error:'Inactive operation'});
   const base = join(logDir,id);
   let ticket;
   try {
     ticket = JSON.parse(await readFile(base + '.pending','utf8'));
   } catch (error) {
     if (error.code === 'ENOENT' || error instanceof SyntaxError)
       return send(res,409,{error:'Approval unavailable'});
     throw error;
   }
   if (!ticket || !Number.isFinite(ticket.expires) || typeof ticket.path !== 'string' ||
       ticket.operationId !== operationId || ticket.expires <= Date.now() ||
       running.get(sessionId) !== active)
     return send(res,409,{error:'Expired or mismatched approval'});
   if (decision !== 'request') {
     try {
       await rename(base + '.pending', base + (decision === 'approve' ? '.approved' : '.rejected'));
     } catch (error) {
       if (error.code === 'ENOENT') return send(res,409,{error:'Approval already handled'});
       throw error;
     }
   }
   const event = {type:decision === 'request' ? 'approval_required' : 'approval_decided',
     sessionId,operationId,id,decision,path:ticket.path,expires:ticket.expires};
   publish(sessionId,event);
   await log('job',event);
   return send(res,200,{accepted:true});
 }
 if (req.method === 'POST' && req.url === '/operations/active') {
   const { sessionId, operationId } = await body(req);
   const active = running.get(sessionId);
   const valid = Boolean(active?.child && active.operationId === operationId);
   return send(res,valid ? 200 : 409,{active:valid});
 }
 if (req.method === 'POST' && req.url === '/operations/checkpoint') {
   const { sessionId, operationId, route } = await body(req);
   const active = running.get(sessionId);
   if (!active?.child || active.operationId !== operationId)
     return send(res,409,{error:'Operation inactive'});
   const backup = await queueBackup(sessionId, operationId, randomUUID());
   await log('job',{type:'checkpoint',sessionId,operationId,route,backup});
   if (running.get(sessionId) !== active) return send(res,409,{error:'Operation stopped'});
   return send(res,backup.enabled && !backup.ok ? 503 : 200,backup);
 }
 if(req.method==='GET'&&req.url==='/health')return send(res,200,{ok:true,service:'cs2-agent-bridge'});
 if (req.method === 'GET' && req.url === '/ui') {
   // Browser chat page: IMGUI text fields cannot take IME (Chinese) input,
   // so typing happens here and the in-game window mirrors the events.
   const html = `<!DOCTYPE html><html lang="zh-CN"><head><meta charset="utf-8">
<title>CS2 MCP 助手</title><style>
body{background:#1c2331;color:#dfe6f2;font-family:"Microsoft YaHei UI","Microsoft YaHei",sans-serif;margin:0;display:flex;flex-direction:column;height:100vh}
header{padding:10px 16px;background:#232c3f}h1{font-size:16px;margin:0}
#bar{padding:8px 16px;display:flex;gap:8px;align-items:center;background:#1a2130}
#log{flex:1;overflow-y:auto;padding:12px 16px;font-size:14px;line-height:1.6}
#log div{margin:2px 0;padding:4px 8px;border-radius:4px;background:#232c3f;white-space:pre-wrap}
#in{display:flex;gap:8px;padding:10px 16px;background:#1a2130}
textarea{flex:1;height:64px;resize:none;background:#232c3f;color:#dfe6f2;border:1px solid #35405c;border-radius:6px;padding:8px;font-family:inherit}
button{background:#3b6ea5;color:#fff;border:0;border-radius:6px;padding:8px 18px;cursor:pointer}
input{background:#232c3f;color:#dfe6f2;border:1px solid #35405c;border-radius:6px;padding:6px 8px;font-family:inherit}
#st{color:#8fd3a7}</style></head><body>
<header><h1>CS2 MCP 助手（浏览器聊天 · 支持中文输入）</h1></header>
<div id="bar">会话 ID <input id="sid" size="24"><button id="conn">连接</button><span id="st">未连接</span></div>
<div id="log"></div>
<div id="chips" style="padding:8px 16px 0;display:flex;gap:6px;flex-wrap:wrap">
<button class="chip" data-m="查询城市概况、资金和当前告警">📊 概况</button>
<button class="chip" data-m="检查并修复城市告警">🚧 修告警</button>
<button class="chip" data-m="暂停模拟">⏸️ 暂停</button>
<button class="chip" data-m="恢复模拟运行">▶️ 继续</button>
<button class="chip" data-m="截一张当前城市画面给我">📷 截图</button>
<button class="chip" data-m="给出全图529格的布局规划建议">🗺️ 规划建议</button>
</div>
<div id="in"><textarea id="msg" placeholder="输入中文消息，或点上方快捷指令；Enter 发送"></textarea><button id="send">发送</button></div>
<style>.chip{background:#2a3550;color:#cfd8ea;border:1px solid #3a4670;border-radius:14px;padding:4px 12px;font-size:12px;cursor:pointer;font-family:inherit}
.chip:hover{background:#3a4670}</style>
<script>
document.querySelectorAll('.chip').forEach(b=>b.onclick=()=>{msg.value=b.dataset.m;document.getElementById('send').onclick();});
</script>
<script>
const log=document.getElementById('log'),sid=document.getElementById('sid'),st=document.getElementById('st'),msg=document.getElementById('msg');
let es=null;
function append(t){const p=document.createElement('div');p.textContent=t;log.appendChild(p);log.scrollTop=log.scrollHeight;}
document.getElementById('conn').onclick=()=>{if(es)es.close();es=new EventSource('/events?sessionId='+encodeURIComponent(sid.value));
 es.onopen=()=>st.textContent='已连接 · '+sid.value;
 es.onmessage=e=>{try{const d=JSON.parse(e.data);
if(['session_state','operation_started','completed','stop_requested'].includes(d.type))return;
const t=d.text||d.error||d.message||d.tool;if(!t)return;
append('['+(d.type==='agent_text'?'助手':d.type==='user_message'?'我':d.type==='tool_result'?'工具结果':d.type||'event')+'] '+t);}catch{}};
 es.onerror=()=>st.textContent='连接断开';};
document.getElementById('send').onclick=async()=>{const message=msg.value.trim();if(!message)return;
 try{const r=await fetch('/chat',{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify({sessionId:sid.value,message})});const j=await r.json();
 if(j.error)append('[错误] '+j.error);else append('[我] '+message+(j.operationId?'（操作 '+j.operationId.slice(0,8)+'…）':''));}catch(err){append('[错误] '+err)}
 msg.value='';};
msg.addEventListener('keydown',e=>{if(e.key==='Enter'&&!e.shiftKey){e.preventDefault();document.getElementById('send').onclick();}});
</script></body></html>`;
   res.writeHead(200, {'Content-Type':'text/html; charset=utf-8','Cache-Control':'no-store'});
   return res.end(html);
 }
 if (req.method === 'GET' && req.url.split('?')[0] === '/logs') {
   const params = new URL(req.url, 'http://localhost').searchParams;
   const [chat, jobs, tools] = await Promise.all(['chat','job','mcp-tools'].map(readLogs));
   const starts = new Map(jobs.filter(row => row.type === 'operation_started')
     .map(row => [row.operationId, row]));
   const exportId = params.get('export');
   const limit = Number(params.get('limit') ?? 200);
   if (!Number.isInteger(limit) || limit < 1 || limit > 1000)
     return send(res,400,{error:'limit must be 1-1000'});
   const rows = [...chat, ...jobs, ...tools.filter(row => row.callId).map(row =>
     ({kind:'tool', ...row}))].map(row => {
       const start = starts.get(row.operationId);
       return {...row, sessionId:row.sessionId ?? start?.sessionId, cityId:row.cityId ?? start?.cityId};
     }).filter(row => ['operationId','sessionId','cityId'].every(key =>
       !params.has(key) || params.get(key) === row[key]) &&
       (!exportId || row.operationId === exportId) &&
       (!params.has('from') || row.at >= params.get('from')) &&
       (!params.has('to') || row.at <= params.get('to'))).sort((a,b) => a.at.localeCompare(b.at));
   return send(res,200,exportId ? {operationId:exportId,events:rows} :
     {count:rows.length,events:rows.slice(-limit)});
 }
 if(req.method==='GET'&&req.url.startsWith('/operations/recent')){const u=new URL(req.url,`http://${req.headers.host}`),limit=Number(u.searchParams.get('limit')||20);return send(res,200,{operations:[...operations.values()].slice(-limit).reverse()});}
 if (req.method === 'POST' && req.url === '/operations/restore') {
   const {operationId,confirm} = await body(req);
   if (!operationId || confirm !== true) return send(res,400,{error:'operationId and confirm=true are required'});
   if (process.env.CS2_ALLOW_RESTORE !== 'true' || mode === 'readonly')
     return send(res,403,{error:'Restore disabled'});
   if (running.size) return send(res,409,{error:'Stop active tasks before restoring'});
   const rows = await readLogs('job');
   const backup = rows.find(row => row.operationId === operationId && row.type === 'operation_started')?.backup;
   if (!backup?.ok || !backup.name) return send(res,404,{error:'No confirmed backup'});
   const headers = {'X-CS2MCP-Token':process.env.CS2MCP_TOKEN || ''};
   const list = await gameFetch(gameBridge + '/game/saves',{headers,signal:AbortSignal.timeout(12000)});
   if (!list.ok) return send(res,502,{error:'Save list unavailable'});
   const {saves} = await list.json();
   const matches = saves.filter(s => (s.name ?? s.displayName) === backup.name &&
     s.id && (!backup.saveId || s.id === backup.saveId));
   if (matches.length !== 1) return send(res,409,{error:'Backup missing or ambiguous'});
   if (running.size) return send(res,409,{error:'Task started during lookup'});
   const saveId = matches[0].id;
   const loaded = await gameFetch(gameBridge + '/game/load?saveId=' + encodeURIComponent(saveId),
     {method:'POST',headers,signal:AbortSignal.timeout(12000)});
   const result = await loaded.json();
   const event = {type:'operation_restore',operationId,saveId,name:backup.name,result};
   await log('job',event);
   return send(res,loaded.status,event);
 }
 if (req.method === 'GET' && req.url.startsWith('/selection')){const u=new URL(req.url,`http://${req.headers.host}`),sessionId=u.searchParams.get('sessionId');return send(res,200,{sessionId,selection:selections.get(sessionId)||{mode:'none',stayInside:false,entities:[],polygon:[]}});}
 if (req.method === 'POST' && req.url === '/announce') {
   // Progress feed for the in-game window: the external agent (WorkBuddy)
   // announces what it is doing so the mayor sees it without leaving the game.
   const d = await body(req);
   if (typeof d.sessionId !== 'string' || !d.sessionId.trim() ||
       typeof d.text !== 'string' || !d.text.trim() || d.text.length > 2000)
     return send(res,400,{error:'sessionId and text (max 2000 chars) are required'});
   const event = {type:'agent_text',sessionId:d.sessionId,text:d.text.trim().slice(0,2000)};
   await log('job',event);
   publish(d.sessionId,event);
   return send(res,202,{accepted:true});
 }
 if(req.method==='GET'&&req.url.startsWith('/events')){const u=new URL(req.url,`http://${req.headers.host}`),sessionId=u.searchParams.get('sessionId');if(!sessionId)return send(res,400,{error:'sessionId is required'});await log('job',{type:'sse_connect',sessionId});res.writeHead(200,{'Content-Type':'text/event-stream; charset=utf-8','Cache-Control':'no-cache',Connection:'keep-alive'});res.write(': connected\n\n');const active = running.get(sessionId);
 let gameBridgeOk=false;try{const ping=await gameFetch(gameBridge+'/ping',{signal:AbortSignal.timeout(2000)});gameBridgeOk=ping.ok;}catch{}
 res.write('data: '+JSON.stringify({type:'session_state',operationId:active?.operationId,busy:Boolean(active),provider:process.env.CS2_AGENT_PROVIDER||'CODEX',bridge:gameBridgeOk})+'\n\n');
 const id=randomUUID();subscribers.set(id,{res,sessionId,expires:Date.now()+1800000});res.on('close',()=>subscribers.delete(id));return;}
 if(req.method==='POST'&&req.url==='/chat'){const d=req.chatInput;if(!d.message||!d.sessionId)return send(res,400,{error:'sessionId and message are required'});const provider=d.provider||process.env.CS2_AGENT_PROVIDER||'CODEX',operationId=randomUUID(),startedAt=Date.now();running.set(d.sessionId,{operationId});
 const backup=await queueBackup(d.sessionId,operationId);
 if(running.get(d.sessionId)?.operationId !== operationId) return send(res,409,{error:'Cancelled'});
 if(backup.enabled&&!backup.ok){
   running.delete(d.sessionId);
   await log('job',{type:'backup_failed',sessionId:d.sessionId,operationId,backup});
   return send(res,503,{error:'Backup failed',operationId});
 }
 const op={operationId,sessionId:d.sessionId,cityId:d.cityId||null,provider,startedAt:new Date(startedAt).toISOString(),status:'running',backup};rememberOperation(op);await log('job',{type:'operation_started',...op});publish(d.sessionId,{type:'operation_started',...op});await log('chat',{operationId,sessionId:d.sessionId,cityId:d.cityId||null,role:'user',provider,message:d.message,selection:d.selection||null});publish(d.sessionId,{type:'user_message',operationId,sessionId:d.sessionId,provider,message:d.message,selection:d.selection||null});if(running.get(d.sessionId)?.operationId !== operationId) return send(res,409,{error:"Cancelled"});
 try{const child=runProvider(provider,{operationId,sessionId:d.sessionId,cityId:d.cityId||null,message:d.message,selection:d.selection||null,backup},async event=>{const e={...event,operationId,sessionId:d.sessionId,cityId:op.cityId,provider,durationMs:Date.now()-startedAt};if(running.get(d.sessionId)?.operationId !== operationId) return;
 if(event.type==='completed'){running.delete(d.sessionId);op.status=event.exitCode===0?'completed':'failed';op.durationMs=Date.now()-startedAt;}if(event.type==='error')op.error=event.error;publish(d.sessionId,e);await log('job',e).catch(console.error);});running.set(d.sessionId,{child,operationId});return send(res,202,{accepted:true,sessionId:d.sessionId,provider,operationId,backup});}catch(e){running.delete(d.sessionId);op.status='failed';op.error=e.message;op.durationMs=Date.now()-startedAt;await log('job',{type:'launch_failed',operationId,sessionId:d.sessionId,error:e.message,durationMs:op.durationMs});publish(d.sessionId,{type:'error',operationId,sessionId:d.sessionId,error:e.message});return send(res,503,{error:e.message,operationId});}}
 if (req.method === 'POST' && req.url === '/selection') {
   const d = await body(req);
   if (typeof d.sessionId !== 'string' || !d.sessionId.trim() || !validSelection(d))
     return send(res,400,{error:'Invalid session or selection'});
   if (running.has(d.sessionId)) return send(res,409,{error:'Stop before changing selection'});
   const selection = {mode:d.mode || 'none', stayInside:d.stayInside,
     entities:d.entities ?? [], polygon:d.polygon ?? []};
   selections.set(d.sessionId,selection);
   const event = {type:'selection_changed',sessionId:d.sessionId,selection};
   await log('job',event);
   publish(d.sessionId,event);
   return send(res,200,{sessionId:d.sessionId,selection});
 }
 if (req.method === 'POST' && req.url === '/events') {
   const {sessionId, operationId, type, text, tool, callId, status, error} = await body(req);
   if (!['agent_text','tool_call','tool_result','provider_log'].includes(type))
     return send(res,400,{error:'Unsupported external event'});
   const current = running.get(sessionId);
   if (!current?.child || current.operationId !== operationId)
     return send(res,409,{error:'Operation inactive'});
   const event = {sessionId,operationId,type,text,tool,callId,status,error};
   await log('job',event);
   if (running.get(sessionId) === current) publish(sessionId,event);
   return send(res,202,{accepted:true});
 }
 if(req.method==='POST'&&req.url==='/stop'){const d=await body(req);const active=running.get(d.sessionId);const op=operations.get(active?.operationId);
 if(op){op.status='stopped';op.durationMs=Date.now()-Date.parse(op.startedAt);}
 active?.child?.kill();running.delete(d.sessionId);publish(d.sessionId,{type:'stop_requested',operationId:active?.operationId,sessionId:d.sessionId});if(active) await log('job',{type:'stop_requested',operationId:active.operationId,sessionId:d.sessionId});
 return send(res,202,{accepted:true,stopped:Boolean(active),operationId:active?.operationId});}
 send(res,404,{error:'not found'});
}catch(e){send(res,e.status || 500,{error:e.message});}});
server.listen(port,'127.0.0.1',()=>{
  const actualPort = server.address().port;
  console.log(`cs2-agent-bridge listening on http://127.0.0.1:${actualPort}`);
  if (process.send) process.send(actualPort);
});
