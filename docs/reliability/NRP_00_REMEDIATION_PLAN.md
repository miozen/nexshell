# NRP 整改路线（NRP-1 至 NRP-7）

> 本文件基于 NRP-0 审计与 NRP-0R 工程实践对照的真实证据制定。**NRP-0R 修订（2026-12-17）**：正式路线插入 NRP-0R（已完成）与 NRP-1B，阶段顺序已由用户通过 D-NRP-01~10 确认。**NRP-1 修订（2026-12-17）**：仅按授权实现轻量诊断，不自动进入 NRP-1B 或任何核心整改。**NRP-1B 修订（2026-12-17）**：D-NRP-20～25 已确认；NRP-0R 审阅通过、NRP-1 有条件通过并授权进入 NRP-1B；本轮因 `wsl.exe` 安全黑名单与无桌面控制而环境受限，可复跑脚本与文档已交付、基线未采集，详见 `NRP_1B_EXECUTION_REPORT.md`。

## 正式路线（NRP-0R 修订后）

| 阶段 | 主题 | 状态 |
| --- | --- | --- |
| NRP-0 | 现有架构与可靠性审计 | 有条件通过（D-NRP-01），文档已修订 |
| **NRP-0R** | 成熟开源项目工程实践对照审查 | **审阅通过 / 阶段结束**（D-NRP-21） |
| NRP-1 | 基础诊断体系建设 | **有条件通过**（D-NRP-22），运行验收纳入 NRP-1B 首关口 |
| **NRP-1B** | 隔离 SSH 测试环境及整改前故障基线 | **进行中 / Environment-Limited**（D-NRP-23 授权；WSL 黑名单+无桌面控制，基线未采集） |
| NRP-2 | 终端输入输出可靠性整改 | **本轮代码整改完成 / 自动化通过**（D-NRP-26；R001/R002/R003/R004/R006 已改，133/133 测试 + Release 构建 0/0；ACK 暂缓、阶段未整体关闭，待实机/NRP-6/NRP-7） |
| NRP-3 | 连接与生命周期可靠性整改 | **可判定释放子集完成 / 自动化通过**（D-NRP-27；R010/R011，137/137 测试 + 构建 0/0；底层 I/O 终止/连接取消/WebView2 恢复/焦点暂缓待 NRP-1B 实测） |
| NRP-4 | 辅助功能及 SFTP 验证与必要整改 | 必须验证，是否重构按证据决定（D-NRP-06） |
| NRP-5 | 故障注入、压力及完整回归测试 | 未执行 |
| NRP-6 | Codex 独立交叉审查 | 保留（D-NRP-09），不得以自审替代 |
| NRP-7 | 稳定版验收与发布 | 未执行；通过前不得发布 0.2.2（D-NRP-08） |

## 总原则

- **证据驱动、成熟实践优先**：核心底座整改优先参考 NRP-0R 核实的成熟实现（xterm.js FlowControl、Tabby 会话/写入串行化、SSH.NET 公开 API、WebView2 ProcessFailed 契约）。
- 先诊断、后基线、再整治、以故障注入验证闭环：**NRP-1 → NRP-1B → NRP-2/3 → NRP-4 → NRP-5 → NRP-6 → NRP-7**。
- **NRP-1B 必须在核心整改（NRP-2/3）之前建立可重复的整改前故障基线**。
- **NRP-2 与 NRP-3 共享明确的取消、资源释放及会话隔离契约**（由 NRP-0R DESIGN_RECOMMENDATIONS 定义）。
- 局部整改优先，避免无依据的整体重写；不替换技术栈作为默认方案（D-NRP-02）。
- 每个阶段遵守 AGENTS.md 的分层构建与验收规范，更新台账/计划/HANDOFF 后提交推送 `dev`。
- 不在任何阶段把 Environment-Limited / 未执行项标记为通过；NRP-7 前不发布（D-NRP-08）。

---

## NRP-0R：成熟工程实践对照审查（已完成）

