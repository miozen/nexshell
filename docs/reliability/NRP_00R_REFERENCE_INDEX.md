# NRP-0R 参考项目索引与证据清单

> 本轮（2026-12-17）为成熟工程实践对照审查及其补充修订。首轮参考项目克隆/查阅于**仓库外独立临时目录** `/tmp/nrp0r-refs`（Windows 实际路径 `C:/Users/zen/AppData/Local/Temp/nrp0r-refs`）；补充修订时该临时目录已被系统清理，因此按**固定 Commit 定向下载单个源码文件**至同一仓库外目录进行核验，未重新克隆全部参考项目、未复制任何第三方源码进入 NexShell、未修改业务代码。第 7 节记录固定 Commit 永久链接与补充核查结论。

## 1. 参考项目总表

| 项目 | 版本/Tag | Commit SHA | 研究范围 | 许可证 | 证据等级 |
| --- | --- | --- | --- | --- | --- |
| SSH.NET | `2026.0.1`（与 NexShell `NexShell.csproj` 依赖版本一致） | `eaa52dba9555ca1ce57972557277c46733987dc5` | ShellStream 生命周期/读写/resize；Channel 窗口流控；SshClient API；Session 断开检测 | MIT | 已核查源码 |
| xterm.js | `6.0.0`（package.json） | `196f7bca6f8c60137c8ee7dbfdbb7859c5b2fe7b` | `write` 回调语义；WriteBuffer 分块/水位；resize flush；官方 Flow Control 文档 | MIT | 已核查源码 + 官方文档 |
| Tabby | `1.0.0-alpha.1`（app/package.json） | `4f0654da4b95ed5b68a34abd09e15d268535c82d` | SSH 会话抽象；写入串行化；FlowControl 背压；焦点与输入路由；销毁幂等 | MIT | 已核查源码 |
| xterm.js 官方文档 | Flow Control Guide（在线） | 无固定 commit（在线文档，访问日 2026-12-17） | `write` callback、`pause/resume`、watermark、WebSocket ACK 模式 | — | 官方技术文档 |
| Microsoft WebView2 | CoreWebView2ProcessFailedKind API（在线） | 无固定 commit（在线文档，访问日 2026-12-17） | ProcessFailed 分级、可恢复性、Reload/重建建议 | — | 官方 API 契约 |

### 第二优先级项目（未克隆，理由记录）

| 项目 | 决定 | 理由 |
| --- | --- | --- |
| PuTTY | 未克隆 | SSH 协议状态机/网络故障/流控已由 SSH.NET 源码 + SSH 通道窗口机制充分覆盖；本项目为 C 实现，与 NexShell 技术栈适配距离大，无专项增量需求。 |
| Windows Terminal | 未克隆 | 输入输出并发/多标签/焦点已由 Tabby（Angular/xterm.js 架构，更接近 NexShell 的 WebView2+xterm.js 模型）覆盖；无专项增量需求。 |
| WinSCP | 未克隆 | SFTP 原子写回/临时文件/覆盖保护在 NRP-0 已核验为 `Resolved`（R014），且 SSH.NET 源码已覆盖 SFTP 资源隔离；无证据表明需重构，暂不研究以避免无差别扩张。 |

> 约束遵循：第二优先级项目仅在第一优先级不足或专项风险需要时定向研究。本轮判定不需要，如实记录，不强行建立映射。

## 2. SSH.NET（commit `eaa52db`，tag 2026.0.1）

所有路径相对克隆根目录；`src/Renci.SshNet/` 前缀省略时以下表为准。

