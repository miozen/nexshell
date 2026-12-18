# NRP-0R 成熟工程实践汇编

> 基于 `NRP_00R_REFERENCE_INDEX.md` 已核查的固定版本源码与官方文档。每项实践标注来源与证据等级；**不将第三方源码直接复制进 NexShell**，仅提炼机制与适配思路。

## 1. 输入链路：串行化、顺序、背压

### 1.1 写入串行化保证顺序（Tabby，已核查源码）
- 来源：`tabby-ssh/src/session/shell.ts:109-119`。
- 机制：`write()` 把每次底层写入链接到 `this.writing` Promise 链上——`this.writing = this.writing.then(() => shell.write(bytes)).catch(...)`。注释明确指出：不链式则多次原生写会**乱序到达通道**，破坏 ZMODEM 上传。
- 同一模式在 `baseTerminalTab.component.ts:174,448-452` 的 `frontendWriteLock` 再次出现（前端写也串行）。
- 对 NexShell 的意义：NexShell 的 `TerminalSerialWriter` 单 worker FIFO 已实现同类顺序保证（对应合理部分），但缺少写入**结果状态**与对"部分写入"的区分（见 GAP_ANALYSIS）。

### 1.2 输出端到端背压：水位 + 回调 ACK（xterm.js 官方 + Tabby）
- 来源：xterm.js 官方文档 Flow Control Guide + `WriteBuffer.ts:170-200`；Tabby `xtermFrontend.ts:54-89`（`FlowControl`）。
- 机制要点：
  - `write(data, callback)` 的 callback 在**数据解析完成**后调用，是消费确认。
  - 简单模式：`pty.pause()` → `write(chunk, () => pty.resume())`，把背压传播到 OS PTY。
  - 高效模式：累计 `watermark`，超过 `HIGH` 暂停、回调降到 `LOW` 恢复；官方建议 `HIGH ≤ 500K` 以保持按键响应，测试场景为 `yes` + `Ctrl-C` 响应时间。
  - WebSocket 跨层模式：客户端在 ACK 条件下 `write(chunk, () => 发送自定义 ACK)`，服务端收到 ACK 才 `resume()`；ACK 必须是**区别于普通数据的特殊消息**。
  - Tabby 具体参数：`bytesThreshold = 128KB`、`highWatermark = 10`、`lowWatermark = 5`、`blocked$` 行为主体；`blocked` 时 `await` 恢复信号后再写。
- xterm.js 自身不静默丢弃：`WriteBuffer.ts:174-176` 超过约 50MB 水位**抛错** `"write data discarded, use flow control to avoid losing data"`，并要求上游正确传播流控。

### 1.3 resize 与输出的竞态处理（xterm.js，已核查源码）
- 来源：`CoreTerminal.ts:186-197`。
- 机制：`resize()` 在改变缓冲区尺寸前调用 `this._writeBuffer.flushSyncAttempt()`，确保排队数据在**旧尺寸**下解析完，避免"数据用错误尺寸解析"的竞态。
- 对 NexShell 的意义：NexShell 的 resize 与输入共用串行 worker（`TerminalSerialWriter`），写入阻塞会连带 resize；成熟实践是把"输出解析冲刷"作为 resize 前置条件，并让 resize 不被写入洪峰饿死。

## 2. 连接生命周期与底层 I/O 的真实边界

### 2.1 SSH 读取无超时、写入不可真正取消（SSH.NET，已核查源码）
- `ShellStream.Read`：`ShellStream.cs:793-796`，`while (_readBuffer.ActiveLength == 0 && !_disposed) Monitor.Wait(_sync)`——**无超时、无 token**。
- `ShellStream.WriteAsync`：`ShellStream.cs:895-931`，内部 `await FlushAsync(ct)`；全仓仅 `PipeStream`/`SftpFileStream` 覆写 `FlushAsync`，`ShellStream` 未覆写 → 走基类 `Stream.FlushAsync`，其默认实现只是把同步 `Flush()` 包成 Task。
- `Channel.SendData`：`Channel.cs:336-362` + `GetDataLengthThatCanBeSentInMessage`（L789-815）：远端窗口为 0 时 `WaitOnHandle(_channelServerWindowAdjustWaitHandle)`，受 `ConnectionInfo.Timeout`（`Session.cs:840-952`）约束——**有超时边界但仍是同步阻塞**。
- 结论：**SSH.NET 2026.0.1 无公开 API 真正取消底层 ShellStream 读/写**（第 7.1 节进一步精确化：`ConnectAsync(CancellationToken)` 存在但仅部分可取消，关闭资源可间接解除阻塞）。工程含义：不能用 `Task.WhenAny(task, delay)` 制造"表面超时"而遗留阻塞任务；应通过代次废弃（ConnectionLifecycle）、资源隔离、明确状态语义来处理，且不得在 UI 线程上执行可能长阻塞的 `Join`/`Dispose`。