- **阶段目标**：建立可追溯到成熟项目真实实现的技术依据，修订 NRP-0 结论，明确职责边界与技术限制。
- **已完成范围**：核查 SSH.NET `eaa52db`（tag 2026.0.1）、xterm.js `196f7bc`、Tabby `4f0654d` 源码；查阅 xterm.js Flow Control 官方文档与 WebView2 ProcessFailed API 契约；完成职责边界 A/B/C 方案比较、风险-成熟实践映射。
- **关键结论**（详见 `NRP_00R_*` 五份文档）：
  - R006 反射 resize 有公开替代 `ShellStream.ChangeWindowSize()`，整改成本低；**尚无证据证明是 A/B 故障根因**，运行期调用仍待验证。
  - SSH.NET 2026.0.1 无公开 API 可真正取消底层 ShellStream I/O（`Read` 为无超时 `Monitor.Wait`、`WriteAsync` 依赖基类同步 Flush），须设计层隔离而非形式异步封装。
  - xterm.js `write(data, callback)` 提供解析完成确认，官方 50MB 水位**抛错而非静默丢弃**；本地 bundle 已确认是 6.0.0。Tabby FlowControl（128KB 阈值 + 高低水位 + 回调 ACK）可借鉴**机制**，但该版本只节流前端渲染、未传播到 SSH 后端，不得作为端到端背压已验证的证据。
  - WebView2 `ProcessFailed` 区分可恢复（RenderProcessExited→Reload）与不可恢复（BrowserProcessExited→重建）。
  - TerminalSession 推荐方案 B（保留为会话协调者 + 完善现有组件 + 必要局部职责提取）。
- **不在范围内**：任何生产代码整改（严格禁止）。
- **交付**：`NRP_00R_REFERENCE_INDEX.md`、`NRP_00R_ENGINEERING_PRACTICES.md`、`NRP_00R_GAP_ANALYSIS.md`、`NRP_00R_DESIGN_RECOMMENDATIONS.md`、`NRP_00R_REVIEW_REPORT.md`。
- **退出条件**：用户审阅通过（当前即待审阅）。

### NRP-0R 补充修订要点（2026-12-17 第二轮）

- 用户确认 D-NRP-11～19：有条件通过 NRP-0R、采用方案 B、ACK 方向（先验证上游背压）、输入六状态、取消/释放四层次与五状态、WebView2 五层恢复、Windows+WSL 测试环境决策、R016 先诊断、测试矩阵新增 T19～T27。
- 补充证据修正：`ConnectAsync(CancellationToken)` 存在但部分可取消；WINDOW_ADJUST 在协议收包时发出，暂停应用层 Read 不形成端到端背压；本地 xterm.js 为 6.0.0 且 callback API 可用；Tabby FlowControl 不传播到 SSH 后端；WebView2 browser process 故障影响同一 environment 的所有标签，SDK ≠ Runtime。
- 关键契约按 `NRP_00R_DESIGN_RECOMMENDATIONS.md` 第 2 节重写；本轮不实施 ACK、有界队列、连接状态机或自动恢复。

---

## NRP-1：基础诊断体系

