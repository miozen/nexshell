# NRP-0R 差异分析与风险—成熟实践映射

> 逐项对照 NexShell 当前实现（HEAD `0c62b87`）与 NRP-0R 已核查的成熟实现。参考版本/Commit 见 `NRP_00R_REFERENCE_INDEX.md`。**证据等级**：`已验证`=源码/官方契约已核查；`待验证`=需 NRP-1B/故障注入确认。不得将推测当事实。

## 1. 当前实现的合理部分（保留，不重复整改）

| 观察 | NexShell 现状 | 成熟实践对照 | 结论 |
| --- | --- | --- | --- |
| 单 worker 输入 FIFO | `TerminalSerialWriter` 单后台 Task + `ConcurrentQueue` + Semaphore 信号，保证按键/粘贴 FIFO | Tabby `SSHShellSession.write`/`frontendWriteLock` 用 Promise 链串行（同目的） | **保留并发模型**，仅补边界与状态语义 |
| 写失败上报 | S4 已加 `_onWriteError` → `MarkSessionUnavailable`，并有单元测试 | 成熟实践普遍要求失败可见 | **保留**，补逐条命令关联 |
| 连接代次闸门 | `ConnectionLifecycle`（epoch+token+SyncRoot），有并发测试 | Tabby `destroy()` 幂等守卫、`ssh=null` 防重入 | **保留**，纳入共享契约 |
| 三后端原子写回 | `RemoteFileOverwrite` 临时文件+校验+回滚，`Resolved`（R014） | WinSCP 等成熟客户端同原则 | **保留**，不重构 |
| UTF-8/ANSI 跨块 | 读泵 `decoder.GetChars(..., flush:false)` + `ExtractIncompleteANSI` | xterm.js WriteBuffer 分块解析 | **保留**，但整块丢弃问题另计（R004） |
| ready 握手 | `InitAsync` 等 `ready` + 超时 + 失败回滚 | 前端就绪门 | **保留**，运行期健康另计（R005） |
| 会话隔离 | 每标签独立 WebView2+SSH，`SessionId` 定向 | Tabby 每 tab 独立 session | **保留** |

## 2. 逐项风险映射（全部未关闭风险 + R016）