### 2.2 连接健康的多维事件源（SSH.NET，已核查源码）
- `ShellStream` 提供 `DataReceived`/`ErrorOccurred`/`Closed` 事件（`ShellStream.cs:41-51`），并订阅 `_channel.Closed` 与 `_session.Disconnected`（L163-164）。
- `BaseClient.KeepAliveInterval`（`BaseClient.cs:96-107,524-553`）是**定时发送 keep-alive 消息**，不是"远端执行确认"。
- 工程含义：健康判断应综合 transport/channel 事件与活动时序，而非仅靠 KeepAlive 或"长时间无输出"。

### 2.3 会话销毁幂等与双 EOF 订阅（Tabby，已核查源码）
- `SSHShellSession`（`shell.ts:59-77`）同时订阅 `eof$` 与 `closed$`，注释说明服务端不保证先发 EOF，仅靠 EOF 会导致会话在远端 shell 退出后仍悬挂。
- `BaseSession.destroy()`（`session.ts:99-118`）用 `destroying` 布尔幂等守卫，注释记录"重复调用 destroy 导致 `destroyed$` 提前 complete"的历史问题。
- `SSHShellSession.destroy()`（`shell.ts:125-137`）先把 `this.ssh = null` 再 `unref()`，防止回调重入。

### 2.4 WebView2 进程故障分级恢复（官方 API 契约）
- `BrowserProcessExited(0)`：不可恢复，必须重建 WebView。
- `RenderProcessExited(1)`：自动新建渲染进程+错误页，可 `Reload()` 恢复或 `Close()`+重建。
- `RenderProcessUnresponsive(2)`：每几秒重复触发，应提示用户选择等待/重载，而非盲目自动重载。
- `Utility/Gpu/SandboxHelper` 进程退出：自动重建或非致命，无需应用处理，仅采集信息。
- 工程含义：WebView2 故障与 SSH 连接故障是**不同维度**；渲染进程崩溃≠SSH 断开，恢复必须基于"会话仍有效"的证据。

## 3. 会话与渲染解耦、多标签隔离（Tabby，已核查源码）

- 接口契约：`Frontend` 抽象类（`frontend.ts:20-95`）定义 `write(data): Promise<void>`、`input$`、`focus()`、`resize` 等；`BaseSession` 仅处理数据/生命周期。会话与终端渲染层通过 `input$`/`write` 接口解耦。
- 多标签焦点路由：`MultifocusService`（`multifocus.service.ts`）对"广播到多标签"采用**显式订阅 + 可取消 + 可见警告横幅**（"Broadcast mode. Click anywhere to cancel."）；输入来自当前 tab 的 `frontend.input$`，明确区分目标。
- 焦点恢复：`baseTerminalTab.component.ts:307-309` 在 tab 获得焦点时显式 `frontend?.focus()`。
- 对 NexShell 的意义：命令板"发送到所有/指定会话"可参考显式路由与可观察状态；标签切换后的焦点恢复是显式动作，不应依赖隐式行为。

## 4. SFTP / 文件安全（NexShell 已具备 + 参考对照）