- **阶段目标**：让 A/B 类故障「可感知、可定位」，把候选原因从「不能排除」收敛为可验证状态。
- **对应风险**：R012（P1，核心）、R003（写入结果）、R005（WebView2 健康）、R007（半开检测）、R013（后台任务计数）。
- **整改范围**：按 Session ID + Connection Epoch 关联的最小诊断指标；结构化日志字段；WriteInput/写完成/桥消息健康的可观测埋点（仅记录指标，不改行为语义）。
- **最小指标集**（NRP-0R 按任务 3.6 扩充；遵守最小信息原则，**禁止**记录命令正文、终端输出正文、密码、私钥、令牌、剪贴板）：Session ID、Session Epoch、**Page Epoch**（WebView2 页面实例）、各健康维度状态（SSH Transport / SSH Channel-PTY / 输入写入链路 / 输出读取链路 / WebView2 Bridge / xterm.js Renderer / Session Lifecycle）、输入来源及**焦点状态**、最近输入事件时间、输入队列**长度与字节数**、写入开始/结束/失败状态、输出读取与缓冲状态、Bridge 消息**发送与消费确认**、生命周期状态变化、取消/超时/资源释放结果、**单调时钟时间及事件序列**。
- **诊断实现约束**：轻量化、支持**限流与容量限制**、支持**手动诊断快照**；禁止每次按键都执行磁盘日志写入；禁止无限增长的诊断缓冲区。使用单调时钟（如 `Stopwatch.GetTimestamp`）而非墙上时间做事件序列。
- **不在范围内**：修复任何输入/输出行为；命令正文记录；性能压测。
- **前置依赖**：NRP-0R 补充修订与内部检查关口通过（D-NRP-11/19）。
- **技术方案**：在 TerminalSession/TerminalSerialWriter/TerminalOutputBatcher 等现有组件暴露轻量计数器与单调时钟时间戳，经现有日志/诊断快照按 Session/Epoch 输出；不引入第三方 APM。**本轮不实现 ACK 协议**——xterm.js `write` callback 与 Tabby FlowControl 仅作为后续 NRP-2 设计参考；WebView2 仅订阅 `ProcessFailed` 做观测，参考官方契约但不自动恢复。
- **局部重构**：否，仅埋点与小型诊断组件。
- **验收标准**：关键指标可由诊断快照/日志观测；日志经检查不含敏感数据；能据指标区分 A/B 故障的输入侧/输出侧、本地/远端；诊断有界且不因高频输入退化。
- **回归测试**：新增诊断单元测试并执行受影响范围测试；实际通过/失败/耗时见 `NRP_01_EXECUTION_REPORT.md`，历史 116/116 不作为本轮结果。本轮实跑 125/125 通过。
- **实施结果**：轻量诊断已实现，详细事件默认关闭；未实施 ACK/有界队列/自动恢复/焦点行为变化。A/B 故障未复现，退出条件仅部分满足：已具备定位所需信息，但仍需 NRP-1B 与用户现场复现验证。
- **退出条件**：A/B 故障具备定位所需信息并在现场复现时可按指南采集快照；不表示故障已解决。

## NRP-1B：隔离 SSH 测试环境及整改前故障基线（新增）

- **阶段目标**：在核心整改前建立**可重复、可对照的故障基线**，消除 NRP-0 遗留的 Environment-Limited 阻塞。
- **对应风险**：为 R001–R016 全部整改提供整改前对照；重点支撑 R005/R006/R007/R008/R013/R016 的 Suspected/受限项收敛。
- **整改范围**：搭建 Windows + WSL Ubuntu 隔离 sshd（**不使用生产服务器**）；建立测试脚本与故障注入方法；采集整改前的行为基线（连接/断开循环、输入往返、焦点切换、大量输出、WebView2 进程故障、半开连接的当前表现）。
- **不在范围内**：任何业务代码整改；生产服务器测试；完整压力验收（属 NRP-5）。
- **前置依赖**：NRP-1 诊断指标（用于基线可观测）与 D-NRP-07 环境补齐授权。
- **技术方案**：本机 WSL `sshd` 独立端口 + 隔离测试账户；故障注入 gate（写入阻塞队列洪峰）、网络中断/半开（防火墙规则）、WebView2 渲染进程终止；统一用 NRP-1 指标记录基线。
- **局部重构**：否。
- **验收标准**：隔离环境可重复启动/销毁；每个目标场景有整改前的量化记录；基线脚本可一键复跑。
- **回归测试**：基线脚本本身的可重复性验证。
- **退出条件**：具备与 NRP-5 可对照的整改前基线；环境限制项从 Environment-Limited 转为已验证或明确记录仍受限。

## NRP-2：SSH 与终端管线整治