| Risk ID | 当前实现（源码证据） | 当前问题 | 参考项目 / 版本 | 源码依据 | 成熟实践 | 适配分析 | 建议方案 | 阶段 | 验证方法 | 证据等级 |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| **R001** | `TerminalSerialWriter.cs:18,38-44` 无界 `ConcurrentQueue` | 无数量/字节上限，可无限积压；恢复后批量写出历史输入 | Tabby `shell.ts:109-119`（**仅写入串行化，不是有界队列证据**）；xterm.js `WriteBuffer` 水位 | Tabby 写入链；`WriteBuffer.ts:174-176` | 有界缓冲 + 上游背压；超限明确失败 | NexShell 无 node-pty pause/resume，须用队列上限+可观察失败+ACK 背压（见 R004） | 局部整改：有界队列（数量+字节），溢出返回明确失败、上报诊断，禁止静默丢弃 | NRP-2 | T06 队列洪峰注入：观测深度上限、失败可见、无历史批量重发 | 已验证（风险存在）/ 待验证（整改效果） |
| **R002** | `TerminalSerialWriter.cs:76-102` worker 内 `_writeBytes` 同步；resize 在 drain 之后 | 同步写阻塞 worker 与 resize；SSH.NET `WriteAsync` 无法真正取消 | SSH.NET 2026.0.1；xterm.js；Tabby | `ShellStream.cs:793-796,895-931`；`Channel.cs:789-815`；`CoreTerminal.ts:186-197` | 无需真正取消 I/O 的架构（串行+代次废弃+resize 前置 flush） | **底层限制**：SSH.NET 无公开取消 API；不得用 `Task.WhenAny` 假超时 | 局部整改：resize 独立优先 + flush 前置；写隔离用代次废弃；显式"取消=隔离而非终止底层"语义 | NRP-2/3 | T07 写阻塞注入：resize 响应、无遗留阻塞任务、状态正确 | 已验证（限制与风险）/ 待验证（整改） |
| **R003** | `TerminalSession.cs:1017-1029` 入队即 true；`MainWindow.cs:1613-1621` 清空+记历史 | 入队成功≠写入成功；写失败异步且不逐条关联；重连可能重发不确定命令 | Tabby（写入 Promise 链，无"入队即成功"假象） | `shell.ts:109-119` | 写入结果可观察、顺序保证 | NexShell 需引入输入状态语义（Pending/Writing/Written/Failed/Unknown/Cancelled 候选） | 局部整改：区分入队/写入/远端三级；命令仅在写入确认后清空；Unknown 禁止自动重发 | NRP-1(埋点)/NRP-2 | T07 + 命令框写失败：确认不清空、不重发、有逐条反馈 | 已验证（风险）/ 待验证（状态语义有效性） |
| **R004** | `TerminalOutputBatcher.cs:53-58` 2MiB 超限丢最旧块 | 静默丢弃破坏终端状态连续性；丢弃计数无消费 | xterm.js 官方 + Tabby FlowControl | `WriteBuffer.ts:11-20,170-200`；`xtermFrontend.ts:54-89`；Flow Control 文档 | `write` callback ACK + 高低水位 + 暂停上游；**超水位抛错不静默丢** | 需新建 JS→C# 消费确认消息（Page Epoch 绑定）；ACK 映射为暂停 SSH 读泵 | 局部重构：输出端到端 ACK 流控；禁止丢弃最旧块；失同步时明确报错 | NRP-2 | T08 大量输出：ACK 生效、无静默丢、终端状态一致、内存有界 | 已验证（机制可参考）/ 待验证（端到端） |
| **R005** | 运行期无 `ProcessFailed` 订阅；`PostWebMessage` 静默 catch | WebView2 崩溃后 UI 假连接、输入无回显 | WebView2 官方 API | `CoreWebView2ProcessFailedKind` 文档 | 分级：Render→Reload、Browser→重建、Unresponsive→提示 | 可直接采用官方契约；与 SSH 状态解耦 | 局部整改：订阅 ProcessFailed + 分级处理 + 健康指标；渲染恢复须验证会话有效 | NRP-1(埋点)/NRP-3 | T18 终止渲染进程：按类型恢复/报错、SSH 会话不被误断 | 已验证（契约）/ 待验证（NexShell runtime 行为） |
| **R006** | `TerminalSession.cs:941-956,1854-1865` 反射 `_channel` | 私有依赖；未来升级风险；失败静默 | SSH.NET 2026.0.1 | `ShellStream.cs:26,296-301`；`ChannelSession.cs:242` | 公开 `ChangeWindowSize()` 完全等价 | **可直接替换**，成本低 | 局部整改：改公开 API，移除反射与 MethodInfo 缓存，失败记诊断 | NRP-2 | T17 真实 SSH resize 生效 | **已验证源码**（反射目标存在且有公开替代；**尚无证据证明 R006 是 A/B 故障根因**；运行期调用是否成功待 NRP-1B） |
| **R007** | `Connect.cs:845` KeepAlive 30s；读泵依赖 Read 抛异常 | 半开/休眠无应用层检测；状态与实际不一致 | SSH.NET 事件 + 多维健康模型 | `ShellStream.cs:41-51,163-164`；`BaseClient.cs:96-107` | transport/channel 事件 + 活动时序综合判断 | KeepAlive 非远端确认；须多维健康 + 单调时钟 | 局部整改：多维健康指标；半开判定；不得仅凭无输出判失效、不得自动 Shell 探活 | NRP-1/NRP-3 | T02/T03/T05 半开/中断/休眠：界定时内同步 UI | 待验证（需 NRP-1B） |
| **R008** | `TerminalSession.cs:1641-1757` DNS 500ms + Timeout 5/8s | `Connect()` 同步调用不可中断，仅关键节点 ThrowIfStale | SSH.NET Session 超时边界 | `Session.cs:840-952` | 超时边界明确 + 代次废弃 | 无法真正中断同步 Connect，用代次废弃+隔离 | 局部整改：明确超时边界诊断、取消=代次废弃 | NRP-3 | T01/T11 慢连接取消：代次废弃生效、无残留 | 待验证 |
| **R009** | 私钥不支持时主连接回退 OpenSSH，SFTP/SCP 仅记日志 | 回退后 SFTP 面板不可用（已知约束） | —（NexShell 特有设计） | `TerminalSession.cs:831-839,1302-1343` | 无直接参考；属功能边界 | — | 保留并记录为已知限制；非可靠性缺陷 | NRP-4（如有诉求） | 配置特殊私钥验证提示一致 | 已验证（行为差异为设计） |
| **R010** | `TerminalSerialWriter.cs:110-117` Dispose 不等待 worker | dispose 后残留同步写、潜在 ObjectDisposedException 被吞 | Tabby `destroy()` 幂等 + 明确释放 | `session.ts:99-118` | 明确释放协议与幂等 | 底层写不可取消，须明确"dispose=隔离+代次废弃" | 局部整改：统一释放协议、取消/释放顺序、可观测释放状态 | NRP-3 | T16 写阻塞时 dispose：无残留、无未观察异常 | 已验证（风险）/ 待验证（整改） |
| **R011** | `TerminalSession.cs:2070-2071` 不 Join 读线程；`OnClosed` 同步 dispose | 释放完成无判定依据；退出竞态 | Tabby 双 EOF + 幂等 destroy | `shell.ts:59-77,125-137` | 读线程自然收尾 + 状态明确 | 不得在 UI 线程长阻塞 Join | 局部整改：异步释放协议、资源生命周期表落地为状态 | NRP-3 | T16 退出竞态：无未观察异常、状态可判定 | 待验证 |
| **R012** | 日志缺 Session/Epoch 与时序指标；丢弃计数无消费 | 无法定位 A/B 故障 | NexShell 自建（无第三方参考必要） | `Log.cs`；`TerminalOutputBatcher.cs:29` | 最小指标 + 单调时钟 + 快照 | 遵守最小信息原则 | 局部整改（NRP-1）：按任务 3.6 指标集埋点、限流、快照 | NRP-1 | 指标可观测、无敏感数据、可定位 A/B | 已验证（缺口）/ 待验证（实现） |
| **R013** | 辅助功能复用 SshClient 的 ExecAsync 独立通道 | 通道级故障理论可牵连主会话 | Tabby 独立 SFTP session；SSH.NET 独立客户端 | `tabby-ssh/src/session/sftp.ts`；`SshClient.cs` | 正常共享 vs 风险需实测区分 | **不默认改独立连接**（D-NRP-06） | NRP-4 验证：通道失败隔离/熔断（仅在证据支持时） | NRP-4 | T14 多辅助并发 + 通道异常：主终端不受影响 | 待验证（需 NRP-1B） |
| **R014** | `RemoteFileOverwrite.cs:66-184` 原子写回 | —（已解决） | WinSCP 等成熟客户端同原则（未克隆） | 见 NRP-0 RISK_REGISTER | 临时文件+校验+回滚 | — | **Resolved，保留，不重构** | — | T13 传输中断端到端（NRP-4） | 已验证（NRP-0 源码核验） |
| **R015** | `ScpBackend.cs:35,63,102,152` `.GetAwaiter().GetResult()` | 同步桥接可能阻塞 UI/取消不即时 | Tabby 全异步下载 | `sftp.ts`（异步流） | 异步化 | 局部异步化，成本可控 | 局部整改：评估 SCP 后端异步化 | NRP-4 | 慢 SCP 下 UI 响应与取消 | 待验证 |
| **R016（新增）** | `MainWindow.cs:951-967` 切标签未显式 focus；`:1621` 命令框发送后焦点留输入框 | 输入目标可能错误→A 类观感 | Tabby focused$→focus + MultifocusService | `baseTerminalTab.component.ts:307-309`；`multifocus.service.ts` | 显式焦点联动 + 可取消广播路由 | 须 WPF 适配、不无条件强制聚焦 | 局部整改（若复现）：`OnTabSelectionChanged` 显式恢复 + 焦点状态诊断 | NRP-1(埋点)/NRP-3 | T12 多标签切换+命令框发送后输入落点 | 待验证（Suspected，需 GUI 基线） |