- NexShell 的 SFTP 原子写回（临时文件 + 字节数校验 + 权限同步 + 原子替换/备份回滚）在 NRP-0 已核验为 `Resolved`（R014，`RemoteFileOverwrite.cs:66-184`），与成熟实践一致，**保留，不重构**。
- SSH.NET 的 `SftpClient`/`ScpClient` 与交互 `SshClient` 是独立客户端实例（NexShell `CreateSftpClient`/`CreateScpClient` 另建连接），与终端通道隔离一致。
- 辅助通道：Tabby 的 SFTP 在独立 session（`tabby-ssh/src/session/sftp.ts`），但其架构迁移成本高；NexShell 复用 `SshClient` 的 `CreateCommand` 独立通道 + 超时/单飞/并发上限（NRP-0 核验），属于"正常资源共享"，是否改为独立连接须由 NRP-4 故障验证决定（D-NRP-06），不预设。

## 5. 技术栈适配限制（不可原样移植的部分）

| 成熟实践 | 来源架构 | NexShell 架构 | 适配限制 |
| --- | --- | --- | --- |
| `pty.pause()/resume()` 直接传播背压到 OS PTY | Node + node-pty，同一进程 | WPF + WebView2 + SSH.NET，跨 C#↔JS 进程边界 | 无 node-pty 式 pause/resume；须用**跨 WebView2 消息桥的自定义 ACK**（官方文档 WebSocket 模式）并把 ACK 映射为"暂停/恢复 SSH 读泵或 Channel 窗口" |
| xterm.js `write` callback 水位 | 浏览器内直接调用 | C# 通过 `PostWebMessage` 异步发送，JS 侧再 `term.write` | 必须新增 JS→C# 的"消费确认"消息（Page Epoch 绑定），并防止消息积压/页面重建后 ACK 丢失 |
| Tabby Promise 链写入串行 | TypeScript 单线程事件循环 | C# 后台 worker + SemaphoreSlim | NexShell 已有单 worker FIFO（等价顺序保证），无需照搬 Promise 链；应补**写入结果状态**而非改并发模型 |
| Tabby `frontend.focus()` | Angular 生命周期 `focused$` | WPF `SelectionChanged` + WebView2 HwndHost | 需在 `OnTabSelectionChanged` 显式联动，但须尊重用户主动聚焦的命令框（不无条件强制聚焦） |
| WebView2 ProcessFailed 恢复 | WebView2 API | 同（NexShell 使用 WebView2 1.0.3065.39） | 可直接采用官方分级；与 SSH 会话状态解耦处理 |
| SSH.NET 公开 resize | .NET 库 | 同（2026.0.1） | 可直接用 `ShellStream.ChangeWindowSize()` 替换反射 |

## 6. 可借鉴程度速查

| 实践 | 可借鉴程度 | 说明 |
| --- | --- | --- |
| xterm.js `write` callback + 水位 ACK（跨层） | **高（核心可借鉴，需适配消息桥）** | NRP-2 输出端到端流控蓝本 |
| WebView2 ProcessFailed 分级 | **高（直接采用）** | NRP-3 |
| SSH.NET 公开 `ChangeWindowSize` | **高（直接采用）** | NRP-2，替换 R006 反射 |
| Tabby 写入串行化 | 中（NexShell 已有等价 FIFO） | 补状态语义即可，不改并发模型 |
| Tabby 销毁幂等 + 双 EOF 订阅 | 中-高 | NRP-3 生命周期 |
| Tabby focused$→focus + 显式焦点路由 | 中（需 WPF 适配、不强制聚焦） | R016 / NRP-3 |
| node-pty pause/resume | 低（不可直接移植） | 用 WebView2 ACK 替代 |
| Tabby 整体会话架构 | 低（不照搬） | NexShell 保留 TerminalSession 协调者（方案 B） |

---

## 7. 补充核查结论（2026-12-17 第二轮修订）

### 7.1 SSH.NET 取消语义必须分四类

第 2.1 节「无公开 API 真正取消」的表述需按 `REFERENCE_INDEX.md` 7.2 精确化：