| 源码文件 | 关键位置 | 核查内容 | 证据 |
| --- | --- | --- | --- |
| `src/Renci.SshNet/ShellStream.cs` | L26 `private readonly IChannelSession _channel;` | 私有字段 `_channel` **在 2026.0.1 仍存在** | 已核查源码 |
| `src/Renci.SshNet/ShellStream.cs` | L296-301 `public void ChangeWindowSize(uint,uint,uint,uint)` → `_channel.SendWindowChangeRequest(...)` | **公开 resize API 存在**，与 NexShell 反射调用等价 | 已核查源码 |
| `src/Renci.SshNet/ShellStream.cs` | L793-796 `while (_readBuffer.ActiveLength == 0 && !_disposed) Monitor.Wait(_sync)` | `Read` 为**无超时**等待，无 CancellationToken | 已核查源码 |
| `src/Renci.SshNet/ShellStream.cs` | L850-886 `Write` 仅写 `_writeBuffer`；L216-229 `Flush` 才 `_channel.SendData` | 写入是先缓冲后同步 Flush | 已核查源码 |
| `src/Renci.SshNet/ShellStream.cs` | L895-931 `WriteAsync` → `await FlushAsync(cancellationToken)`；全仓 `FlushAsync` 覆写仅在 `PipeStream`/`SftpFileStream`，ShellStream **未覆写** | `WriteAsync` 走基类 `Stream.FlushAsync`（同步 Flush 包装），**取消不作用于底层发送** | 已核查源码 |
| `src/Renci.SshNet/ShellStream.cs` | L41/46/51 `DataReceived`/`ErrorOccurred`/`Closed` 事件；L163-164 订阅 `_channel.Closed`/`_session.Disconnected` | 提供连接/通道健康事件，可用于状态同步 | 已核查源码 |
| `src/Renci.SshNet/Channels/ChannelSession.cs` | L242 `public void SendWindowChangeRequest(uint,uint,uint,uint)` | NexShell 反射目标方法签名匹配 | 已核查源码 |
| `src/Renci.SshNet/Channels/Channel.cs` | L336-362 `SendData` → `GetDataLengthThatCanBeSentInMessage`；L789-815 远端窗口为 0 时 `WaitOnHandle(_channelServerWindowAdjustWaitHandle)` | SSH Channel 窗口流控：远端窗口耗尽时**同步阻塞等待** `WINDOW_ADJUST`；受 `ConnectionInfo.Timeout` 约束 | 已核查源码 |
| `src/Renci.SshNet/Session.cs` | L840-952 `WaitOnHandle`/`TryWait` 带 `ConnectionInfo.Timeout`；L1857 `TrySocketRead`；L1460 `Disconnected` 事件 | socket 读与断连检测的边界 | 已核查源码 |
| `src/Renci.SshNet/BaseClient.cs` | L96-107 `KeepAliveInterval`；L524-553 keep-alive Timer | KeepAlive 为定时发送 keep-alive 消息，非应用层输出确认 | 已核查源码 |
| `src/Renci.SshNet/SshClient.cs` | L273-291 `CreateShellStream` 重载 | NexShell 使用的公开建流 API | 已核查源码 |
| `test/`（存在） | `ShellStreamTest.cs` + 多个 `ShellStreamTest_Write_*.cs` | 官方对 Write 缓冲边界有单元测试；未发现"可取消底层写"的 API 测试 | 已核查源码（文件名级） |

## 3. xterm.js（commit `196f7bc`，package 6.0.0）

| 源码文件 | 关键位置 | 核查内容 | 证据 |
| --- | --- | --- | --- |
| `src/browser/public/Terminal.ts` | L224-225 `write(data: string \| Uint8Array, callback?: () => void)` | 公开 write API 带**可选完成回调** | 已核查源码 |
| `typings/xterm.d.ts` | L1381 `write(data, callback?)` | API 契约：数据异步处理，回调在解析完成后触发 | 官方 API 契约 |
| `src/common/CoreTerminal.ts` | L162-164 `write → _writeBuffer.write`；L171-180 `writeSync` 标注 `@deprecated Unreliable`；L186-197 `resize` 先 `flushSyncAttempt()` | resize 前冲刷待处理写入以避免竞态；writeSync 不可靠 | 已核查源码 |
| `src/common/input/WriteBuffer.ts` | L11-20 `DISCARD_WATERMARK = 50000000`（~50MB），注释要求启用 flow control 传播到 PTY | 超过水位时**抛错**，非静默丢弃 | 已核查源码 |
| `src/common/input/WriteBuffer.ts` | L27 `WRITE_TIMEOUT_MS = 12`；L33 `WRITE_BUFFER_LENGTH_THRESHOLD = 50` | 分批写入控制帧时间、限制已处理块内存 | 已核查源码 |
| `src/common/input/WriteBuffer.ts` | L170-200 `write()`：水位检查→入队→调度 `_innerWrite`；L237+ `_innerWrite` 解析后调用 callback | callback 是**消费确认**机制；用户输入后立即解析以降延迟 | 已核查源码 |
| `src/common/input/WriteBuffer.ts` | L73-119 `flushSyncAttempt()` | 同步冲刷待处理写入（供 resize 用） | 已核查源码 |
| `demo/server/server.ts` | L183-186 注释 "naive implementation that will not throttle the flow of data" 并指向 Flow Control 指南 | 官方承认朴素实现不节流 | 已核查源码 |
| 官方文档 `https://xtermjs.org/docs/guides/flowcontrol/` | "How xterm.js processes incoming data" / "Flow control over websockets" 等章节 | `write` 回调、`pause/resume`、高低水位、WebSocket **自定义 ACK 协议** | 官方技术文档 |

