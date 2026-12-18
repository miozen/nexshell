# NRP-1 基础诊断体系设计

- **状态**：已实现，等待用户审阅。
- **基线**：`dev` @ `0c62b87cc68b8c17d9ef423dc5a61c02b81f2312`。
- **前置**：任务 A（NRP-0R 补充修订）已完成并通过内部一致性检查；D-NRP-11～19 已写入 `docs/DECISIONS.md`。
- **目标**：让 A/B 类偶发故障在下次出现时具备可定位的现场信息；不把结构性风险写成已确认根因。
- **边界**：只观测，不修复输入/输出行为，不进入 NRP-1B。

## 1. 设计原则

1. **轻量优先**：固定名称计数器 + 固定容量事件环；高频详细事件默认关闭。
2. **业务隔离**：诊断失败不抛到业务链路；不参与输入队列、ACK、输出调度、连接状态机或 WebView2 恢复。
3. **关联可追溯**：Session ID、Session Epoch、Connection Attempt ID、Page Epoch、Backend、Event Sequence、单调时间戳同时进入事件与快照。
4. **隐私最小化**：不记录密码、私钥、Token、完整命令、键盘输入、粘贴内容、终端输出正文、文件内容、非必要主机名/IP/用户名/远程路径。
5. **证据分级**：能观测“入队/写入/读取/提交/解析”的阶段差异，但不把“入队成功”表述为“远端执行成功”。

## 2. 组件与文件

| 文件 | 职责 |
| --- | --- |
| `win/Diagnostics/DiagnosticModel.cs` | 后端/输入来源枚举、固定计数器、诊断事件、固定容量环、单调时钟、文本脱敏 |
| `win/Diagnostics/SessionDiagnostics.cs` | 单会话计数器、关联标识、事件记录、详细事件开关、快照生成 |
| `win/Diagnostics/DiagnosticSnapshot.cs` | 快照模型、本地 JSON 写入、最多保留 5 份 |
| `win/Terminal/TerminalSerialWriter.cs` | 输入入队、队列深度/峰值、写入开始/完成/失败、resize、worker 退出观测 |
| `win/Terminal/TerminalOutputBatcher.cs` | 输出入队、合批、丢弃块/字节、队列峰值观测；**丢弃策略未改变** |
| `win/Terminal/ConnectionLifecycle.cs` | 暴露只读 `Epoch` 供关联；代次语义未改变 |
| `win/TerminalSession.cs` | 连接/输入/输出/桥/WebView2/焦点/生命周期聚合埋点与快照入口 |
| `win/MainWindow.xaml.cs` | 「帮助 → 生成诊断快照…」入口，命令发送/标签切换观测，输入目标不一致观测 |
| `win/web/terminal.html` | xterm.js `write` 解析回调计数；只暴露数字快照，不传输正文 |

## 3. 关联标识与语义

| 字段 | 来源 | 语义 |
| --- | --- | --- |
| `SessionId` | `TerminalSession.SessionId` | 标签会话稳定 ID，不随标签顺序漂移 |
| `SessionEpoch` | `SessionDiagnostics.AdvanceSessionEpoch()` | 连接成功发布后递增，仅用于把旧连接阶段与新阶段区分开 |
| `ConnectionAttemptId` | `ConnectionLifecycle.Begin()` 的 Epoch | 每次连接尝试递增；旧尝试结果仍由原代次闸门作废 |
| `PageEpoch` | JS `ready` 消息 | 页面 listener 就绪次数；不等同于连接状态 |
| `Backend` | `DiagnosticBackend` | `SshNet` / `OpenSsh` / `Local` / `Unknown` |
| `Sequence` | `Interlocked.Increment` | 单会话事件序号 |
| `MonoTimestamp` | `Stopwatch.GetTimestamp()` | 单调时钟；墙上时间只用于快照文件名与人工阅读 |

输入状态采用 D-NRP-14 的语义方向，但 NRP-1 **不实现状态机**：当前快照只能通过计数器区分 `Pending`（已入队）、`Writing`（WriteStarted 与 WriteCompleted 的差值）、`Written`（WriteCompleted）、`Failed`（WriteFailed）、`Unknown`（WriteUnknown）与 `Cancelled`（由生命周期事件推断）。`Unknown` 不触发自动重发。

## 4. 计数器分类

- **输入**：`InputEvents`、`InputBytes`、`InputEnqueued`、`InputRejected`、`InputInvalidEpoch`。
- **写入/resize**：`WorkerStarted/Exited`、`WriteStarted/Completed/Failed/Unknown`、`ResizeRequested/Completed`。
- **输出**：`OutputReads`、`OutputReadBytes`、`OutputEnqueued`、`OutputBatches`、`OutputDroppedChunks/Bytes`、队列峰值。
- **Bridge**：`OutputBridgePosts/Failures`、`OutputPendingMessages`、`BridgeExceptions`。
- **前端聚合**：`FrontendOutMessages`、`FrontendWriteCalls`、`FrontendParseCallbacks`、`FrontendBridgeFailures`；由快照时读取 xterm.js 累计值后按增量写入。
- **焦点/输入路由**：`FocusRestoreCalls`、`TabSwitchEvents`、`CommandSendEvents`、`InputTargetMismatchObservations`。
- **连接与生命周期**：`ConnectAttempts/Failures/Published`、`ConnectFailures`、`DisconnectCalls`、`DisposeCalls`、`StaleCallbackObservations`。
- **WebView2**：`WebViewInitStarted/Failures`、`WebView2ProcessFailedEvents`、`RendererUnresponsiveEvents`、`PageEpochAdvances`、`PageReadyEvents`。
- **读泵**：`ReadPumpStarted/Exited`。