1. **API 不提供 token**：`ShellStream.Read` / `Flush` 无 `CancellationToken`；`Channel.SendData` 的窗口等待也无 token。
2. **token 存在但不能中断已开始的底层调用**：`ShellStream.WriteAsync` 接受 token，但内部 `FlushAsync` 走基类同步 Flush 包装，远端窗口等待不受 token 控制。
3. **可通过关闭资源间接解除阻塞**：`Session.SocketDisconnectAndDispose()` 关闭 socket 可中断 socket 读；`ShellStream.Dispose()` 的 `PulseAll` 可唤醒阻塞 `Read`；但时延与副作用需 NRP-1B 实测。
4. **底层操作在当前公开 API 下无法可靠终止**：阻塞中的 `Channel.SendData` 无公开取消；`Session.Disconnect()` 内的 `_messageListenerCompleted.WaitOne()` 无超时。

`BaseClient.ConnectAsync(CancellationToken)` / `Session.ConnectAsync(CancellationToken)` **确实存在**（纠正「Connect 完全不支持 token」的说法），但 KEX/ServiceAccepted 使用 `WaitHandle.WaitAny(..., ConnectionInfo.Timeout)`，`Authenticate` 为同步调用，因此是**部分可取消**。NexShell 当前 `Connect()` 为同步路径，未使用该 API；改用异步 Connect 属 NRP-3 候选，本轮不实施。

### 7.2 SSH 接收窗口 ≠ 应用层暂停读即可背压

`Channel.OnData` 在协议收到 `SSH_MSG_CHANNEL_DATA` 时立即 `AdjustDataWindow`，窗口低于一个包就发 `WINDOW_ADJUST`；随后才把数据交给 `ShellStream.Channel_DataReceived`，后者用 `EnsureAvailableSpace` **增长内部缓冲**并 `PulseAll`。

因此：暂停 NexShell 的 `ReadPump` 只会导致 `ShellStream._readBuffer` 继续增长，**不会自动让远端减速**。端到端 ACK 流控（D-NRP-13）必须额外定义「如何把消费进度映射到上游数据生产/窗口」，并先由 NRP-1B 验证 SSH.NET 的真实窗口与缓冲行为；不得仅引用「SSH 协议有窗口机制」作为依据。

OpenSSH 回退（`ssh.exe` stdout 管道）与本机 Shell 路径的 OS 管道在停止读取时存在天然内核缓冲背压，但这是**工程推断**，NexShell 当前读取实现与真实阈值未做隔离验证，列入 NRP-1B。

### 7.3 Tabby FlowControl 的边界

- `FlowControl`（`xtermFrontend.ts:55-89`）的阻塞只作用于 `XTermFrontend.write()` 这条**前端渲染写入**路径。
- `baseTerminalTab.component.ts:783-787` 对 `session.output$` 的订阅**没有 await** `this.write(data)`；`shell.ts:59-61` 的 `data$` 订阅持续 `emitOutput`。因此在本 commit 中，**高水位不会传播到 SSH 数据生产端**，而是让 `frontendWriteLock` Promise 链排队。
- `shell.ts:109-119` 的 Promise 链证明的是**顺序保证**，不是有界输入队列。

可借鉴：回调 ACK、字节阈值、高低水位、可观察的 blocked 状态。不可引用为：端到端上游背压已验证、输入队列有界。

### 7.4 WebView2 故障影响范围

NexShell 每标签一个 WebView2 控件、共享 `_sharedEnv`。按官方进程模型/事件文档：

- 主 browser process 失败：同一 environment configuration 的**所有标签**收到 `BrowserProcessExited` 类型 `ProcessFailed`，全部关闭，必须重建；environment 层只发一次 `BrowserProcessExited`，事件顺序不保证。
- 主 frame renderer 失败：影响该控件（子帧一并消失），可 Reload 或重建；不影响 SSH 会话。
- GPU/Utility 进程失败：进程组级通知，可能跨多个标签重复触发，应限流/聚合；通常自动恢复。
- `RenderProcessUnresponsive` 会周期性重复，不能自动 Reload 代替用户决策。

SDK 版本 `1.0.3065.39` 只是编译期 API 集合；实际 Runtime 版本须从 `CoreWebView2Environment.BrowserVersionString` 读取并写入 NRP-1 快照，不得混用。页面 Reload 成功仅代表页面加载，不等于 xterm 状态、焦点、滚动历史或 SSH 会话恢复（D-NRP-16）。
