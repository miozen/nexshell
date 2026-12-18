# NRP-0 风险台账

审计基线：`dev` / HEAD `0c62b87`（2026-12-17）。源码位置均对应该 Commit。

> **修订记录**：NRP-0 初版（2026-12-17）→ NRP-0R 对照审查后修订（2026-12-17）→ 第二轮补充修订（2026-12-17）→ **NRP-2 整改记录（2026-12-18）**。首轮修订：新增 R016；修正 P2/未关闭统计口径；将 R006「字段有效性」子项从 Environment-Limited 升级为已核查。第二轮修订：按 D-NRP-11～19 修正 R001/R002/R004/R005/R006/R008/R009/R010/R011/R016 的证据边界措辞（见第七节），不改变风险等级与统计。NRP-2 整改记录：按 D-NRP-26 授权，R001/R002/R003/R006 已实施代码整改并有单元测试证据，R004 部分整改（消除静默丢弃 + 失同步上报，ACK 暂缓）；均**未标记 Resolved**（实机 GUI 验收缺失，Resolved 保留至 NRP-7 门禁）。历史证据未被覆盖或删除，修订原因与新证据见第五节、第七节及 `NRP_00R_REVIEW_REPORT.md`、`NRP_02_EXECUTION_REPORT.md`。

## 记录约定

- 风险等级（P0–P3）与证据状态**独立记录**，不得为体现审计成果人为提高等级。
- 证据状态：`Code-Confirmed`（源码/调用链可确认缺陷存在）/`Suspected`（有合理风险证据但未复现）/`Environment-Limited`（环境限制无法验证）/`Resolved`（历史已整改且有核验证据）/`Not-Applicable`。
- **严格区分**：`Code-Confirmed` ≠ 已复现 ≠ 已确认用户故障根因。A/B 类故障本轮未复现，任何候选原因均不得写成已确认根因。
- 同一根因的多表现已关联，不重复登记；历史测试通过记录不作为本轮测试结果。

---

## 一、终端输入输出管线（最高优先级）

### NRP-R001 — 输入队列无容量上限，可无限积压

| 字段 | 内容 |
| --- | --- |
| 所属模块 | NRP-0.3 输入队列 |
| 风险等级 | **P1 — High** |
| 证据状态 | **Code-Confirmed** |
| 涉及文件/类/方法 | `win/Terminal/TerminalSerialWriter.cs` — `TerminalSerialWriter.EnqueueInput`、`_inputQueue`（L18, L38-44） |
| 源码位置 / Commit | `win/Terminal/TerminalSerialWriter.cs:18,38-44` / `0c62b87` |
| 调用链 | xterm `onData` → `post({t:'in'})` → `OnWebMessageReceived`（TerminalSession.cs:975-981）→ `WriteInput`（1017-1029）→ `EnqueueInput` |
| 触发条件 | 同步写入持续阻塞（网络抖动/通道背压）且用户持续输入/粘贴大量数据；写入速度 < 入队速度 |
| 风险描述 | `_inputQueue` 为无界 `ConcurrentQueue<byte[]>`，`EnqueueInput` 无深度/字节上限，仅检查 `_disposed`。队列可无限增长导致内存持续上升；恢复写入后会按 FIFO 积压顺序全部写出 |
| 实际影响范围 | 单会话内存增长；网络恢复后历史积压输入（含 Enter）被批量送往远端，可能造成命令延迟执行 |
| 与 A/B 关联 | **B 类强相关**：积压期间输入显示（xterm 本地无回显，实际依赖远端回显）与 Enter 响应脱节；积压恢复后命令集中执行 |
| 已有保护 | 后台 worker 消费、FIFO 顺序保证；`Dispose` 时取消 token（但不中断进行中的同步写）。**注意：串行化只保证顺序，不构成有界队列**；Tabby Promise 链同理，不作为有界证据 |
| 现有测试覆盖 | `TerminalStabilityTests.SerialWriterNeverBlocksCaller...`（验证调用方不阻塞、FIFO、resize 合并）；无队列上限/积压场景 |
| 建议验证方法 | 故障注入：gate 阻塞 `_writeBytes`，持续入队 N 条，观测队列深度与内存；恢复后观测是否批量写出历史输入 |
| 建议整改方向 | 设置有界队列 + 溢出策略（明确失败并上报，不静默丢弃）；对粘贴/批量输入分片与背压反馈 |
| 建议归属阶段 | NRP-2（终端管线整治） |
| 依赖关系 | 依赖 NRP-1 诊断指标（输入队列深度） |
| 验收标准 | 队列有明确上限；溢出时调用方收到可感知失败；无历史积压输入在重连后被自动写出 |

### NRP-R002 — 同步 SSH 写入阻塞串行 worker，连带阻塞 resize

| 字段 | 内容 |
| --- | --- |
| 所属模块 | NRP-0.3 SSH 写入 / 输入队列 |
| 风险等级 | **P1 — High** |
| 证据状态 | **Code-Confirmed** |
| 涉及文件/类/方法 | `TerminalSerialWriter.WorkerLoop` L76-84；`TerminalSession.WriteRawInputBytes` L1031-1064；`SendPtyResizeSync` L1854-1865 |
| 源码位置 / Commit | `win/Terminal/TerminalSerialWriter.cs:76-102`；`win/TerminalSession.cs:1031-1064,1854-1865` / `0c62b87` |
| 调用链 | worker → `_writeBytes(bytes)` = `WriteRawInputBytes` → `shell.Write + shell.Flush`（同步，无超时）→ 之后才处理 resize |
| 触发条件 | SSH 通道背压、网络半开、服务端不读 stdin；`shell.Write/Flush` 同步阻塞 |
| 风险描述 | `_writeBytes` 为同步委托且无超时/取消。`WorkerLoop` 在写阻塞期间无法处理输入队列后续项，也无法执行 resize（L86-102 在 drain 循环之后）。注释明确「移出 UI 线程」，但串行 worker 自身成为新的单点阻塞。**第二轮修订**：逻辑取消（token/代次失效）、底层 I/O 终止、资源隔离与实际释放是四件不同的事；SSH.NET 远端窗口为 0 时的 `SendData` 等待无公开取消，关闭资源可间接解除但时延未验证 |
| 实际影响范围 | 单会话输入停止生效、PTY 尺寸不同步；UI 不冻结（这是已有改进），但终端功能失效 |
| 与 A/B 关联 | **A/B 类强相关**：输入写入阻塞 → 远端收不到字符 → 无字符回显（A）；Enter 写入阻塞 → 命令不执行（B）。注意与 R001 为同一 worker 的不同表现 |
| 已有保护 | 写异常通过 `_onWriteError` 上报 → `MarkSessionUnavailable`；后台线程不冻结 UI |
| 现有测试覆盖 | `SerialWriterNeverBlocksCallerDuringStalledStream...` 验证调用方不阻塞，但**未验证 worker 自身卡死时 resize/后续输入的命运** |
| 建议验证方法 | 故障注入：让 `_writeBytes` 永久阻塞，观测后续输入与 resize 是否停滞；引入 CancellationToken 验证可终止 |
| 建议整改方向 | 写入加超时与可取消语义；resize 走独立通道或优先处理；明确「写入成功」定义 |
| 建议归属阶段 | NRP-2 |
| 依赖关系 | 与 NRP-R001 同源，建议合并设计 |
| 验收标准 | 写入阻塞不阻断 resize；存在可终止阻塞写的机制；阻塞有诊断上报 |