## 4. Tabby（commit `4f0654d`，version 1.0.0-alpha.1）

| 源码文件 | 关键位置 | 核查内容 | 证据 |
| --- | --- | --- | --- |
| `tabby-ssh/src/session/shell.ts` | L12 `SSHShellSession extends BaseSession`；L59-77 `data$`/`eof$`/`closed$` 订阅 | SSH 会话抽象；**双 EOF/close 订阅**避免会话悬挂 | 已核查源码 |
| `tabby-ssh/src/session/shell.ts` | L109-119 `write()`：`this.writing = this.writing.then(() => shell.write(...)).catch(...)`，注释说明不链式会乱序（破坏 ZMODEM） | **写入 Promise 链串行化**保证顺序 | 已核查源码 |
| `tabby-ssh/src/session/shell.ts` | L93-107 `resize()` → `shell.resizePTY(...)` | 公开 resize 通道 | 已核查源码 |
| `tabby-ssh/src/session/shell.ts` | L125-137 `destroy()`：`ssh=null`、幂等守卫、unref | 销毁流程与幂等 | 已核查源码 |
| `tabby-terminal/src/frontends/xtermFrontend.ts` | L54-89 `class FlowControl`：`bytesThreshold=128*1024`、`highWatermark=10`、`lowWatermark=5`、`blocked$`，`xterm.write(data, callback)` 回调递减 `pendingCallbacks` | **完整背压实现**：水位 + 回调 ACK + 阻塞/恢复 | 已核查源码 |
| `tabby-terminal/src/frontends/xtermFrontend.ts` | L50-52 `MAX_WEBGL_RECOVERY_ATTEMPTS = 3` | 渲染器故障有限恢复策略 | 已核查源码 |
| `tabby-terminal/src/frontends/xtermFrontend.ts` | L185-189 `xterm.onData → input.next(...)`；L175 输入回退防护 | 输入采集与桥接 | 已核查源码 |
| `tabby-terminal/src/api/baseTerminalTab.component.ts` | L307-309 `focused$.subscribe(() => { configure(); frontend?.focus(); })` | **标签聚焦时显式恢复终端焦点**（R016 对照） | 已核查源码 |
| `tabby-terminal/src/api/baseTerminalTab.component.ts` | L174 `frontendWriteLock = Promise.resolve()`；L448-452 `write()` 链式串行 | 前端写入串行化 | 已核查源码 |
| `tabby-terminal/src/services/multifocus.service.ts` | `start()`/`cancel()`：订阅明确、可取消、可见警告横幅 | **显式多目标输入路由**（命令板广播对照） | 已核查源码 |
| `tabby-terminal/src/session.ts` | L99-118 `destroy()` 的 `destroying` 幂等守卫，注释说明重复销毁历史问题 | 销毁幂等实践 | 已核查源码 |
| `tabby-terminal/src/frontends/frontend.ts` | L75 `abstract write(data: string): Promise<void>`；L28 `protected input = new Subject<Buffer>()` | 会话与渲染层解耦的接口契约 | 已核查源码 |

## 5. Microsoft WebView2 官方文档（在线）

| 来源 | 关键内容 | 证据 |
| --- | --- | --- |
| `CoreWebView2ProcessFailedKind`（Microsoft Learn，访问 2026-12-17） | `BrowserProcessExited=0`（不可恢复，须重建 WebView）；`RenderProcessExited=1`（自动新建渲染进程+错误页，可 `Reload()` 恢复）；`RenderProcessUnresponsive=2`（事件每几秒重复，可提示用户等待/重载）；`FrameRenderProcessExited=3`；`UtilityProcessExited=4`/`GpuProcessExited=6`（自动重建，无需处理） | 官方 API 契约 |

## 6. 证据等级说明与未验证事项

