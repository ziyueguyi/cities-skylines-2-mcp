# CS2MCP Agent Handoff

## Next agent

On Windows with Node and PowerShell 7, install the locked dependencies using `npm --prefix mcp-server ci` and run `pwsh -NoProfile -File tests/verify-offline.ps1`. This runs the MCP suite, bridge smoke test, mock Codex adapter and standalone C# checks. The smoke test includes rejected saves and retries. The MCP suite checks cancelled operations, malformed selections and offline planning.

Run `pwsh -NoProfile -File tests/bridge-regressions.ps1` for the standalone C# geometry checks. The 12 grid checks and the shared selection checks passed locally. The latter cover stop margins, missing coordinates and cubic roads crossing a concave boundary. The game-specific adapter still requires the game's assemblies.

The user paused panel development. Keep the existing C# skeleton and defer further UI work until requested. Start with the offline checks below and the current configuration in agent-bridge/README.md. The earlier backlog is historical.

1. On a machine with the CS2 managed assemblies, compile the mod and verify the actual geometry checks, save-list refresh and restore behavior on a disposable city. Check whether the IMGUI module exists before enabling the optional window.
2. Verify Codex MCP environment inheritance and the real WorkBuddy adapter contract. WorkBuddy still requires an external JSONL executable. Confirm the provider cannot issue writes after cancellation and verify the permissions of the approval directory.
3. Check side effects outside the selection, especially road splits, demolition and terrain edits. Current checks are conservative estimates. Unsupported writes are blocked. Validate road previews against terrain and prefab constraints before adding construction support.
4. Check backup limits and recovery after interrupted saves. The bridge blocks new backups at the configured limit. Cleanup is manual. Verify logs and restoration using the recorded save ID. Do not capture screenshots for logs.

No game runtime or real provider session has been tested here.

## Current implementation and verification

This section supersedes the initial backlog below. Run `npm --prefix mcp-server test` and `npm --prefix agent-bridge test` from the repository root. After building MCP, run `npm --prefix agent-bridge run test:codex` with PowerShell 7 to check the adapter without invoking a model.

- MCP logs include one tool record per handler and associated HTTP records with the same callId. Agent exports include both. Image data is excluded.
- Automatic backups wait for a unique save ID. Destructive operations request a checkpoint after approval. CS2_BACKUP_LIMIT blocks new backups at the limit. Existing saves require manual cleanup.
- Agent MCP defaults to readonly. Construction requires CS2_MODE=construction. File approval is a local workflow for trusted processes. The provider can access the same directory.
- Stay inside covers ordinary roads, snapped roads, zoning, terrain, placement, picked buildings and road demolition, transit stops and new lines. Unsupported changes are rejected. The game rechecks snapped roads and transit positions before queuing. Other checks run in MCP.
- cs2_plan_roads generates offline centerlines for grids, rings, ramps, spirals and diamond interchanges.
- Use start-codex.ps1 or start-workbuddy.ps1 with an external JSONL adapter. See agent-bridge/README.md for settings. Verify the actual provider launches its MCP child with the operation environment.
- Set CS2_CHAT_UI=true in the game process. ChatWindow uses Unity IMGUI. Compile against the target game assemblies, then verify rendering, input focus, session reset, stop, reconnect and actual selection enforcement. This machine lacks the C# toolchain and game runtime.

> This file is the handoff marker for the next agent. Continue from here; do not restart the architecture.

## User goal

Keep the AI outside the game and provide an in-game chat/control console that can connect to external WorkBuddy and Codex Agents.

## Completed

- Existing MCP server exposes 106 CS2 tools through `mcp-server/`.
- Existing bridge is localhost-only HTTP at `127.0.0.1:8642`.
- Existing `cs2_terrain_edit` supports `Shift`, `Level`, `Soften`, `Slope`, and `dryRun`.
- README terrain limitation was corrected; terrain editing is no longer described as unsupported.
- Added `agent-bridge/`:
  - `src/server.mjs`: localhost HTTP bridge on port 8650.
  - `src/providers.mjs`: configurable external Provider process adapter.
  - `POST /chat` starts a configured Provider process.
  - `GET /events?sessionId=...` streams Server-Sent Events to the future game UI.
  - `POST /events` publishes Agent events.
  - `POST /stop` terminates the running Provider process.
- `GET /selection` and `POST /selection` maintain the session's Pick/area selection and `stayInside` flag.
- Each `/chat` now creates an `operationId`, performs an automatic pre-operation save by default, and records the backup result in `logs/job.jsonl`.
- Added `/logs` query/export, `/operations/recent`, operation duration/error fields. Screenshots are intentionally not saved.
- Added explicit-confirmation `/operations/restore`; it is disabled unless `CS2_ALLOW_RESTORE=true`.
- Added `start-agent-bridge.ps1` and `.cmd` launcher scripts.
  - `logs/chat.jsonl` and `logs/job.jsonl` record chat and job events.