### NRP-R003 — 「入队成功」被当作「发送成功」

| 字段 | 内容 |
| --- | --- |
| 所属模块 | NRP-0.3 SSH 写入 / 消息桥 |
| 风险等级 | **P1 — High** |
| 证据状态 | **Code-Confirmed** |
| 涉及文件/类/方法 | `TerminalSerialWriter.EnqueueInput` L38-44；`TerminalSession.WriteInput` L1017-1029；`MainWindow.SendCurrentCommand` L1599-1622；`MainWindow.SendToCommandTarget` L1067-1072 |
| 源码位置 / Commit | `win/Terminal/TerminalSerialWriter.cs:43`；`win/TerminalSession.cs:1023`；`win/MainWindow.xaml.cs:1613,1070` / `0c62b87` |
| 调用链 | `WriteInput` → `EnqueueInput` 返回 true → `SendText` 返回 true → 命令框清空输入框 + `_cmdHistory.Push` |
| 触发条件 | 入队成功但 worker 未写出/写失败/会话在写出前断开 |
| 风险描述 | `EnqueueInput` 返回 true 仅表示进入内存队列；`WriteInput`/`SendText` 原样上抛该 true。命令框据此清空并记入历史，用户认为命令已发送。底层写失败是异步通过 `MarkSessionUnavailable` 反馈，与该条命令不关联。违背核心原则「不得将已进入本地队列等同于已成功发送」 |
| 实际影响范围 | 命令框/命令板显示发送成功但远端未执行；用户输入无回显 |
| 与 A/B 关联 | **B 类相关**：Enter 后命令框清空但远端无响应；用户无法通过 UI 判断命令是否已送达 |
| 已有保护 | S4 已加 `_onWriteError` 写失败回调与「命令未发送：会话连接不可用」提示（仅覆盖入队返回 false 或会话已断的情况） |
| 现有测试覆盖 | `SerialWriterReportsWriteFailureInsteadOfSwallowingIt`（验证回调上报）；无「入队成功但写失败」端到端语义测试 |
| 建议验证方法 | 命令框发送 + 注入写失败，观察输入框是否被清空、历史是否被污染、是否有可感知反馈 |
| 建议整改方向 | 区分「已入队/已写出/远端已确认」三级状态；命令框仅在写出确认后清空；失败命令可重发不重复 |
| 建议归属阶段 | NRP-1（诊断）+ NRP-2（语义） |
| 依赖关系 | 依赖 NRP-1 的最近写入完成时间/写入结果指标 |
| 验收标准 | UI 不再把仅入队显示为成功；写失败有明确、逐条的用户反馈与状态 |

### NRP-R004 — TerminalOutputBatcher 背压丢弃最旧数据，破坏终端状态连续性

| 字段 | 内容 |
| --- | --- |
| 所属模块 | NRP-0.3 输出缓冲与渲染 |
| 风险等级 | **P1 — High** |
| 证据状态 | **Code-Confirmed** |
| 涉及文件/类/方法 | `Terminal/TerminalOutputBatcher.cs` — `Enqueue` L53-58；`DroppedChunkCount` L29 |
| 源码位置 / Commit | `win/Terminal/TerminalOutputBatcher.cs:11,29,53-58` / `0c62b87` |
| 调用链 | ReadPump → `EnqueueOutputBytes` → `batcher.Enqueue` → 超 `_maxPendingBytes`(2MiB) → `Dequeue()` 最旧块 `DroppedChunkCount++` |
| 触发条件 | 远端大量输出（如 `find /`、编译日志、cat 大文件）+ UI Dispatcher 消费慢 |
| 风险描述 | 队列按**字节块**丢弃最旧数据。终端控制序列、光标定位、alt-screen、颜色状态具有连续性；丢弃任意中间块会破坏 xterm 屏幕状态，导致显示错位/状态失真。`ExtractIncompleteANSI` 仅处理**块边界**的 ANSI 截断，不处理「整块丢失」。`DroppedChunkCount` 仅内部计数，无日志/UI 上报 |
| 实际影响范围 | 终端显示与真实远端屏幕状态不一致；用户误判命令结果 |
| 与 A/B 关联 | **A/B 类间接相关**：大量输出期间丢弃可能掩盖提示符/回显，表现为「输入无响应」或「Enter 无响应」的观感 |
| 已有保护 | 2MiB 上限防止内存无限增长；`Reset()` 清队列；合批减少 Dispatcher 压力 |
| 现有测试覆盖 | `OutputBatcherDropsOldestChunksUnderBackpressure...` 验证丢弃发生，但**未验证丢弃后终端状态一致性** |
| 建议验证方法 | 注入带光标移动/颜色的连续输出流触发丢弃，比对 xterm 最终屏幕与预期；验证丢弃计数是否上报 |
| 建议整改方向 | 背压应减速读取或明确提示，而非静默丢块；丢弃计数纳入诊断；评估保留控制序列完整性。**第二轮修订**：SSH.NET `_readBuffer` 随到达数据增长、WINDOW_ADJUST 在协议收包时发出，暂停应用层 Read **不等于**端到端背压；ACK 与上游映射方案须先经 NRP-1B 验证 |
| 建议归属阶段 | NRP-2 |
| 依赖关系 | 依赖 NRP-1 数据丢弃计数指标 |
| 验收标准 | 不再静默丢弃破坏状态的数据；丢弃事件可诊断；大量输出下终端状态与远端一致 |

### NRP-R005 — WebView2 进程异常退出/页面重载缺乏健康监测