- **已核查源码**：直接读取克隆仓库的固定 commit 源码文件，附文件与行号。
- **官方 API 契约 / 官方文档**：来自 xterm.js / Microsoft 官方网站，无固定 commit，记录访问日期。
- **工程推断 / 假设**：本文未把推断冒充源码事实；适配分析中的推断均在 GAP_ANALYSIS / DESIGN_RECOMMENDATIONS 中标注。
- **未验证事项**：
  - NexShell 与 WSL sshd 的真实协议互操作、故障注入结果（NRP-1B 待建立）。
  - 修复后 xterm ACK 流控在 WebView2 `PostWebMessage` 链路上的端到端吞吐与恢复行为（NRP-2/5 待验证）。
  - WebView2 `ProcessFailed` 各类型在 NexShell 用户机器实际安装的 Runtime 上的触发与表现（**SDK 1.0.3065.39 不是 Runtime 版本**；实际 Runtime 版本在 NRP-1 快照中读取，NRP-1B 验证行为）。
  - ~~本地 xterm.js bundle 版本未确认~~ **已关闭**：第 7.3 节通过与 npm 发布包字节比对确认本地 bundle 为 `@xterm/xterm@6.0.0`。
  - SSH.NET「暂停应用层 Read 是否能把背压传到远端」：源码已证明**不能**（见 7.2）；真实环境下的吞吐/窗口表现仍待 NRP-1B 验证。

---

## 7. 补充核查：永久链接、精确路径与证据边界（2026-12-17 第二轮修订）

### 7.1 固定 Commit 永久链接

| 项目 | Commit | 永久链接（源码行可定位） | 本地定向文件 |
| --- | --- | --- | --- |
| SSH.NET 2026.0.1 | `eaa52dba9555ca1ce57972557277c46733987dc5` | https://github.com/sshnet/SSH.NET/tree/eaa52dba9555ca1ce57972557277c46733987dc5 | `ShellStream.cs`、`Channel.cs`、`ChannelSession.cs`、`Session.cs`、`BaseClient.cs`、`SshClient.cs`、`ConnectionInfo.cs` |
| xterm.js 6.0.0 | `196f7bca6f8c60137c8ee7dbfdbb7859c5b2fe7b` | https://github.com/xtermjs/xterm.js/tree/196f7bca6f8c60137c8ee7dbfdbb7859c5b2fe7b | 首轮已核查 |
| Tabby 1.0.0-alpha.1 | `4f0654da4b95ed5b68a34abd09e15d268535c82d` | https://github.com/Eugeny/tabby/tree/4f0654da4b95ed5b68a34abd09e15d268535c82d | `shell.ts`、`xtermFrontend.ts`、`baseTerminalTab.component.ts` |

官方在线文档（无固定 Commit，记录访问日 2026-12-17）：

- xterm.js Flow Control Guide：https://xtermjs.org/docs/guides/flowcontrol/
- Microsoft Learn `CoreWebView2ProcessFailedKind`：https://learn.microsoft.com/en-us/microsoft-edge/webview2/reference/winrt/microsoft_web_webview2_core/corewebview2processfailedkind
- WebView2 进程相关事件：https://learn.microsoft.com/en-us/microsoft-edge/webview2/concepts/process-related-events
- WebView2 进程模型：https://learn.microsoft.com/en-us/microsoft-edge/webview2/concepts/process-model
- WebView2 SDK / Runtime 版本协调：https://learn.microsoft.com/en-us/microsoft-edge/webview2/concepts/versioning

证据等级沿用第 6 节；以下「已核查源码」均为固定 Commit 单文件下载后直接读取，不依赖记忆或二手总结。

### 7.2 SSH.NET 2026.0.1：I/O 终止、ConnectAsync 与接收窗口

