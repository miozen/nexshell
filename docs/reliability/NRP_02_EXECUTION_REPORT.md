# NRP-2 执行报告：终端输入输出可靠性整改

> 阶段：NRP-2（终端输入输出管线整治）
> 授权：D-NRP-26（2026-12-18，用户在 GUI 基线缺失下授权进入 NRP-2，以源码证据 + 自动化测试 + Release 构建为主验证，后续构建发现问题再处理）
> 审计基线：`dev` / HEAD `0c62b87`
> 方案：方案 B（D-NRP-12）——保留 `TerminalSession` 为会话协调者，仅对 `Terminal.*` 协作类与输入/输出方法做局部重构，不整体重写。

## 1. 范围与边界

### 1.1 本轮实施项

| 风险 | 主题 | 实施 |
| --- | --- | --- |
| R001 | 输入队列无界 | `TerminalSerialWriter` 有界化（条目数 + 字节数双上限），超限整段明确拒绝 |
| R002 | 同步写阻塞连带 resize | resize 与输入写入交错调度，避免被长输入串饿死 |
| R003 | 入队成功被当作发送成功 | 输入状态语义（Pending/RejectedFull/RejectedClosed），区分入队与写出 |
| R004 | 输出静默丢弃最旧块 | 丢弃改为明确上报失同步 + 诊断（**部分**：ACK 流控暂缓） |
| R006 | 反射访问私有 `_channel` | 改用公开 `ShellStream.ChangeWindowSize`，移除反射 |

### 1.2 明确不在本轮范围

- **端到端 ACK 流控（D-NRP-13）**：须先验证 SSH.NET 接收窗口、内部缓冲与真实背压传播能力；NRP-1B GUI 基线未采集，前置未完成，不得借 D-NRP-26 绕开。R004 仅做"消除静默丢弃"，不实现 ACK 协议、水位或上游背压。
- **R016 焦点/输入路由（D-NRP-18）**：保持 P2/Suspected，先诊断、后复现；未改任何焦点行为。
- **命令框清空/历史记录行为**：保持不变，留待有 GUI 证据的独立切片（R003 只做状态语义与反馈，不改 UX 行为）。
- **WebView2 自动恢复、有界 ACK 队列等核心行为**：未实施。
- **NRP-3/4/5、提交/推送、版本号、发布**：未执行。

## 2. 实现细节

### 2.1 R001 / R003 — `win/Terminal/TerminalSerialWriter.cs`

- 新增 `InputEnqueueStatus` 枚举：`Pending`（已入队，非已写出）、`RejectedFull`（容量拒绝）、`RejectedClosed`（已释放/非法）。
- 队列双上限：默认 `DefaultMaxQueuedItems=4096`、`DefaultMaxQueuedBytes=1 MiB`，均可在构造时覆盖。入队在 `_queueLock` 内检查条目数与字节数，任一超限即整段拒绝，**不部分入队、不静默截断**。
- 拒绝时：`InputRejected++`、`InputQueueRejectedFull++`、记录 `input_queue_full` 事件（仅含计数，无正文），并通过 `onInputRejected` 回调向会话上报可感知提示。
- 新增可观测属性：`QueuedBytes`、`PeakQueuedBytes`、`RejectedFullCount`、`PeakQueueDepth`。
- 保留现有 `EnqueueInput(byte[])`/`EnqueueResize`/`Dispose` 公共签名，向后兼容；新增带 `out status` 的重载。

### 2.2 R002 — resize 解耦

- `WorkerLoop` 每轮 `WaitAsync` 后先 `FlushPendingResize`，每条输入写入后再冲刷一次，drain 结束后再冲刷一次。
- resize 仍合并为最新值、仍在同一 worker 内发送，**未引入未经验证的并发 Channel 写入**（D-NRP-15）。
- 记录 `ResizeFailed` 诊断与 `resize_failed` 事件（脱敏异常摘要）。
- 限制：若单次底层同步写本身长期阻塞，worker 内的 resize 仍会延后至该次写返回；SSH.NET 无公开 API 可靠终止该阻塞，属 NRP-3/NRP-1B 验证范围，本轮不宣称解决。

### 2.3 R004 — 消除静默丢弃（`win/Terminal/TerminalOutputBatcher.cs`）