| 字段 | 内容 |
| --- | --- |
| 所属模块 | NRP-0.2/0.3 消息桥 |
| 风险等级 | **P1 — High** |
| 证据状态 | **Code-Confirmed**（无 ProcessFailed 订阅为事实；实际触发概率待验证） |
| 涉及文件/类/方法 | `TerminalSession.InitAsync` L345-425；全局 grep 无 `ProcessFailed`/`CoreWebView2ProcessFailed` |
| 源码位置 / Commit | `win/TerminalSession.cs:386-424`；`win/` 全目录无 ProcessFailed 处理 / `0c62b87` |
| 调用链 | InitAsync 等待 `ready`（10s 超时）→ 运行期无 WebView2 进程健康订阅 |
| 触发条件 | 运行期 WebView2 渲染进程崩溃、`msedgewebview2.exe` 被回收、页面导航重载 |
| 风险描述 | 初始化阶段有 ready 握手 + 超时保护，但**运行期**无 `CoreWebView2.ProcessFailed` 事件。进程崩溃后 `_connected` 仍为 true、SSH 会话仍存活，桥消息 `PostWebMessage` 静默 catch（L1954-1955），UI 显示已连接但终端无回显/无渲染。页面重载后 `_jsReady` 无重置机制（ready 由页面主动 post）。**第二轮修订**：NexShell 各标签共享 `_sharedEnv`，browser process 故障会影响同一 environment 的**所有标签**；页面重载成功不代表终端 ANSI/光标/全屏程序/滚动历史状态同步，无法证明同步时必须标记失同步 |
| 实际影响范围 | 终端显示冻结但连接状态误报；输入写入 SSH 仍在进行，用户完全无法感知 |
| 与 A/B 关联 | **A 类强相关**：渲染进程崩溃 → 无字符回显；**B 类相关**：输出不再渲染，Enter 后看不到响应 |
| 已有保护 | InitAsync 的 ready 握手与 25s/10s 超时；`TryClearWebView2Locks` 重试；`Navigate` 失败回填 navFailed |
| 现有测试覆盖 | 无 WebView2 生命周期测试（需 Windows GUI 环境） |
| 建议验证方法 | 运行期 kill msedgewebview2 渲染进程，观察 UI 状态与诊断；验证是否可恢复或明确报错 |
| 建议整改方向 | 订阅 `ProcessFailed`，区分可恢复/不可恢复；健康状态纳入诊断；失败时明确同步会话状态 |
| 建议归属阶段 | NRP-1（诊断）+ NRP-3（生命周期） |
| 依赖关系 | 依赖 NRP-1 WebView2 健康指标 |
| 验收标准 | WebView2 异常可被检测并反映到会话状态；有明确恢复或报错路径 |

---

## 二、SSH 连接引擎

### NRP-R006 — 依赖 SSH.NET 私有字段 `_channel` 反射实现 PTY resize

| 字段 | 内容 |
| --- | --- |
| 所属模块 | NRP-0.2 SSH Channel / 窗口同步 |
| 风险等级 | **P2 — Medium**（命中即静默失效，但有降级保护） |
| 证据状态 | **Code-Confirmed**（NRP-0R 已核查 SSH.NET 2026.0.1 源码：反射目标**当前有效**，且存在公开 API 可直接替代） |
| 涉及文件/类/方法 | `TerminalSession.CacheChannelReflection` L941-956；`SendPtyResizeSync` L1854-1865 |
| 源码位置 / Commit | `win/TerminalSession.cs:945-949,1862` / `0c62b87`；参考 `sshnet@eaa52db:src/Renci.SshNet/ShellStream.cs:296`（`ChangeWindowSize`） |
| 调用链 | `Connect` → `CacheChannelReflection(shell)` → `GetField("_channel", NonPublic\|Instance)` → `GetMethod("SendWindowChangeRequest")` → resize 时 `wc.Invoke` |
| 触发条件 | SSH.NET 版本升级改变私有字段名/方法签名，或 AOT/裁剪移除私有成员 |
| 风险描述 | 通过反射访问 `ShellStream._channel` 私有字段并调用其 `SendWindowChangeRequest`。**NRP-0R 核验：2026.0.1 中 `_channel`（`ShellStream.cs:26`）与 `SendWindowChangeRequest(uint,uint,uint,uint)`（`ChannelSession.cs:242`）均存在，反射目标可用；尚无证据证明 R006 是 A/B 故障根因，反射目标存在也不代表运行期调用必然成功**；但同版本已提供公开 `ShellStream.ChangeWindowSize(uint,uint,uint,uint)`（`ShellStream.cs:296`，内部同样调用 `SendWindowChangeRequest`），因此反射属**不必要的私有依赖**——无升级收益、仅增加未来兼容风险。反射失败被 try/catch 静默吞掉，`resize` 静默失效且无诊断 |
| 实际影响范围 | PTY 尺寸不同步；宽字符/全屏程序显示错位；无日志 |
| 与 A/B 关联 | 与 A/B 类弱相关（显示类问题，非输入无响应主因） |
| 已有保护 | 两层 try/catch；`EnsureIoPipelines` 每次连接重建时刷新反射缓存 |
| 现有测试覆盖 | 无（反射依赖 UI/真实 ShellStream） |
| 建议验证方法 | 已由 NRP-0R 完成程序集源码核查；整改后在真实 SSH 上验证 resize 生效（NRP-1B） |
| 建议整改方向 | 直接改用公开 `ShellStream.ChangeWindowSize()`，移除反射与两层 MethodInfo 缓存；失败时记录诊断而非静默吞掉 |
| 建议归属阶段 | NRP-2 |
| 依赖关系 | 无（公开 API 已确认可用，整改成本低） |
| 验收标准 | 反射访问完全移除；resize 生效且有失败诊断 |

### NRP-R007 — 网络半开/休眠唤醒无应用层检测，KeepAlive 覆盖不足

| 字段 | 内容 |
| --- | --- |
| 所属模块 | NRP-0.2 连接状态 / 网络中断 |
| 风险等级 | **P1 — High** |
| 证据状态 | **Suspected**（代码机制支持推断，缺实时环境验证） |
| 涉及文件/类/方法 | `TerminalSession.Connect` L845（KeepAliveInterval=30s）；`ReadPump` L881-939；`MarkSessionUnavailable` L175-195；`OpenSSH` `ServerAliveInterval=30` |
| 源码位置 / Commit | `win/TerminalSession.cs:845,881-939,175-195` / `0c62b87` |
| 调用链 | TCP 半开 → SSH KeepAlive 无响应 → 依赖 SSH.NET 内部超时或 shell.Read 抛异常 → ReadPump finally → Dispatcher 标记断开 |
| 触发条件 | 网络半开、系统休眠唤醒、服务端静默丢包、防火墙黑洞 |
| 风险描述 | 仅有 SSH 层 KeepAlive（30s），无应用层心跳/最近输出时间监测。半开连接下 `shell.Read` 可长期阻塞，`_connected` 保持 true，命令框继续接受输入（写入可能成功进缓冲但远端收不到）。S4 的 `MarkSessionUnavailable` 依赖「写入失败或 ExecAsync 检查」等主动触发，被动半开无触发源 |
| 实际影响范围 | 连接状态与实际通信状态长时间不一致；输入静默丢失 |
| 与 A/B 关联 | **A/B 类强相关候选**：半开连接下输入无回显（A）、Enter 无响应（B），且状态栏仍显示已连接 |
| 已有保护 | KeepAlive 30s；ReadPump finally 清 `_connected`；`MarkSessionUnavailable` 同步 UI；OpenSSH ServerAliveInterval |
| 现有测试覆盖 | 无（需真实网络故障注入） |
| 建议验证方法 | 网络故障注入（切断/黑洞 30–120s）、休眠唤醒，观测多久标记断开、输入是否有反馈 |
| 建议整改方向 | 增加最近输出/输入确认时间指标、应用层心跳、可感知的半开判定与恢复策略 |
| 建议归属阶段 | NRP-1（诊断）+ NRP-3（生命周期） |
| 依赖关系 | 依赖 NRP-1 最近输入/输出时间指标 |
| 验收标准 | 半开连接在可接受时间内被检测并同步 UI；无静默输入丢失 |