## 3. 找不到可靠参考实现 / 不适用项

- **R009**（私钥回退后 SFTP 不可用）：属 NexShell 特定认证约束，无通用成熟参考；按"已知限制"处理，非缺陷整改。
- **R012**（诊断指标）：属项目自建能力，无第三方源码可直接对照；依据任务要求与最小信息原则自行设计。
- **R008**（同步 Connect 取消）：SSH.NET 官方无公开"可取消 Connect"，参考为超时边界+代次废弃（非直接等价实现），已如实标注"无法真正中断"。

## 4. 差异根因归纳

1. **缺少消费确认闭环**：NexShell 的 C#→JS 输出是单向 `PostWebMessage`，没有 xterm.js/Tabby 的回调 ACK → 导致 R004（静默丢弃）与无法感知渲染积压。
2. **以单状态 `Connected` 代表全局可用**：成熟实践用多维健康 + 事件源；NexShell 的失联依赖读泵异常/主动写失败 → R005/R007。
3. **语义层级混淆**："入队/写入/远端执行"未分级 → R003；"已入队即清空历史"掩盖失败。
4. **私有 API 依赖**：R006 是历史版本遗留，当前已有公开替代，属低成本清理。
5. **焦点依赖隐式行为**：R016 缺少 Tabby 式显式 focused→focus 联动。
6. **底层 I/O 不可取消**：SSH.NET 的固有限制（R002/R008/R010），整改必须是"隔离+代次+明确状态"，不得形式化异步。