| 核查项 | 精确路径 / 方法 | 已确认行为 | 证据等级 |
| --- | --- | --- | --- |
| `ShellStream.Dispose` | `ShellStream.cs:962-992` `Dispose(bool)` | 置 `_disposed=true`、退订 session/channel 事件、`_channel.Dispose()`、`Monitor.PulseAll(_sync)`；**不 Dispose session**（注释明确不拥有），`Read` 随后返回 0 | 已核查源码 |
| 阻塞 `Read` 唤醒 | `ShellStream.cs:790-806` `Read(Span<byte>)`；`1015-1028` `Channel_DataReceived` | `lock(_sync)` + `while (ActiveLength==0 && !_disposed) Monitor.Wait(_sync)`；仅由 `Channel_DataReceived` 的 `PulseAll` 或 `Dispose` 的 `PulseAll` 唤醒；无超时、无 token | 已核查源码 |
| `Channel.Close` | `Channel.cs:525-582` `Close()` | 发 EOF/CLOSE，`TryWait(_channelClosedWaitHandle, ConnectionInfo.ChannelCloseTimeout)` 等待服务端 CLOSE；等待有超时边界但仍是阻塞等待 | 已核查源码 |
| `SshClient.Disconnect` | `BaseClient.cs:347-362`、`Session.cs:792-826`、`Session.cs:2053-2065` | `Disconnect` 先停 KeepAlive 再 `DisposeSession`；`Session.Dispose` 内部再次调用 `Disconnect()` | 已核查源码 |
| 阻塞路径与 socket 关闭 | `Session.cs:792-806` `Disconnect()`；`1887-1921` `SocketDisconnectAndDispose()` | `Disconnect()` 在 socket 关闭后 `_messageListenerCompleted.WaitOne()` **无超时**；`SocketDisconnectAndDispose` 用 `Shutdown(Both)` 中断挂起读并 `Dispose` socket。socket 关闭能中断 session 层 socket 读；`ShellStream.Read` 则由 `Session_Disconnected → ShellStream.Dispose → PulseAll` 间接解除 | 已核查源码（解除链条）；真实时延待 NRP-1B |
| `ConnectAsync(CancellationToken)` | `BaseClient.cs:276-341`；`Session.cs:669-783` | **存在**。token 用于 `WaitAsync`、connector、`ProtocolVersionExchange`；但 KEX/ServiceAccepted 仍走 `WaitOnHandle`→`WaitHandle.WaitAny(..., ConnectionInfo.Timeout)`（无 token），`ConnectionInfo.Authenticate(...)` 为同步调用（无 token）。结论：**部分可取消**，不是「API 不支持」也不是「完全可取消」 | 已核查源码 |
| 同步 / 异步 Connect 差异 | `BaseClient.cs:208-262` vs `276-341` | 同步 `Connect()` 无 token、无 linked timeout；`ConnectAsync` 有 `ConnectionInfo.Timeout` linked CTS，超时被转换为 `SshOperationTimeoutException` | 已核查源码 |
| 接收窗口 / WINDOW_ADJUST | `Channel.cs:380-385` `OnData→AdjustDataWindow`；`770-780`；`366-374` `OnWindowAdjust`；`647-660` `OnChannelData` | WINDOW_ADJUST 在**协议层收到 SSH_MSG_CHANNEL_DATA 时**发出（`LocalWindowSize < LocalPacketSize` 即补足），**早于且独立于应用层 `ShellStream.Read` 消费** | 已核查源码 |
| `ShellStream` 内部缓冲 | `ShellStream.cs:167-168` `ArrayBuffer(bufferSize)`；`1019` `_readBuffer.EnsureAvailableSpace(e.Data.Count)` | 接收缓冲随到达数据增长，无公开容量上限；暂停应用层 Read 只会让 `_readBuffer` 增长，**不向远端传播背压** | 已核查源码 |
| 发送侧窗口等待 | `Channel.cs:789-815` `GetDataLengthThatCanBeSentInMessage`；`517-520` `WaitOnHandle` | 远端窗口为 0 时 `Reset()` 等待句柄并 `WaitOnHandle`，最终受 `ConnectionInfo.Timeout` 约束；是**有超时的同步阻塞** | 已核查源码 |

四类取消情形必须严格区分：①API 不提供 token（如 `ShellStream.Read`、`Flush`）；②token 存在但不能中断已开始的底层调用（`WriteAsync` 场景）；③可通过关闭资源间接解除阻塞（socket shutdown / ShellStream.Dispose）；④底层操作在当前公开 API 下无法可靠终止（阻塞 `Channel.SendData`、`Disconnect().WaitOne()`）。本版本证据对应 ①/②/③ 已确认、④ 在公开 API 层面成立；真实环境下的终止时延列入 NRP-1B。

### 7.3 本地 xterm.js Bundle 版本核验（已确认）