### NRP-R008 — SSH 连接超时与取消依赖第三方库行为

| 字段 | 内容 |
| --- | --- |
| 所属模块 | NRP-0.2 TCP/DNS/握手 |
| 风险等级 | **P2 — Medium** |
| 证据状态 | **Code-Confirmed**（配置为事实；实际超时有效性 Environment-Limited） |
| 涉及文件/类/方法 | `BuildConnectionInfo` L1685-1764（Timeout 5s/8s）；`ResolveFast` L1641-1675（DNS 500ms `task.Wait`） |
| 源码位置 / Commit | `win/TerminalSession.cs:1648-1649,1750-1757` / `0c62b87` |
| 调用链 | `Connect` → `ResolveFast`（Dns.GetHostAddressesAsync + Wait(500ms)）→ `BuildConnectionInfo` → `SshHostKeyGuard.Connect` |
| 触发条件 | DNS 异常缓慢、TCP 连接 hangs、服务端握手不完成 |
| 风险描述 | `ResolveFast` 使用 `task.Wait(500ms)` 同步等待（在 `Task.Run(Connect)` 后台线程，非 UI，尚可接受）；超时后原样返回主机名。SSH.NET `ConnectionInfo.Timeout` 是否覆盖完整握手/认证阶段取决于库实现，`attempt.Token` 无法真正中断 `client.Connect()` 同步调用（仅在关键节点 ThrowIfStale）。**第二轮修订**：`ConnectAsync(CancellationToken)` 在 2026.0.1 中存在但仅部分可取消（KEX/服务接受走无 token 的 `WaitOnHandle`、认证为同步）；NexShell 当前走同步 `Connect()`；代次失效 ≠ 底层建连 I/O 终止 |
| 实际影响范围 | 极端情况下连接尝试耗时超预期、取消不即时 |
| 与 A/B 关联 | 与 A/B 类弱相关（连接阶段问题） |
| 已有保护 | DNS 500ms 限时 + 回退；`ThrowIfStale` 代次校验；连接失败就地 Dispose |
| 现有测试覆盖 | 无真实连接超时测试 |
| 建议验证方法 | 注入慢 DNS/无响应 TCP，测量 ConnectAsync 取消延迟 |
| 建议整改方向 | 明确连接超时边界；使取消能中断建连；记录连接阶段耗时诊断 |
| 建议归属阶段 | NRP-3 |
| 依赖关系 | 需隔离网络故障环境 |
| 验收标准 | 取消可在界定时限内终止建连；超时行为可预测 |

### NRP-R009 — 认证私钥加载失败的回退路径覆盖差异

| 字段 | 内容 |
| --- | --- |
| 所属模块 | NRP-0.2 认证 / 回退 |
| 风险等级 | **P2 — Medium** |
| 证据状态 | **Code-Confirmed**（行为差异为设计，影响待评估） |
| 涉及文件/类/方法 | `BuildConnectionInfo` L1690-1711；`Connect` L831-839；`CreateSftpClient/CreateScpClient` L1310-1315；`OpenSshFallbackPolicy` 全文 |
| 源码位置 / Commit | `win/TerminalSession.cs:1690-1711,831-839,1310-1343`；`win/Terminal/OpenSshFallbackPolicy.cs` / `0c62b87` |
| 调用链 | 私钥加载失败 → `keyLoadError` → 主连接回退 OpenSSH；SFTP/SCP 工厂仅记日志跳过公钥认证 |
| 触发条件 | 配置了 SSH.NET 不支持格式的私钥（加密方式/格式）且同时用于终端与 SFTP |
| 风险描述 | 主终端对私钥不支持会回退 OpenSSH，但 OpenSSH 会话**不支持 SFTP 面板**（`CreateSftpClient` 明确抛异常）。SFTP/SCP 路径对同一私钥只跳过公钥认证、改走密码，行为与主连接不一致。这是已知设计约束，非新增缺陷，但对「文件完整性」场景构成功能边界 |
| 实际影响范围 | FIDO2/特殊私钥用户无法使用内置 SFTP 面板；需改用密码或scp命令 |
| 与 A/B 关联 | 与 A/B 类无关 |
| 已有保护 | 明确错误提示；代理路径严格拒绝回退 |
| 现有测试覆盖 | `S3FallbackAndMonitorTests` / `HostKeyVerificationTests`（策略纯函数级） |
| 建议验证方法 | 使用不支持格式私钥验证回退与 SFTP 提示一致性 |
| 建议整改方向 | 维持约束并记录为已知限制；后续必须明确向用户展示 SFTP 不可用原因（本轮不改业务行为）；评估 OpenSSH sftp 子系统可行性成本较高，非默认方案 |
| 建议归属阶段 | NRP-4（如用户有实际诉求） |
| 依赖关系 | 无紧迫依赖 |
| 验收标准 | 行为差异在文档与 UI 中明确；无静默失败 |

---

## 三、会话生命周期与并发

### NRP-R010 — TerminalSerialWriter.Dispose 不等待 worker 退出，取消无法中断同步写

| 字段 | 内容 |
| --- | --- |
| 所属模块 | NRP-0.4 资源释放 |
| 风险等级 | **P2 — Medium** |
| 证据状态 | **Code-Confirmed** |
| 涉及文件/类/方法 | `TerminalSerialWriter.Dispose` L110-117；`WorkerLoop` L66-108 |
| 源码位置 / Commit | `win/Terminal/TerminalSerialWriter.cs:110-117,66-108` / `0c62b87` |
| 调用链 | `Disconnect`/`EnsureIoPipelines` → `serialWriter.Dispose()` → `_cts.Cancel()` + `_signal.Release()`；worker 若卡在 `_writeBytes` 不响应取消 |
| 触发条件 | dispose 时 worker 正在进行同步写 / 等待 `_signal` |
| 风险描述 | `Dispose()` 不 awaits/join `_worker`，不释放 `_signal`。若 worker 卡在同步写，取消令牌无法中断，`_cts.Dispose()` 与仍在执行 `WaitAsync(token)` 的 worker 存在潜在竞争；worker 可能继续对已释放资源写入。与 R002 同源。**第二轮修订**：此类会话应视为 Quarantined 而非 Released；逻辑取消、I/O 终止与物理资源释放必须分别判定 |
| 实际影响范围 | 释放后残留后台写；潜在的 ObjectDisposedException（被 catch 吞掉） |
| 与 A/B 关联 | 与 A/B 类间接相关（会话切换/关闭时残留输入输出） |
| 已有保护 | `ReleaseSignal()` catch `ObjectDisposedException`；worker 循环检查 token |
| 现有测试覆盖 | 无 dispose 竞态测试 |
| 建议验证方法 | 写入阻塞时 dispose，观测 worker 是否退出、是否抛未观察异常 |
| 建议整改方向 | Dispose 等待 worker 或明确不可中断语义；统一取消/释放顺序 |
| 建议归属阶段 | NRP-3 |
| 依赖关系 | 与 NRP-R002 关联 |
| 验收标准 | dispose 后无残留写入；无未观察异常 |