- **阶段目标**：消除输入/输出管线的 4 项 P1 缺陷。
- **对应风险**：R001（无界队列）、R002（同步写阻塞/resize）、R003（入队即成功）、R004（输出丢弃）、R006（反射 resize）。
- **整改范围**：有界输入队列 + 明确溢出反馈；写入超时/隔离；resize 与输入解耦；输入状态语义（Pending/Writing/Written/Failed/Unknown/Cancelled 候选，见 GAP_ANALYSIS）；输出端到端流控（不静默丢块）；改用公开 resize API。
- **不在范围内**：会话生命周期竞态（NRP-3）；SFTP（NRP-4）；诊断体系重构（已在 NRP-1）。
- **前置依赖**：NRP-1 指标 + NRP-1B 整改前基线；与 NRP-3 共享取消/释放/隔离契约。
- **技术方案**（基于 NRP-0R 证据）：
  - 输入：有界队列（数量+字节），溢出明确失败不上报成功、不静默丢弃、不静默截断粘贴；写入串行化参考 Tabby `SSHShellSession.write` 的 Promise 链；**认知底层限制**——SSH.NET `WriteAsync` 依赖基类同步 Flush、无法真正取消，故用代次废弃+队列隔离而非形式异步；resize 参考 xterm.js `flushSyncAttempt` 与独立调度。
  - 输出：以 xterm.js 官方 Flow Control + Tabby `FlowControl` 的**回调 ACK / 水位机制**为蓝本（不照搬其端到端能力——该版本未传播到 SSH 后端），建立 C#→JS→xterm 的**消费确认 ACK**。**前置**：T19 验证 SSH.NET 接收窗口/内部缓冲/真实背压，确定 ACK 与上游映射后才可实施；**禁止丢弃最旧块**；无法保序时明确报告终端失同步。
  - resize：改用 SSH.NET 公开 `ShellStream.ChangeWindowSize()`，移除反射。
- **局部重构**：是——SerialWriter / OutputBatcher 局部重构，TerminalSession 输入/输出方法收拢；**不整体重写**。
- **验收标准**：队列有界；溢出/写失败可感知且不污染命令历史；大量输出下终端状态与远端一致；resize 生效；无历史积压输入在重连后自动写出。
- **回归测试**：T06/T07/T08/T17；本轮实跑 133/133 全绿（原 125 + 新增 8 项 NRP-2 定向测试，见 `NRP_02_EXECUTION_REPORT.md`）。
- **退出条件**：R001–R004 状态更新为 Resolved 或有明确 Environment-Limited 记录。
- **NRP-2 本轮实施结果（2026-12-18，D-NRP-26）**：R001 有界输入队列（4096 条 / 1 MiB，超限明确拒绝）、R002 resize 交错调度（单 worker，不引入并发写）、R003 输入状态语义（Pending/RejectedFull/RejectedClosed）、R004 消除静默丢弃（失同步上报 + 诊断，**ACK 流控暂缓**——D-NRP-13 前置背压验证未完成）、R006 公开 `ChangeWindowSize` 移除反射。Release 构建 0/0、133/133 测试通过。**阶段未整体关闭**：A/B 未复现、无 GUI/实机证据，未标任何项 Resolved；大量输出屏幕一致性、真实 resize 生效、重连无积压写出待实机与 NRP-5/6/7。

## NRP-3：生命周期与并发整治