前端计数为页面启动以来累计值。重复生成快照时只应用增量；若页面重载导致计数归零，记录 `frontend_counter_reset`，防止重复累计。

## 5. 链路覆盖

### 5.1 输入

- `OnWebMessageReceived("in")` / `SendCommandBoxText` → `WriteInput` → `TerminalSerialWriter.EnqueueInput` → worker → `WriteRawInputBytes` → SSH/OpenSSH/Local 后端。
- 非活动会话收到 `in` 消息时记录 `InputTargetMismatchObservations`，用于观察 R016；**不改变焦点或输入路由行为**。
- `WriteRawInputBytes` 对缺少后端流的路径记录 `WriteUnknown`，对异常记录脱敏摘要；业务侧仍按原逻辑标记连接不可用。

### 5.2 输出

- 三个读泵分别记录 `ReadPumpStarted/Exited`、读取次数和字节数。
- `TerminalOutputBatcher` 记录入队、合批、丢弃块/字节与队列峰值；原有 2 MiB 上限和最旧块丢弃策略未改。
- `PostWebMessage` 记录提交成功/异常；`EnqueueOrPost` 记录 ready 前积压消息峰值与溢出事件。

### 5.3 WebView2 与前端

- SDK 版本为 `1.0.3065.39`，快照中的 `BrowserVersion` 来自 `CoreWebView2.Environment.BrowserVersionString`，即实际 Runtime 版本；读取失败保留「未读取」。
- 只订阅 `ProcessFailed` 做观测，区分 `RenderProcessUnresponsive` 与进程退出类事件；不 Reload、不重建、不自动恢复。
- `terminal.html` 用 `term.write(data, callback)` 统计解析完成回调；callback 只用于计数，不阻塞、不 ACK、不触发重发。页面暴露 `window.pixDiagSnapshot()`，返回 `{ out, writes, parsed, failed }` 四个累计数字。

## 健康维度与实现关系

NRP-0R 定义了多维健康契约，NRP-1 只提供支撑指标，不产出最终健康判定：

| 维度 | NRP-1 可观测信号 |
| --- | --- |
| SSH Transport / Channel-PTY | `ConnectAttempts/Failures/Published`、`Backend`、连接失败事件 |
| 输入写入链路 | `InputEvents/Enqueued/Rejected`、`WriteStarted/Completed/Failed/Unknown`、队列深度/峰值 |
| 输出读取链路 | `OutputReads/ReadBytes`、`OutputBatches`、`OutputDroppedChunks/Bytes` |
| WebView2 Bridge / xterm.js | `OutputBridgePosts/Failures`、前端 4 项计数、`PageEpoch`、`BrowserVersion`、`ProcessFailed` |
| Session Lifecycle | `LifecycleState`、`DisconnectCalls/DisposeCalls`、`StaleCallbackObservations` |
| 焦点与输入路由 | `FocusRestoreCalls`、`TabSwitchEvents`、`InputTargetMismatchObservations` |

> 完整的多维健康状态判定属于 NRP-3；NRP-1 不把某个计数器阈值直接解释为健康结论。

## 6. 详细事件开关

- 默认关闭：`SessionDiagnostics.DetailedEventsEnabled == false`。
- 启动前设置环境变量 `NEXSHELL_DIAGNOSTICS_VERBOSE=1` 后开启高频详细事件；仅用于临时复现。
- 即使开启，事件环仍固定 256 条，`DiagnosticText.Sanitize` 仍会脱敏；不会落盘逐条日志。

## 7. 快照写入

- 入口：汉堡菜单 →「帮助 → 生成诊断快照…」。
- 目录：`%APPDATA%\NexShell\diagnostics`；失败时退化到临时目录。
- 文件名：`nexshell-diagnostic-yyyyMMdd-HHmmss-fff.json`，最多保留 5 份。
- 内容：应用/框架/系统版本、会话列表及上述关联标识、聚合计数器、最近事件、队列与丢弃字节数。
- 写入失败静默降级并在 UI 提示，不影响终端。

## 8. 验证覆盖

- 单元测试：固定容量事件环顺序、并发计数、峰值 CAS、关联字段、脱敏、单调时钟、输入/输出管线计数、生命周期 Epoch、快照写入与保留份数。
- 自动化回归：`dotnet test win/tests/NexShell.Tests.csproj -c Release`，125/125 通过。
- 生产构建：`dotnet build win/NexShell.csproj -c Release -f net10.0-windows -r win-x64`，0 警告 / 0 错误。
- 未执行：真实生产服务器连接、A/B 故障复现、NRP-1B 隔离环境、人工 GUI 故障注入。

## 9. 明确禁止项落实情况

未实现有界输入队列、ACK 流控、输出丢弃策略修改、Resize 替换、新连接状态机、取消/释放/重连机制、WebView2 自动恢复、焦点行为修改、SFTP/SCP 重构、HostKey 策略修改、遥测、NRP-1B 环境搭建、版本 bump、发布、合并 main、commit/push。