### NRP-R011 — 关闭/退出时读线程与资源释放竞态，无 Join

| 字段 | 内容 |
| --- | --- |
| 所属模块 | NRP-0.4 生命周期 |
| 风险等级 | **P2 — Medium** |
| 证据状态 | **Code-Confirmed**（无 Join 为事实；是否引发故障 Environment-Limited） |
| 涉及文件/类/方法 | `TerminalSession.Disconnect` L2070-2071（`_readThread = null`，注释明确不 Join）；`OnClosed` L2811-2820；`CloseTabAsync` L919-940 |
| 源码位置 / Commit | `win/TerminalSession.cs:2070-2071`；`win/MainWindow.xaml.cs:2811-2820,919-940` / `0c62b87` |
| 调用链 | 关闭标签/窗口 → `Disconnect`（SyncRoot 内 Dispose 资源，不 Join 读线程）→ `session.Dispose()` |
| 触发条件 | 读泵阻塞在 `shell.Read` 时关闭标签/退出 |
| 风险描述 | 为避免 UI 冻结有意不 Join 读线程（IsBackground=true，进程退出时强杀）。读泵 finally 通过 Dispatcher.BeginInvoke 回调 UI，窗口销毁时 catch 吞掉。资源释放完成无明确判定依据，靠字段置 null + Dispose 调用。**第二轮修订**：不得在 UI 线程长阻塞 Join/Dispose；无验证依据时保持 Quarantined/Unknown，不得标记 Released |
| 实际影响范围 | 释放顺序不完全确定；进程退出时残留后台线程被强杀 |
| 与 A/B 关联 | 与 A/B 类弱相关（切换/关闭场景） |
| 已有保护 | 全 try/catch；`IsBackground=true`；SyncRoot 互斥；`_sessionLifecycleGate` 串行化关闭/重连 |
| 现有测试覆盖 | `ConnectionLifecycleTests`（代次闸门并发测试，纯逻辑）；无真实读线程竞态测试 |
| 建议验证方法 | 连接中快速关闭标签/退出，检测资源泄漏与未观察异常 |
| 建议整改方向 | 明确异步释放协议；资源生命周期表落地为可观测状态 |
| 建议归属阶段 | NRP-3 |
| 依赖关系 | 无 |
| 验收标准 | 关闭/退出无未观察异常；资源释放可判定 |

### NRP-R012 — 输出丢弃等诊断信息无持久化，无法定位 A/B 故障

| 字段 | 内容 |
| --- | --- |
| 所属模块 | NRP-0.7 诊断能力 |
| 风险等级 | **P1 — High**（诊断缺口本身对专项推进的影响） |
| 证据状态 | **Code-Confirmed** |
| 涉及文件/类/方法 | `TerminalOutputBatcher.DroppedChunkCount` L29（无消费方）；`Log.cs` 全文；`TerminalSession` 无 Session/Epoch 维度日志 |
| 源码位置 / Commit | `win/Terminal/TerminalOutputBatcher.cs:29`；`win/Logging/Log.cs`；`win/TerminalSession.cs` 日志调用 / `0c62b87` |
| 调用链 | 写失败/读关闭/桥异常 → 部分有日志，但无「输入队列深度、最近写入时间、丢弃计数、最近渲染时间、Epoch」等关键指标 |
| 触发条件 | 排查 A/B 类偶发故障时 |
| 风险描述 | 现有日志覆盖连接/认证/写失败等主要异常，但缺少定位 A/B 所需的时序指标：Session ID、Connection Epoch、最近输入/入队/写入开始/写入完成/输出读取/渲染提交时间、输入/输出队列深度、丢弃计数、活跃后台任务数、WebView2 健康状态。日志行无 Session/Epoch 关联字段，多会话并行时难以归因 |
| 实际影响范围 | A/B 故障当前不可诊断，无法区分是输入侧还是输出侧、本地还是远端 |
| 与 A/B 关联 | **直接关联**：这是本专项最大的诊断缺口 |
| 已有保护 | 文件日志按天归档 + 运行时日志滚动；`GetRecentOutput` 保留最近 500KB 输出快照 |
| 现有测试覆盖 | 不适用（诊断能力） |
| 建议验证方法 | 设计最小指标集并在 NRP-1 注入验证 |
| 建议整改方向 | 建立按 Session/Epoch 关联的最小诊断指标集（遵守最小信息原则，禁止记录命令正文/凭据/完整输出） |
| 建议归属阶段 | **NRP-1** |
| 依赖关系 | NRP-2/3/5 的风险验证均依赖此 |
| 验收标准 | 关键时序指标可观测且不含敏感数据；可由日志定位 A/B 故障所在环节 |

### NRP-R013 — 辅助功能与终端共享 SshClient，异常可互相影响

| 字段 | 内容 |
| --- | --- |
| 所属模块 | NRP-0.6 辅助功能隔离 |
| 风险等级 | **P2 — Medium** |
| 证据状态 | **Suspected**（共享为事实，实际拖垮主会话需验证） |
| 涉及文件/类/方法 | `TerminalSession.ExecAsync` L1073-1218（`_ssh.CreateCommand` L1203）；`MainWindow` 注入 ExecRunner L190、监控 L2011、OS 探测 L664/673、W4c L1834 |
| 源码位置 / Commit | `win/TerminalSession.cs:1203`；`win/MainWindow.xaml.cs:190,664,673,1834,2011` / `0c62b87` |
| 调用链 | 监控/工具/补全/打包/W4c → `ExecAsync` → `_ssh.CreateCommand`（同一 SshClient 新通道） |
| 触发条件 | 辅助命令通道异常、并发超限、SshClient 进入故障态 |
| 风险描述 | 所有辅助功能在同一 SshClient 上创建命令通道。虽然有独立通道、超时、单飞、并发上限 3 等保护，但共享 SshClient 的连接状态与资源。SSH.NET 在高并发通道下若出现通道泄漏或连接级异常，可能同时影响交互式 PTY。区别于「正常资源共享」，风险在于缺少通道数与失败率的隔离/熔断 |
| 实际影响范围 | 辅助功能异常理论上可影响主终端会话 |
| 与 A/B 关联 | 与 A/B 类弱相关候选（若 auxiliary Exec 异常牵连 SshClient） |
| 已有保护 | 独立通道；`CreateLinkedTokenSource` + CancelAfter；监控单飞 + 1.2s 防抖 + 5s 超时；W4c 并发 3 + 输出 12000 字符上限；失败不走静默空串 |
| 现有测试覆盖 | 无真实 SSH 多通道并发测试 |
| 建议验证方法 | 多辅助功能并发 + 注入通道异常，观测主终端是否受影响 |
| 建议整改方向 | 增加通道级失败隔离/熔断；评估高频监控的执行频率；**不默认改为独立 SSH 连接** |
| 建议归属阶段 | NRP-4 |
| 依赖关系 | 依赖 NRP-1 活跃后台任务数指标 |
| 验收标准 | 辅助功能异常不导致主终端不可用；有并发上限与可观测性 |