- **阶段目标**：明确资源生命周期与释放判定，消除释放竞态与半开误报；与 NRP-2 共享取消/释放/隔离契约。
- **对应风险**：R007（半开检测）、R008（连接超时/取消）、R010（writer dispose）、R011（读线程不 Join）、R005（WebView2 ProcessFailed 治理）、R016（焦点/输入路由，若 NRP-1B 复现）。
- **健康模型**（任务 3.5）：以多维度健康状态替代单一 `Connected`——SSH Transport / SSH Channel-PTY / 输入写入链路 / 输出读取链路 / WebView2 Bridge / xterm Renderer / Session Lifecycle；WebView2 故障≠SSH 断开；渲染恢复须建立在会话仍有效的证据上；不得仅凭长时间无输出判失效、不得自动发 Shell 命令探活、不得未经授权自动重发历史命令。
- **底层限制**（NRP-0R）：SSH.NET 2026.0.1 无公开 API 真正取消 ShellStream I/O（`Read` 无超时 `Monitor.Wait`、`WriteAsync` 基类同步 Flush、`Channel.SendData` 远端窗口 0 时 `WaitOnHandle` 受 `ConnectionInfo.Timeout` 约束）；不得用 `Task.WhenAny` 制造表面超时遗留阻塞任务；不得在 UI 线程长阻塞 Join/Dispose；WebView2 恢复按官方 `ProcessFailed` 分级（RenderProcessExited→Reload；BrowserProcessExited→重建）。
- **整改范围**：SerialWriter 可终止/可等待释放；应用层半开检测与状态同步；WebView2 ProcessFailed 订阅与恢复/报错；连接取消中断建连；资源生命周期表落地为可观测状态。
- **不在范围内**：输入/输出语义（NRP-2）；辅助功能并发（NRP-4）。
- **前置依赖**：NRP-1 指标；NRP-2 的可取消写委托。
- **技术方案**：Dispose 协议统一（取消→停止消费→等待）；ProcessFailed 分级处理；心跳/最近活动时间判定半开；保留 `_sessionLifecycleGate` 串行化。
- **局部重构**：是——释放路径局部重构，涉及 TerminalSession 与 Terminal.* 协作类。
- **验收标准**：dispose 后无残留写/未观察异常；WebView2 异常可检测并反映状态；半开在界定时间内同步 UI。
- **回归测试**：本轮实跑 137/137 全绿（原 133 + 新增 4 项 `Nrp3LifecycleTests`，见 `NRP_03_EXECUTION_REPORT.md`）；T02/T03/T04/T05/T09/T10/T11/T16 实机项待 NRP-5。
- **退出条件**：R007/R010/R011 收敛；释放完成有判定依据。
- **NRP-3 本轮实施结果（2026-12-18，D-NRP-27）**：仅做可判定释放子集——`TerminalSerialWriter` 暴露 worker 退出状态、修复 Dispose 与 CTS/Semaphore 竞争、非阻塞 Dispose；`TerminalSession.ObserveWriterRelease` 后台观测退出并记诊断，未收敛保持 Quarantined 不虚报 Released。R007/R008（底层 I/O 终止/连接取消）、R005（WebView2 恢复）、R016（焦点）因须 NRP-1B 实测而暂缓。阶段未整体关闭，不标 Resolved。

## NRP-4：SFTP 与辅助模块整治

- **阶段目标**：在保留已核验安全整改的前提下，补齐真实场景与辅助隔离。
- **对应风险**：R013（辅助共享 SshClient）、R015（SCP 同步桥接）、R014（维持 Resolved 状态，补真实场景测试）、R009（回退与 SFTP 边界，如有实际诉求）。
- **整改范围**：辅助通道失败隔离/熔断评估；SCP 后端异步化评估；SFTP 原子写回的真实中断/取消端到端测试；高频监控频率评估。
- **不在范围内**：重做 W2/R1 整改（已核验生效）；默认改为独立 SSH 连接（未被证据支持）。
- **前置依赖**：NRP-1 活跃后台任务指标；NRP-3 生命周期稳定。
- **技术方案**：以证据决定是否需要通道级隔离；优先测试验证，再决定是否改共享模型。
- **局部重构**：条件性——仅在验证出实际拖垮主会话证据时做局部调整。
- **验收标准**：辅助功能异常不影响主终端；SCP 操作不阻塞 UI；文件写回真实中断下无损坏。
- **回归测试**：T13/T14；现有 SFTP 相关测试全绿。
- **退出条件**：R013 从 Suspected 收敛；R014 维持 Resolved。

## NRP-5：故障注入与压力测试

- **阶段目标**：在隔离环境对 A/B 故障树逐分支验证，把「不能排除」收敛。
- **对应风险**：全部 Suspected/Environment-Limited 项（R005/R006/R007/R008/R013 等）。
- **整改范围**：搭建不涉及真实用户数据的隔离测试环境；实现 T02–T09 与 T19–T27 故障注入脚本；按 TEST_MATRIX 基线建议执行受控测试。
- **不在范围内**：连接真实生产服务器；使用真实凭据；大规模无目的压力。
- **前置依赖**：NRP-1 诊断指标；用户可提供的隔离 sshd/WSL 环境（当前 Environment-Limited，需用户决策是否补齐）。
- **技术方案**：优先本机回环 sshd（若可安装）/WSL；故障注入 gate + 网络命名空间/防火墙模拟半开。
- **局部重构**：否。
- **验收标准**：A/B 故障树每个分支有「已确认/已排除」结论；每类 ≥20 次受控尝试建立复现率。
- **退出条件**：RISK_REGISTER 证据状态更新，Suspected 项收敛。

