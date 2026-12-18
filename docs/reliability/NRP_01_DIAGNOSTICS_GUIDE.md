# NRP-1 诊断使用指南

本指南用于在不连接生产服务器、不记录正文的前提下采集最小现场信息。诊断只增加观测，不改变 NexShell 的输入/输出/连接行为。

## 1. 开启与关闭

- 默认：仅固定计数器和固定容量事件环开启；高频详细事件关闭。
- 临时详细事件：启动 NexShell 前设置环境变量：

  ```powershell
  $env:NEXSHELL_DIAGNOSTICS_VERBOSE = "1"
  ```

  关闭：

  ```powershell
  Remove-Item Env:NEXSHELL_DIAGNOSTICS_VERBOSE
  ```

  详细事件只写入内存事件环，不逐条写磁盘。重启程序后开关按环境变量重新取值。

## 2. 生成快照

1. 复现问题前保持会话打开，避免关闭标签导致现场计数被隔离。
2. 打开汉堡菜单 →「帮助」→「生成诊断快照…」。
3. 程序读取每个会话的 WebView2 聚合计数和当前快照，写入本地 JSON，并弹出完整路径。
4. 默认目录：

   ```text
   %APPDATA%\NexShell\diagnostics
   ```

   最多保留 5 份，不上传、不遥测。

## 3. 快照字段速查

| 字段 | 怎么看 |
| --- | --- |
| `SessionId` | 标签会话稳定 ID；多标签问题先确认是否同一个会话 |
| `SessionEpoch` | 成功发布连接后递增；用于区分同标签的前后连接 |
| `ConnectionAttemptId` | 每次连接尝试的代次；旧尝试不会回填到新会话 |
| `PageEpoch` | JS `ready` 次数；与 SSH 是否连接无直接等价关系 |
| `Backend` | `SshNet` / `OpenSsh` / `Local` / `Unknown` |
| `Connected` | 当前 `Connected` 标志；`false` 不代表资源已物理释放 |
| `LifecycleState` | 本轮只有 `Active` / `Closing` / `Quarantined` / `Unknown`，不宣称 `Released` |
| `BrowserVersion` | 实际 WebView2 Runtime 版本；不是 NuGet SDK 版本 |
| `InputQueueDepth` / `InputQueuePeak` | 输入队列当前/峰值深度；本轮仍是无界队列，只观测不限制 |
| `OutputQueuedBytes` / `OutputPeakBytes` / `OutputDroppedBytes` | 输出缓冲与既有丢弃策略的观测值；本轮未改变丢弃行为 |
| `Counters` | 固定名称聚合计数 |
| `RecentEvents` | 最近最多 256 条脱敏事件，按序号递增 |
| `LastActivityMonoTimestamp` | 单调时钟，不与墙上时间混用 |

## 4. 关键计数器

### 输入链路

- `InputEvents`：进入 `WriteInput` 的输入事件数。
- `InputEnqueued` / `InputBytes` / `InputRejected`：入队成功次数、字节数、拒绝次数。
- `WriteStarted` / `WriteCompleted` / `WriteFailed` / `WriteUnknown`：串行写入阶段结果。入队成功不等于写入完成。
- `ResizeRequested` / `ResizeCompleted`：PTY 尺寸请求与执行次数。
- `CommandSendEvents`：命令框发送次数；与 `InputEvents` 对照可区分终端按键与命令框路径。
- `InputTargetMismatchObservations`：非活动会话收到 `in` 消息的次数，用于 R016 先诊断。

### 输出链路

- `OutputReads` / `OutputReadBytes`：后端读取次数与字节数。
- `OutputEnqueued` / `OutputBatches`：进入输出合批器与实际成批次数。
- `OutputDroppedChunks` / `OutputDroppedBytes`：既有溢出策略实际丢弃量。
- `OutputBridgePosts` / `OutputBridgeFailures`：C# → WebView2 消息提交成功/失败。
- `OutputPendingMessages`：JS ready 前积压消息的峰值。
- `FrontendOutMessages` / `FrontendWriteCalls` / `FrontendParseCallbacks` / `FrontendBridgeFailures`：xterm.js 页面侧聚合计数，生成快照时采样。

### 连接、WebView2 与生命周期

- `ConnectAttempts` / `ConnectPublished` / `ConnectFailures`。
- `WebViewInitStarted` / `WebViewInitFailures` / `PageReadyEvents`。
- `WebView2ProcessFailedEvents` / `RendererUnresponsiveEvents`。
- `DisconnectCalls` / `DisposeCalls` / `StaleCallbackObservations`。
- `ReadPumpStarted` / `ReadPumpExited`、`WorkerStarted` / `WorkerExited`。

## 5. A 类：输入后没有字符回显

建议按以下顺序对照：

1. `PageEpoch > 0`、`BrowserVersion` 已读取、`BridgeExceptions == 0`：页面和桥基本就绪。
2. `InputEvents` 是否增长：不增长则问题更靠前（焦点/输入路由/前端未发出 `in`）。
3. `InputTargetMismatchObservations` 是否增长：若增长，优先怀疑 R016 所指的输入目标错误，但仍需复现验证。
4. `InputEnqueued` 是否增长：增长但 `WriteStarted` 不增长，重点看 worker 是否阻塞。
5. `WriteCompleted` 与 `WriteFailed/WriteUnknown`：区分已写入、失败、后端流缺失。
6. 前端 `FrontendWriteCalls` / `FrontendParseCallbacks` 主要反映输出解析；A 类不成回显时用于确认页面是否仍在消费输出。

注意：本轮 terminal 输入回显依赖远端 shell/PTY 回显，xterm.js 不会在本地替用户回显按键。`WriteCompleted` 只说明写入后端成功，不说明远端已执行。

## 6. B 类：能看到输入，Enter 后无响应

1. 确认 `InputEvents`、`InputEnqueued`、`WriteCompleted` 是否随 Enter 增长。
2. 若 `WriteCompleted` 增长但 `OutputReadBytes` 不增长，问题更可能在后端执行/读泵，而不是键盘焦点。
3. 若 `OutputReadBytes` 增长但 `OutputDroppedBytes` 也增长，说明既有丢弃策略正在丢待渲染数据；本轮只记录，不修复。
4. `OutputBridgePosts` 与 `FrontendOutMessages` 对照：前者是 C# 提交，后者是页面接收。
5. `FrontendWriteCalls` 与 `FrontendParseCallbacks` 对照：可观察 xterm.js 解析是否落后。
6. `OutputBridgeFailures`、`BridgeExceptions`、`WebView2ProcessFailedEvents` 非零时，先检查 WebView2/桥状态，但仍不能仅凭这些值认定 A/B 根因。

## 7. 隐私说明

- 快照不包含命令正文、键盘/粘贴内容、终端输出正文、文件内容、凭据或完整主机/用户/路径。
- `RecentEvents.Detail` 只含类别、字节数、异常类型名和经脱敏的短消息。
- 异常消息可能来自第三方库，`DiagnosticText.Sanitize` 会脱敏邮箱、IP、路径、引号内容和长 token；仍建议分享前快速浏览 JSON。
- 不要手工把终端日志、命令历史或密钥文件内容粘进快照。

## 8. 限制

- NRP-1 不判定 A/B 根因，不证明故障已修复。
- 不记录墙上时间事件序列；`CreatedAt` 仅用于人工识别快照文件。
- 不实现 ACK、有界队列、自动重发或 WebView2 自动恢复。
- 详细事件默认关闭；未设置环境变量时 `RecordDetailed` 事件不会出现。
- 页面重载会使前端累计计数归零，快照中会出现 `frontend_counter_reset` 事件。