---

## 四、SFTP 与文件安全

### NRP-R014 — SFTP/SCP 原子写回安全性已具备（历史 R1/W2 整改核验）

| 字段 | 内容 |
| --- | --- |
| 所属模块 | NRP-0.5 文件安全 |
| 风险等级 | —（核验项，非缺陷） |
| 证据状态 | **Resolved**（历史整改，本轮源码核验确认） |
| 涉及文件/类/方法 | `Sftp/RemoteFileOverwrite.cs` — `SaveBytes`/`ReplaceUploadedTemp`；`Sftp/RemoteFs/RemoteFsAtomicStore.cs`；`Sftp/SftpConnectionEpoch.cs`；`Sftp/RemoteDirectoryRefreshCoordinator.cs`；`Store/RemoteEditTargetGuard` |
| 源码位置 / Commit | `win/Sftp/RemoteFileOverwrite.cs:66-184` 等 / `0c62b87` |
| 核验结论 | 上传先写远端临时文件 → 校验字节数 → 同步权限 → 支持原子 rename 则直接替换、否则备份交换 + 回滚，失败保留备份并明确报错；`VerifyUploadedSize=true`；会话/连接/目录三重启校验防旧任务污染新连接；编辑器保存有 `ResolveSaveTarget` 会话绑定校验。**不得重复提出已完成的 W2/R1 整改** |
| 现有测试覆盖 | `LocalTransactionAndTargetTests`、`SftpEditorAndRefreshTests`、`SftpScpAndTransferTests`、`LocalArchiveIntegrationTests` |
| 建议 | 维持；NRP-4 仅补充真实 SSH 场景的传输中断/取消端到端测试 |

### NRP-R015 — SCP 后端通过 ExecAsync 同步桥接，取消语义受限

| 字段 | 内容 |
| --- | --- |
| 所属模块 | NRP-0.5 SCP 路径 |
| 风险等级 | **P2 — Medium** |
| 证据状态 | **Code-Confirmed** |
| 涉及文件/类/方法 | `Sftp/ScpBackend.cs` L35/63/102/152（`ExecAsync(...).GetAwaiter().GetResult()` 同步等待） |
| 源码位置 / Commit | `win/Sftp/ScpBackend.cs:35,63,102,152` / `0c62b87` |
| 调用链 | SCP 目录列举 → `ExecAsync(...).GetAwaiter().GetResult()` → 同步阻塞调用线程 |
| 触发条件 | SCP 后端列目录/操作时网络慢或命令超时 |
| 风险描述 | SCP 后端用 `.GetAwaiter().GetResult()` 同步等待异步 Exec，阻塞调用线程（若从 UI 线程调用则阻塞 UI）。ExecAsync 有超时与取消，但同步桥接可能使取消不即时、UI 卡顿 |
| 实际影响范围 | SCP 文件列表操作可能卡顿；取消响应慢 |
| 与 A/B 关联 | 与 A/B 类弱相关（若阻塞 UI 线程可能影响输入） |
| 已有保护 | ExecAsync 超时；D-010 不可响应取消的后端不暴露取消入口 |
| 现有测试覆盖 | `SftpScpAndTransferTests`（解析逻辑级） |
| 建议验证方法 | 慢 SCP 后端下列目录，测 UI 响应与取消延迟 |
| 建议整改方向 | 评估异步化 SCP 后端；明确调用线程 |
| 建议归属阶段 | NRP-4 |
| 依赖关系 | 无 |
| 验收标准 | SCP 操作不阻塞 UI；取消可感知 |

### NRP-R016 — 终端焦点、输入路由及标签切换过程中的输入目标错误（新增候选）

| 字段 | 内容 |
| --- | --- |
| 所属模块 | NRP-0.3 输入采集 / NRP-0.4 会话切换（A 类故障候选） |
| 风险等级 | **P2 — Medium**（初始等级，用户指定） |
| 证据状态 | **Suspected**（结构性风险可见，但未复现、未确认与 A/B 故障的因果） |
| 涉及文件/类/方法 | `MainWindow.OnTabSelectionChanged` L951-967；`MainWindow.SendCurrentCommand` L1599-1622（`CmdInput.Focus()`）；`TerminalSession.FocusWhenReady/FocusTerminal` L1959-1976；`web/terminal.html` `term.onData` L106 |
| 源码位置 / Commit | `win/MainWindow.xaml.cs:951-967,1613-1621`；`win/TerminalSession.cs:1959-1976` / `0c62b87` |
| 调用链 | 切换标签 → `OnTabSelectionChanged` 仅切换 `View.Visibility`（L955-958），**未调用 `FocusTerminal()`** → 键盘焦点可能停留在旧标签/命令框；命令框发送后 `CmdInput.Focus()` 将焦点留在输入框（L1621） |
| 触发条件 | 多标签切换后直接输入；命令框发送后期望回到终端输入；快捷键/IME 组合输入时焦点在输入框与 xterm 之间切换 |
| 风险描述 | 标签切换未显式恢复 xterm 焦点，且命令框发送后焦点停留在命令框（设计如此）。若用户以为在终端输入而焦点实际在命令框或其他标签，则按键进入错误目标 → 表现为「终端无字符回显」（A 类观感）。NRP-0R 对照：Tabby 在 `focused$.subscribe(() => frontend?.focus())`（`baseTerminalTab.component.ts:307-309`）显式于标签聚焦时恢复前端焦点，并以 `MultifocusService` 显式管理多目标输入路由。NexShell 当前无等价的标签聚焦→终端聚焦联动。此为结构性差异，非已确认故障 |
| 实际影响范围 | 多标签用户、命令框与终端交替使用场景；可能造成输入进入错误目标 |
| 与 A/B 关联 | **A 类强相关候选**（焦点错误→按键不进终端→无回显）；B 类弱相关 |
| 已有保护 | `FocusWhenReady` 在连接完成后调用（L618）；命令框 Esc 回终端（MainWindow L1279）；`FocusTerminal()` 方法存在供显式调用 |
| 现有测试覆盖 | 无 GUI 焦点测试（需 Windows 实机） |
| 建议验证方法 | NRP-1B 实机 GUI：多标签切换后直接打字、命令框发送后输入，检查按键落点；参考 Tabby 的 focused$→focus 模式评估是否引入显式联动 |
| 建议整改方向 | 证据驱动：若复现，评估在 `OnTabSelectionChanged` 中恢复活动终端焦点（**不无条件强制聚焦**，须尊重用户主动聚焦的输入框）；增加焦点状态到诊断指标（输入来源及焦点状态）。**第二轮修订（D-NRP-18）**：先诊断、后复现、再决定是否整改；保持 P2 / Suspected，不因形成设计方案而关闭或升级，本轮不改焦点行为 |
| 建议归属阶段 | NRP-1（诊断埋点）→ NRP-3（若复现则局部整改） |
| 依赖关系 | 依赖 NRP-1 焦点状态指标与 NRP-1B GUI 基线 |
| 验收标准 | 标签切换/命令框发送后输入目标符合用户预期；焦点状态可诊断；不存在无条件强制聚焦导致的输入框劫持 |