- 本地文件：`win/web/xterm.js`（488,664 B，SHA-256 `f68403f9…4653`）、`win/web/xterm.css`。
- 核验方法：从 npm registry 下载 `@xterm/xterm@6.0.0` 发布包（`lib/xterm.js`、`css/xterm.css`），将 CRLF 规范化为 LF 后逐字节比对。
- 结果：`xterm.js` 规范化后 **488,663 B，SHA-256 `14903579…e86`，与 6.0.0 发布包完全相同**；`xterm.css` 同样完全相同（7,112 B，SHA-256 `854a7c0f…e67`）。唯一差异是本地文件的一个换行符为 CRLF。
- 结论：本地 Bundle **确认为 `@xterm/xterm` 6.0.0 的发布文件**，与首轮上游源码参考 commit `196f7bc` 的包版本一致；`write(data, callback)` 为 6.0.0 公开 API（见第 3 节）。不再标记为「版本来源未确认」。证据等级：已核查（字节比对）。
- 限制：未逐字比对上游源码仓库构建产物与 npm 发布包之间的构建差异；本轮不需要。

### 7.4 Tabby 背压传播范围修正

- `xtermFrontend.ts:55-89` `FlowControl`：128KB 阈值、高/低水位 10/5、`blocked$`、`xterm.write(data, callback)` 回调递减 `pendingCallbacks`；`xtermFrontend.ts:624-630` `write()` 在写前 `await this.flowControl.write(data)`。**已核查源码**：这是**前端渲染消费侧**的节流。
- `baseTerminalTab.component.ts:449-453` `write()` 用 `frontendWriteLock = frontendWriteLock.then(...)` 串行化；`783-787` 订阅 `session.output$` 的处理器为 `data => { this.output.next(data); this.write(data) }`，**未 await `this.write(data)`**。
- `shell.ts:59-61` `shell.data$.subscribe(data => this.emitOutput(Buffer.from(data)))` 上游持续发射，无 pause/resume。**已核查源码**：本 commit 中 FlowControl 的阻塞不会通过 `output$` 传播到 SSH 数据生产端，只让前端写入 Promise 链排队。
- `shell.ts:109-119` `writing = writing.then(() => shell.write(...))` 仅为**写入串行化**，不能作为「有界输入队列」证据。
- 结论：Tabby 的 FlowControl 可借鉴**回调 ACK + 水位**机制，但**不能引用为「已在成熟项目中验证端到端传播到 SSH 后端」的证据**；端到端上游传播仍需 NexShell 在 NRP-1B/2 自行验证。证据等级：已核查源码（本 commit）；Tabby 其它版本未核查。

### 7.5 WebView2 故障影响范围与 SDK/Runtime 区分

- `CoreWebView2ProcessFailedKind`（官方 API 契约，2026-12-17 访问）：`BrowserProcessExited=0`（WebView 自动进入 Closed，须重建）；`RenderProcessExited=1`（子帧一并消失，自动新建渲染进程并显示错误页，可 `Reload()` 或 `Close()`+重建）；`RenderProcessUnresponsive=2`（每几秒重复，建议让用户选择等待/重载）；`FrameRenderProcessExited=3`、`UtilityProcessExited=4`、`SandboxHelperProcessExited=5`、`GpuProcessExited=6`（后两者自动恢复/非致命）、`UnknownProcessExited=9`。
- 进程相关事件文档：主浏览器进程失败时，**同一 environment configuration 的所有 WebView2 controls 都会收到 `ProcessFailed(BrowserProcessExited)`，全部被关闭，必须重建**；`BrowserProcessExited` 在 environment 层仅触发一次，两个事件顺序不保证；进程组级失败（GPU/Utility）会通知组内每个控件，应用需对重复事件限流/聚合。
- 进程模型文档：一个 WebView2 进程组只有一个 browser process、一个或多个 renderer；renderer 可服务多个 `CoreWebView2` 实例；不同 user data folder 对应不同 environment/进程组。NexShell 每标签虽有独立 WebView2 控件，但使用共享 `_sharedEnv`，因此**browser process 故障会影响所有标签**。
- 版本协调文档：SDK 版本（`Microsoft.Web.WebView2` NuGet 包，本项目 `1.0.3065.39`）**不是**用户机器上的 Runtime 版本；API 支持取决于 Runtime 的 build number 是否 ≥ SDK 引入时的 build number。NRP-1 快照应通过 `CoreWebView2Environment.BrowserVersionString`（SDK 中存在该属性）记录实际 Runtime 版本；本轮未读取用户机器 Runtime，列为待验证。