## NRP-6：独立交叉审查

- **阶段目标**：由未参与前述整改的视角复核风险关闭情况与新增回归。
- **范围**：复核 R001–R015 关闭证据；检查是否引入新风险（尤其 NRP-2/3 的局部重构）；核对诊断指标最小信息原则。
- **验收标准**：无未关闭 P1；无新增 P0/P1；诊断无敏感数据泄漏。
- **退出条件**：交叉审查报告签署结论。

## NRP-7：稳定版验收

- **阶段目标**：按稳定版门禁验收（72h/10 会话/500 次连接/10000 输入/1000 次切换/100 次故障注入/7 天实际使用）。
- **前置依赖**：NRP-1–6 完成；`dev → main` 需用户明确批准（D-007）。
- **不在本轮范围**：本阶段的实际执行需另行授权。
- **退出条件**：满足 TEST_MATRIX 第 6 节门禁且无 Environment-Limited 未说明项。

---

## 组件架构决策建议

| 组件 | 建议 | 理由 |
| --- | --- | --- |
| .NET 10 / WPF | **保留现有实现** | LTS 基线（D-017），无证据表明框架层导致 A/B 故障 |
| WebView2 | **保留技术组件，调整使用方式** | 初始化握手已具备；缺运行期 ProcessFailed 健康处理（R005），属使用方式问题非组件替换 |
| xterm.js | **保留现有实现** | 本地回显非必须（远端 PTY 回显为设计）；无组件级故障证据 |
| SSH.NET 2026.0.1 | **保留技术组件，调整使用方式** | 反射 `_channel` 属使用方式风险（R006）；无证据支持替换库 |
| OpenSSH 回退 | **保留现有实现** | 回退安全（不关 HostKey/不静默直连），符合 D-005 |
| TerminalSession | **职责拆分（局部）** | 8 类职责过度集中，但已抽 4 协作类；不做整体重写 |
| 输入输出队列 | **局部重构** | R001–R004 需结构性调整，限于 SerialWriter/OutputBatcher |
| 会话生命周期管理 | **保留 + 局部整改** | ConnectionLifecycle 设计合理；补 dispose/半开/WebView2 健康 |
| SFTP 及文件传输 | **保留现有实现** | 历史整改核验生效（R014），仅补测试与隔离验证 |
| 辅助功能调度 | **保留 + 证据驱动调整** | 共享为正常设计；不默认改独立连接（R013） |
| 日志及诊断 | **局部整改** | 建立最小指标集（R012），不引入重型 APM |

### 若涉及替换/大规模重构的约束说明

本审计**不建议**替换任何技术组件或进行整体重写，因此不触发「替换论证」条款。所有建议均为「保留组件 + 调整使用方式」或「局部整改/职责拆分」。NRP-2/NRP-3 的局部重构范围限于 `Terminal.*` 协作类与 `TerminalSession` 的输入/输出/释放方法，不涉及 UI 框架、SSH 库、终端渲染库的替换。若后续阶段在证据驱动下提出替换方案，须另行提供：现有方案无法解决问题的证据、替代方案优势、迁移成本、回归风险、长期维护成本、Windows 平台影响、功能与数据兼容性影响。

---

## 风险归属速查

| 阶段 | 风险编号 |
| --- | --- |
| NRP-1 | R012（核心）、R003/R005/R007/R013 的诊断部分 |
| NRP-2 | R001, R002, R003, R004, R006 |
| NRP-3 | R005, R007, R008, R010, R011 |
| NRP-4 | R009, R013, R015, R014（维持） |
| NRP-5 | 全部 Suspected / Environment-Limited 项 |
| NRP-6 | 全部风险关闭复核 |
| NRP-7 | 稳定版门禁 |