---

## 五、风险统计

### 按等级

| 等级 | 数量 | 编号 |
| --- | --- | --- |
| P0 Critical | 0 | — |
| P1 High（未关闭） | 7 | R001, R002, R003, R004, R005, R007, R012 |
| P2 Medium（未关闭） | 8 | R006, R008, R009, R010, R011, R013, R015, **R016（新增）** |
| P3 Low | 0 | — |
| **未关闭合计** | **15** | 7（P1）+ 8（P2） |
| Resolved 核验项 | 1 | R014（不计入未关闭） |

### 按证据状态（未关闭风险）

| 状态 | 数量 | 编号 |
| --- | --- | --- |
| Code-Confirmed | 12 | R001, R002, R003, R004, R005, R006, R008, R009, R010, R011, R012, R015 |
| Suspected | 3 | R007, R013, **R016（新增）** |
| Reproduced | 0 | A/B 故障均未复现 |
| Resolved | 1 | R014 |

### 统计修订说明（NRP-0R）

- 原 NRP-0 表将 P2 误写为 8 并附注「+R014 不计」，实际当时 P2 未关闭为 7（R014 属 Resolved）。用户给出的复核基线 P1=7 / P2=7 / Resolved=1 / 未关闭合计=14 与实际一致。
- 本轮按用户指令新增 **R016**（P2 / Suspected，终端焦点与输入路由），P2 未关闭变为 8，未关闭合计变为 **15**。
- R006 的「字段在 2026.0.1 是否存在」子项已由 NRP-0R 源码核查关闭（确认存在且有公开 API 替代），不再是 Environment-Limited。
- 证据等级口径：Code-Confirmed 指源码/调用链可确认缺陷存在；Suspected 指有合理风险证据但未复现；Reproduced 本轮为 0；不得将历史测试通过记录当作本轮结果。

---

## 六、历史 12 条线索逐项核验

| # | 历史线索 | 当前 HEAD 核验结论 | 对应风险 |
| --- | --- | --- | --- |
| 1 | TerminalSerialWriter 输入队列可能缺少容量限制 | **成立**，`ConcurrentQueue` 无界、EnqueueInput 无上限 | NRP-R001 |
| 2 | 同步 SSH 写入可能阻塞串行处理任务 | **成立**，worker 内同步 `_writeBytes` 无超时；但不阻塞 UI（已有改进） | NRP-R002 |
| 3 | 输入与 Resize 操作可能共用串行处理任务 | **成立**，workers 先 drain 输入再处理 resize | NRP-R002 |
| 4 | 输入成功返回可能仅代表已入队 | **成立**，EnqueueInput 返回 true 即入队；写失败异步反馈不关联命令 | NRP-R003 |
| 5 | Dispose 及取消机制可能无法及时终止正在执行的同步写入 | **成立**，Dispose 不等待 worker、token 无法中断同步写 | NRP-R010 |
| 6 | TerminalOutputBatcher 积压达上限后丢弃旧数据 | **成立**，2MiB 超限 Dequeue 最旧块 | NRP-R004 |
| 7 | 输出数据丢弃可能破坏终端状态连续性 | **成立**，按块丢弃无状态补偿；ANSI 提取仅处理块边界 | NRP-R004 |
| 8 | SSH.NET 私有 `_channel` 反射访问存在兼容性风险 | **成立**，反射访问 `_channel`/`SendWindowChangeRequest`；2026.0.1 源码已核实字段与方法签名存在且有公开替代，运行期调用仍未验证 | NRP-R006 |
| 9 | TerminalSession 可能承担过多职责 | **成立**，2103 行含 8 类职责；已抽出 4 个协作类，非无依据重写 | 架构观察（见报告） |
| 10 | WebView2 与 xterm.js 消息桥可能缺少健康状态反馈 | **部分成立**：有 ready 握手与超时（已改进），但运行期无 ProcessFailed/健康指标 | NRP-R005, R012 |
| 11 | 辅助远程命令可能与交互式终端共享 SSH 连接资源 | **成立**：共享 SshClient，但用独立命令通道 + 超时/单飞/并发上限 | NRP-R013 |
| 12 | 现有单元测试可能无法覆盖真实 SSH 通信链路异常 | **成立**：测试为纯逻辑/隔离级，真实 SSH/sshd 为 Environment-Limited | NRP-R012 + TEST_MATRIX |

**结论**：历史 12 条线索在当前 HEAD 均未被证伪；其中 9 条完全成立、2 条部分成立/需区分设计意图、1 条（#11）属于已受控的资源共享（仍需验证隔离强度）。无一条被确认已修复。历史线索中未包含 S4 已修复的静默空串 / 写失败不上报问题（本轮核验为已改进，见 AUDIT_REPORT「已有保护措施」）。

---

## 七、第二轮补充修订说明（2026-12-17）

| 风险 | 修订要点 | 等级/证据状态变化 |
| --- | --- | --- |
| R001 | 明确串行化 ≠ 有界队列；Tabby Promise 链与 NexShell 单 worker 都只保证顺序 | 无 |
| R002 | 区分逻辑取消、I/O 终止、资源隔离与释放；远端窗口等待无公开取消 | 无 |
| R004 | 增加 SSH.NET 内部缓冲增长与 WINDOW_ADJUST 时机；暂停读泵不等于端到端背压，待 NRP-1B | 无 |
| R005 | 增加终端状态失同步判定与共享 `_sharedEnv` 下多标签影响范围 | 无 |
| R006 | 「不是 A/B 故障源」改为「尚无证据证明是 A/B 故障根因」；反射目标存在不等于运行期调用成功 | 无 |
| R008 | `ConnectAsync(CancellationToken)` 存在但部分可取消；NexShell 当前为同步 Connect | 无 |
| R009 | 保持 OpenSSH 回退后 SFTP 不可用为已知限制；后续须向用户展示原因，本轮不改行为 | 无 |
| R010/R011 | 未验证释放前保持 Quarantined/Unknown；禁止 UI 线程长阻塞 Join/Dispose | 无 |
| R016 | 先诊断、后复现、再决定整改；保持 Suspected | 无 |