- 构造新增可选 `Action<int> onDesync`。
- 保留 2 MiB 上限作为最后内存保护；每次丢弃累计字节数，在锁外聚合为**一条**上报（`OutputDesyncReported++`、`output_desync` 事件含字节数、`onDesync` 回调），避免逐块风暴。
- 修复锁内提前 `return` 会跳过失同步上报的缺陷（`_drainSignaled` 分支改为设标志而非 return）。
- `TerminalSession.ReportTerminalDesync`：首次丢弃设置 `LifecycleState=Desynchronized` 并写日志、状态栏提示；**不自动发送 clear/reset 或任何 Shell 命令**（D-NRP-16）。
- 重连/断开时重置 `_terminalDesynced`。

### 2.4 R006 — 公开 resize API（`win/TerminalSession.cs`）

- 移除字段 `_channel`、`_windowChange`，移除 `CacheChannelReflection` 方法及其调用。
- `SendPtyResizeSync` 改用 `_shell?.ChangeWindowSize(cols, rows, 0, 0)`；shell 缺失或异常均记录 `ResizeFailed` 诊断，不再静默吞掉。
- 已核验本地 `SSH.NET 2026.0.1`（`Renci.SshNet.xml`）含公开 `ShellStream.ChangeWindowSize(UInt32,UInt32,UInt32,UInt32)`。
- `WriteInput` 改用带 `out status` 的入队 API：`RejectedClosed` 才 `MarkSessionUnavailable`；`RejectedFull` 由回调明确上报，不误判为连接断开。

### 2.5 诊断计数器（`win/Diagnostics/DiagnosticModel.cs`）

追加（仅追加，不改变既有序号）：`InputQueueRejectedFull`、`ResizeFailed`、`OutputDesyncReported`。

## 3. 验证结果（本轮实跑）

| 验证项 | 命令 | 结果 |
| --- | --- | --- |
| Release 构建（win-x64） | `dotnet build win/NexShell.csproj --configuration Release --framework net10.0-windows --runtime win-x64 --nologo` | **0 错误 / 0 警告** |
| 全部自动化测试 | `dotnet test win/tests/NexShell.Tests.csproj --configuration Release --nologo` | **133/133 通过**（原 125 + 新增 8，失败 0，跳过 0） |
| diff 检查 | `git diff --check` | 通过（仅 LF→CRLF 提示） |
| 版本一致性 | `bash scripts/check-product-version.sh` | 通过 |
| 公开 API 核验 | 本地 `Renci.SshNet.xml` + 反射单测 | `ChangeWindowSize` 公开存在，反射字段已移除 |

**新增测试**（`win/tests/Nrp2TerminalPipelineTests.cs`，8 项）：有界队列条目上限、字节上限整段拒绝、Pending 状态语义、resize 不被长输入串饿死、丢弃上报字节数、预算内不误报失同步、公开 resize API + 反射字段移除、默认上限足够正常粘贴。

**产物**：`D:\20_Projects\pixshell\win\bin\Release\net10.0-windows\win-x64\NexShell.exe`（本轮最新构建）。

## 4. 证据边界与未决项

- A/B 类故障（输入无回显 / Enter 无响应）**仍未复现、根因未确认**；本轮整改基于 NRP-0 结构风险（Code-Confirmed），非实机确认根因。
- Reproduced 仍为 0；未关闭风险统计仍为 15（P1 7 + P2 8），Resolved 1；本轮不标记任何项 Resolved。
- 无 GUI 基线、无实机验证：`R001–R004/R006` 的"已修"为代码级收敛，真实 SSH / WebView2 / xterm.js 端到端行为待后续实机与 NRP-5 故障注入、NRP-6 独立审查、NRP-7 稳定版验收关闭。
- 后续构建/使用若发现问题，按 D-NRP-26 以新切片登记处理。

## 5. 退出条件评估

| NRP-2 退出条件（整改计划） | 本轮状态 |
| --- | --- |
| 队列有界 | 已达成（代码+单测） |
| 溢出/写失败可感知且不污染命令历史 | 部分达成（拒绝回调 + 状态；命令历史行为未改） |
| 大量输出下终端状态与远端一致 | 未达成（ACK 暂缓，待实机） |
| resize 生效 | 部分达成（公开 API + 静态证据；待实机） |
| 无历史积压输入在重连后自动写出 | 待实机验证 |
| R001–R004 状态 Resolved 或有 Environment-Limited 记录 | 保持未关闭 + 待实机记录（不标 Resolved） |

**结论**：NRP-2 代码整改切片完成并通过自动化验证；阶段尚未整体关闭，剩余项受 GUI/背压验证门禁约束。
