# CS2 external Agent bridge

The AI provider stays outside the game. An in-game chat window can POST messages to this bridge and subscribe to `/events?sessionId=...` for Agent text, tool progress, errors and cancellation.

`POST /chat`: `{ sessionId, message, selection }`

`POST /events`: `{ sessionId, operationId, type, ... }` for active operations only. Supported types are `agent_text`, `tool_call`, `tool_result` and `provider_log`.
`POST /stop`: `{ sessionId }`
`GET /selection?sessionId=...` and `POST /selection`: maintain the current Pick/area selection and `stayInside` safety flag.
`GET /logs?operationId=...&sessionId=...&cityId=...&from=...&to=...`: query or export operation events. `GET /operations/recent`: recent operations for the future in-game panel.
`POST /operations/restore`: restore an operation backup with `{ "operationId": "...", "confirm": true }`. Disabled by default; set `CS2_ALLOW_RESTORE=true`.

Chat and job events are stored as JSONL under `logs/`. Each operation records duration, failure reason and automatic backup information. Screenshots are intentionally not saved.

Each `/chat` creates an `operationId`. In construction mode the bridge requests a save and polls `/game/saves` for a unique matching name before launching the agent. The job log includes the save ID. A rejected request or missing save blocks launch. Use `CS2_AUTO_BACKUP=false` for isolated tests.

## Windows 配置与排查

Agent 施工模式下，财政、政策、持久设置、建造、交通和存档操作需要确认。设置 `CS2_REQUIRE_CONFIRM=true` 可让所有写入都要求确认，包括相机和模拟控制。明确的预览请求无需确认。

首次安装依赖后，在仓库根目录运行 `pwsh -NoProfile -File tests/verify-offline.ps1`。需要 PowerShell 7 和 Node.js。模拟服务使用系统分配的本机临时端口。

离线规划工具 `cs2_plan_roads` 在启用选区时返回 `outsideSelection`，列出未通过道路走廊检查的路段索引，从 0 开始。未启用选区时该字段为 null。

`CS2_BRIDGE_URL` 只接受 `http://127.0.0.1:端口` 或 `http://localhost:端口`。游戏请求拒绝 HTTP 重定向。

重启桥接后，`/operations/recent` 从任务日志恢复最近 1000 条启动记录。缺少结束事件的任务标为 `interrupted`，可按操作编号查询备份。

外部控制端可通过 `POST /approval` 提交 `sessionId`、`operationId`、`id` 和 `decision`。从事件流的 `approval_required` 读取编号并核对路径，选择 `approve` 或 `reject`。服务端按当前任务和有效期校验。此接口与文件确认共用同一请求。

在聊天窗口的 x,z 输入框填入空格分隔的顶点，例如 `0,0 100,0 100,100 0,100`。可在 id:version 输入框填入实体编号，例如 `42:3 51:1`。点击 Stay inside 并等待确认后发送任务。Clear 清除范围和已选实体。

桥接默认使用 `CS2_MODE=readonly`，允许离线规划并跳过自动存档。启用施工或恢复前设置 `CS2_MODE=construction`。恢复还需设置 `CS2_ALLOW_RESTORE=true`。

在游戏进程环境设置 `CS2_CHAT_UI=true` 后加载城市，点击左上角 CS2 MCP 打开窗口。窗口使用 Unity IMGUI，编译需游戏目录下的 UnityEngine.IMGUIModule.dll。目前按城市名称标记日志，重载城市会创建新会话。实机需检查输入焦点、中文字体和窗口层级。

使用 `./start-codex.ps1` 启动本机 Codex CLI。先登录并构建 MCP。默认脚本为每次调用传入 CS2 MCP 路径和环境变量名。使用 `./start-workbuddy.ps1 -Adapter <适配器.exe>` 启动 WorkBuddy 的外部适配器。两种脚本都从仓库根目录运行。

交通站点按吸附后的位置预留 16 米。新线路检查每个解析后的站点，线路经过的道路可以在选区外。拆除要求选中实体编号和版本，并校验独立建筑或路段的占地。

普通建路按直线或二次贝塞尔曲线检查整段走廊，`CS2_ROAD_MARGIN` 默认每侧预留 32 米。吸附建路额外预留吸附距离，检查游戏预览返回的曲线和预设宽度，并在游戏端入队前复核实际曲线。选区最多 256 个顶点。

通过 Agent 启动的 MCP 在批准拆除、地形修改、替换、删除、清除区划或切换存档后会请求额外备份。该备份计入数量上限。备份失败会阻止操作。日志中 `checkpoint` 记录包含任务编号和新存档 ID。

设置 `CS2_BACKUP_LIMIT=10` 可限制游戏列表中以当前格式命名的 Agent 备份数量。默认 0 表示不限。达到上限后桥接返回 503，保留原存档。可在游戏里整理旧存档后重试。同一桥接进程内的备份请求按顺序执行。

Agent 施工请求会在 MCP 日志目录生成一个独立的 `.pending` 文件。核对其中的操作编号、路径及参数后，在 60 秒内把该文件改名为同名 `.approved`。服务消费批准后将其改名为 `.used`。拒绝时等待超时即可。独立 MCP 可设置 `CS2_REQUIRE_CONFIRM=true` 启用相同流程。

在仓库根目录运行 `npm --prefix mcp-server ci` 和 `npm --prefix mcp-server run build`。在外部 Agent 的 MCP 配置里使用 `node` 启动 `mcp-server/dist/index.js` 的绝对路径。

启动前设置 `CS2_AGENT_PROVIDER` 为 `CODEX` 或 `WORKBUDDY`，再分别设置 `CS2_CODEX_COMMAND` 或 `CS2_WORKBUDDY_COMMAND` 指向适配器可执行文件。对应的 `CS2_CODEX_ARGS` 和 `CS2_WORKBUDDY_ARGS` 按空白分隔。适配器从 stdin 读取一行 JSON，向 stdout 输出逐行 JSON 事件。两个客户端的实际命令和协议需要在目标电脑核对。

运行 `./start-agent-bridge.ps1`。默认端口为 8650，游戏桥接端口为 8642。设置 `CS2_AGENT_TOKEN` 后，客户端须发送同值的 `X-CS2-Agent-Token`。游戏桥接使用独立的 `CS2MCP_TOKEN`。

Agent 子进程继承 `CS2_OPERATION_ID` 和 `CS2_SELECTION`。由该进程启动的 MCP 默认只读，设置 `CS2_MODE=construction` 可启用施工。独立 MCP 默认允许施工。选区限制支持地形笔刷、区划、普通建筑放置、建路、指定实体拆除、站点放置和新线路。区划按外接圆加一格余量检查，靠近边界的矩形可能被拒绝。其他修改会被拒绝。直接配置 `CS2_SELECTION` 时必须明确指定布尔值 `stayInside`。

遇到 401 时核对两端 Token。遇到 503 时检查游戏是否载入城市、存档列表是否刷新以及适配器路径。日志默认位于各进程工作目录下的 logs 文件夹。运行 `npm --prefix agent-bridge test` 可离线检查备份和消息链路。