统计口径保持不变：未关闭 15（P1 7 + P2 8），Resolved 1；Code-Confirmed 12 / Suspected 3 / Reproduced 0。所有「已核查源码」结论的精确路径与方法见 `NRP_00R_REFERENCE_INDEX.md` 第 7 节。

---

## 八、NRP-2 整改记录（2026-12-18，D-NRP-26 授权）

> 授权背景见 D-NRP-26：GUI 基线缺失下以源码证据 + 单元测试 + Release 构建为主验证，后续构建/使用发现问题再处理。本轮**不把任何项标为 Resolved**（实机 GUI 验收仍缺失，Resolved 保留至 NRP-7 门禁），Reproduced 仍为 0。详细实现与测试见 `NRP_02_EXECUTION_REPORT.md`。

| 风险 | NRP-2 整改内容 | 代码/单测证据 | 当前状态（未关闭） | 剩余门禁 |
| --- | --- | --- | --- | --- |
| R001 输入队列无界 | `TerminalSerialWriter` 改为有界队列（默认 4096 条 / 1 MiB），条目或字节超限整段拒绝、`RejectedFull` 状态 + `onInputRejected` 明确上报，不静默丢弃/截断 | `Nrp2TerminalPipelineTests.R001_*`（条目/字节上限、显式拒绝、回调）通过 | 缺陷已修（代码+单测） | GUI 粘贴洪峰实机；重连后无历史积压写出 |
| R002 同步写阻塞/resize | resize 与输入写入交错调度（每轮及每段写入后冲刷合并后的最新 resize）；仍单 worker，未引入并发 Channel 写入 | `R002_ResizeIsFlushedBetweenWrites...` 通过 | 缺陷部分收敛 | 底层同步写阻塞仍不可取消（SSH.NET 限制，归 NRP-3/NRP-1B 验证）；GUI 实机 |
| R003 入队即成功 | 新增 `InputEnqueueStatus`（Pending/RejectedFull/RejectedClosed）；`EnqueueInput` 明确只表示 Pending；容量拒绝不再误判为连接断开 | `R003_EnqueueInputStatusIsPending...` 通过 | 缺陷已修（代码+单测） | 命令框清空/历史行为未改（需 GUI 证据的独立切片）；远端执行确认未覆盖 |
| R004 输出静默丢弃 | 保留 2 MiB 内存保护，但每次丢弃携带字节数通过 `onDesync` 明确上报 + `output_desync` 诊断 + `Desynchronized` 生命周期状态；不自动发送 clear/reset | `R004_OutputDropReportsDesync...` / `R004_NoDropWhenWithinBudget...` 通过 | 部分整改 | 端到端 ACK 流控暂缓（D-NRP-13 前置背压验证未完成）；大量输出下屏幕状态一致性待 GUI |
| R006 反射 resize | 改用公开 `ShellStream.ChangeWindowSize(uint,uint,uint,uint)`，移除 `_channel`/`_windowChange` 反射字段与 `CacheChannelReflection`，失败记 `ResizeFailed` 诊断 | `R006_PublicChangeWindowSizeApiExists...` 通过（公开 API 存在 + 反射字段已移除）；本地 2026.0.1 程序集 XML 已核验 | 缺陷已修（代码+静态证据） | 真实 SSH 上 resize 生效待 GUI |

**统计口径**：等级与证据状态字段沿用原台账（未关闭 15 = P1 7 + P2 8，Resolved 1；Code-Confirmed 12 / Suspected 3 / Reproduced 0）。本轮提供的是**整改进展证据**，不改变 Reproduced=0 与 A/B 未复现的结论；R001–R004/R006 的「已修」为代码级收敛，实机关闭仍以 NRP-6 交叉审查与 NRP-7 稳定版验收为准。

---

## 九、NRP-3 整改记录（2026-12-18，D-NRP-27 授权）

> 本轮仅实施不依赖 NRP-1B 实测的释放判定子集（R010/R011）；底层 I/O 终止、连接取消、WebView2 自动恢复、焦点仍暂缓（D-NRP-15/16/18）。详见 `NRP_03_EXECUTION_REPORT.md`。不标任何项 Resolved，统计口径不变。

| 风险 | NRP-3 整改内容 | 代码/单测证据 | 当前状态 | 剩余门禁 |
| --- | --- | --- | --- | --- |
| R010 writer dispose 竞争 | `TerminalSerialWriter` 新增 `WorkerExited`/`WaitForWorkerExitAsync`；Dispose 只逻辑取消、不 Dispose CTS/Semaphore、不 Join；资源由 worker 独占释放，消除竞争 | `Nrp3LifecycleTests.R010_*`（收敛判定、非阻塞、阻塞写后收敛、幂等）通过 | 部分整改 | 底层同步 I/O 仍不可取消（SSH.NET 限制），须 NRP-1B 实测 |
| R011 释放无判定依据 | `TerminalSession.ObserveWriterRelease` 后台异步观测 worker 退出并记诊断；未收敛保持 Quarantined，不虚报 Released | `R011_MultipleDisposeIsIdempotent` + R010 收敛判定测试通过 | 部分整改 | 读线程/SSH 资源的完整释放判定待实机；不得 UI 线程阻塞 |

**统计口径不变**：未关闭 15 / Resolved 1 / Reproduced 0。R007/R008/R005/R016 本轮暂缓，状态与证据等级不变。

---

## 十、R007 半开可观测判定补充（2026-12-18）

> 用户明确需人工/GUI 测试项"目前基本上做不了"，要求列明并继续推进整改。人工测试项已列明于 `NRP_MANUAL_TEST_PENDING.md`。本补充只做纯逻辑、无副作用的半开诊断判定，不改变 R007 的风险等级与证据状态。

| 风险 | 补充内容 | 代码/单测证据 | 状态 | 剩余门禁 |
| --- | --- | --- | --- | --- |
| R007 半开检测 | 纯逻辑 `HalfOpenDetector` + 网络活动时间观测 + 快照 `NetworkIdleMilliseconds`/`HalfOpenStatus`；默认阈值 0 → Unknown，不预设结论；不自动断连/重连/发命令 | `Nrp3HalfOpenTests`（4 项）通过；全量 141/141 | 诊断能力增强（非关闭） | 真实阈值/复现率待 NRP-1B 的 T02/T03/T04/T05/T23 故障注入 + GUI；当前 Not Executed / Environment-Limited |

**R007 仍为 P1 / Suspected，Reproduced=0，统计口径不变。"疑似半开"仅供诊断定位，不等于故障已检测或已解决。**