## Not yet verified

Verification will happen later on another computer. Do not claim WorkBuddy or Codex integration is working until these are tested there:

The local Agent Bridge can be tested without opening the game with `cd agent-bridge; npm test`. It uses a mock `/game/save` endpoint and a mock Provider; this does not validate actual CS2 construction or the in-game UI.

```powershell
node --check agent-bridge/src/server.mjs
node --check agent-bridge/src/providers.mjs
$env:CS2_AGENT_PROVIDER = "CODEX"
$env:CS2_CODEX_COMMAND = "codex"
$env:CS2_CODEX_ARGS = "exec --json"
node agent-bridge/src/server.mjs
```

WorkBuddy uses the same contract, but its real executable and arguments must be confirmed on the target machine:

```powershell
$env:CS2_AGENT_PROVIDER = "WORKBUDDY"
$env:CS2_WORKBUDDY_COMMAND = "<actual WorkBuddy command>"
$env:CS2_WORKBUDDY_ARGS = "<actual JSON/streaming arguments>"
```

The Provider must read one JSON request from stdin and emit JSON events, one per line, on stdout. The current bridge also accepts plain stdout lines as `agent_text` events.

## Next implementation tasks

The user has delegated the remaining work to the next agent. Continue these items as a single roadmap, updating this file as each item is completed.

### Delegated backlog

1. Complete MCP tool-level logging: tool name, arguments, operationId, start/end, duration, success/failure and error.
2. Complete backup policy: one backup per continuous task, extra backup before destructive operations, failure policy, retention limit and configuration.
3. Add the C# in-game chat window code skeleton and client classes. Do not claim the UI is runtime-tested until CS2 can be opened.
4. Enforce `Stay inside` in the C# bridge for roads, buildings, demolish, zoning, terrain and transit mutations.
5. Add offline geometry/planning algorithms for grids, roundabouts, ramps, spirals and interchange templates.
6. Add water-source MCP schema, validation and dry-run responses; actual CS2 water mutation must wait for game API verification.
7. Add security controls: read-only/construction mode, dangerous-operation confirmation, token policy, allowlist, timeout and cancellation.
8. Add startup scripts and documentation for WorkBuddy, Codex, logs and troubleshooting.
9. Add a local simulated chat window if useful for testing Agent Bridge without CS2.
10. Add operation restore endpoint using the recorded backup name, but require an explicit confirmation and never auto-restore silently.

The user explicitly said the next agent should take over these items. Prioritize the offline-safe work first and leave clear notes for anything blocked by the unavailable game runtime.

### Priority 1: in-game chat UI

The C# panel model and SSE client are in `CS2MCP.Bridge/ChatPanel.cs`. Open via `BridgeSystem.Instance.OpenChat()` on the game thread. Bind the text field to Draft, provider selector to Provider, send to SendDraft(cityId), stop to Stop(), and the message list to History. Enable send when Connected and idle. BridgeSystem drains the queue each update and disposes the panel on load or shutdown. The next step is the visual binding and input focus integration. Compile with the game's managed assemblies and test reconnect during an active task, since the SSE server has no replay yet.

Implement a C# UI panel in `CS2MCP.Bridge`:

- input field, send button, stop button;
- scrollable conversation history;
- status: connecting/running/completed/error;
- sessionId bound to the current city/save;
- POST chat messages to `http://127.0.0.1:8650/chat`;
- consume `/events?sessionId=...` in a background thread;
- marshal UI updates back to the game main thread;
- reconnect when the bridge is unavailable.

Do not run an AI model inside the game process.

### Priority 2: safety boundary

- Add `selection` and `stayInside` state to the bridge.
- Reject build, demolish, move, zoning and terrain mutations outside the selected area.
- Require `dryRun` before terrain/water mutations.
- Add an explicit confirmation event before destructive operations.

### Priority 3: automatic backup and undo

- Detect mutating tools before execution.
- Save a named backup before the first Agent mutation after city load.
- Keep an operation record containing sessionId, tool, arguments, save name and result.
- Implement restore-backup first; implement inverse operations only for safe operations.

### Priority 4: missing gameplay features

- Move road nodes and segments.
- Move trees/props.
- Water-source create/edit/remove with radius and height limits.
- Roundabout and interchange templates.
- Improve grid planning and dry-run previews.

## Important constraints

- Preserve the existing localhost/token/POST security checks.
- Use native game tool pipelines where possible; do not mutate ECS entities directly for construction.
- Do not add API keys to the repository or game Mod.
- Do not mark external Agent integration as complete without a real target-machine test.