---

## 5. 第二轮修订：证据边界与措辞修正（2026-12-17）

> 本节修正第 2 节表格中的简化表述；表格中的原始记录保留作为历史证据，若与本节冲突，**以本节为准**。所有修正均不改变风险等级与未关闭统计。

| 风险 | 原表述问题 | 修订后的准确表述 | 证据等级 |
| --- | --- | --- | --- |
| R001 | 把 Tabby Promise 链当作"有界"依据 | Promise 链只保证写入顺序；NexShell 单 worker FIFO 同样只保证顺序。队列无界为 Code-Confirmed，有界整改属 NRP-2 | 已核查源码 |
| R002 | "取消=隔离"未区分层次 | 逻辑取消（代次失效 / token）≠ I/O 终止；阻塞 `Channel.SendData` 无公开取消；关闭资源可间接解除但时延待测 | 已核查源码 / 待验证 |
| R004 | 未说明上游是否继续接收 | 暂停应用层 Read 时 SSH.NET `_readBuffer` 继续增长，WINDOW_ADJUST 在协议收包时发出，**不形成端到端背压**；ACK 方向保留但须先验证上游 | 已核查源码 / NRP-1B 待验证 |
| R005 | 只提单控件崩溃 | 共享 `_sharedEnv` 下 browser process 故障影响**所有标签**；Reload 不等于终端状态同步；无法证明同步须标记失同步 | 官方契约 + 源码事实 |
| R006 | 写成"明确非 A/B 故障源" | 反射目标与方法签名在当前版本已确认存在且有公开替代；**尚无证据证明 R006 是 A/B 故障根因**；反射目标存在不代表运行期调用必然成功 | 已核查源码 |
| R008 | 隐含"Connect 完全无 token" | `ConnectAsync(CancellationToken)` 存在但仅部分可取消；NexShell 当前走同步 `Connect()`；取消边界须实测 | 已核查源码 |
| R009 | 只说已知限制 | 维持 OpenSSH 回退后 SFTP 不可用的已知限制；本轮不改业务行为，后续须向用户明确展示原因 | 源码事实 |
| R010/R011 | 把 Dispose/字段置 null 当释放完成 | 必须区分 Quarantined 与 Released；无后台任务与资源已释放的验证依据不得标记 Released；不得在 UI 线程长阻塞 Join/Dispose | 源码事实 / 契约 |
| R016 | 仍为 Suspected，保持 | 先由 NRP-1 焦点/路由诊断与 NRP-1B GUI 基线确定，不因形成设计方案而关闭或升级 | Suspected，未复现 |

Tabby FlowControl 的边界见 `NRP_00R_ENGINEERING_PRACTICES.md` 7.3：**不得**将其描述为已在成熟项目中验证的端到端 SSH 背压实现。本地 xterm.js 版本已确认（见 `NRP_00R_REFERENCE_INDEX.md` 7.3），不再作为未验证事项。
