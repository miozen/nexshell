# NRP-0R 成熟工程实践对照审查报告（本轮总报告）

状态：**NRP-0R — Supplementary Revision Completed / Pending User Review**（首轮审查结论保留，第二轮补充修订见第 I 节）
基线：`dev` / HEAD `0c62b87cc68b8c17d9ef423dc5a61c02b81f2312`（与 NRP-0 基线一致，未变化）

## A. 执行摘要

- **当前分支及 Commit**：`dev` @ `0c62b87`（2026-12-17）。工作区保留 NRP-0/0R 的未提交文档改动，无生产代码改动。
- **本轮执行范围**：NRP-0 审计结论修订（决策落实、风险统计修订、新增 R016、输入/输出/生命周期/诊断要求修订）+ NRP-0R 成熟工程实践对照审查（SSH.NET、xterm.js、Tabby 源码与官方文档）。
- **已完成事项**：D-NRP-01~10 落实；NRP-0 风险与故障分析文档修订；三个第一优先级项目的固定版本源码核查；xterm.js Flow Control 与 WebView2 ProcessFailed 官方契约查阅；A/B/C 方案比较与推荐；风险—成熟实践逐项映射；整改路线与测试矩阵修订；五份 NRP-00R 文档 + 权威文档同步。
- **未完成事项**：不实施任何业务整改；不搭建实际隔离 SSH 环境（NRP-1B）；不执行压力测试、GUI 复现、故障注入（NRP-1B/NRP-5）；A/B 故障未复现、根因未确认。
- **执行边界**：未改业务代码/测试代码/依赖/版本号，未 commit/push，未进入 NRP-1（详见 H 节）。

## B. NRP-0 修订结果

### 已落实决策
D-NRP-01（有条件通过 NRP-0 并修订文档）、D-NRP-02（保留技术栈不整体重写）、D-NRP-03（批准 NRP-1）、D-NRP-04（增加 NRP-1B）、D-NRP-05（批准 NRP-2/3 局部重构方向，分阶段确认）、D-NRP-06（NRP-4 按证据决定）、D-NRP-07（补齐隔离 SSH 环境）、D-NRP-08（暂缓 0.2.2）、D-NRP-09（保留独立交叉审查与发布门禁）、D-NRP-10（增加 NRP-0R）——全部写入 `DECISIONS.md`。

### 风险统计变化
| 口径 | NRP-0 原表 | NRP-0R 修订后 |
| --- | --- | --- |
| P1 未关闭 | 7 | 7（不变） |
| P2 未关闭 | 表写 8（说明注明+R014 不计，实际 7） | **8**（原 7 项 + 新增 R016） |
| Resolved | 1（R014） | 1（R014，不变） |
| 未关闭合计 | 14 | **15** |
| Code-Confirmed | 12 | 12（不变） |
| Suspected | 2 | **3**（新增 R016） |
| Reproduced | 0 | 0 |

> 原表 P2 数字表述歧义已澄清：用户复核基线 P1=7/P2=7/Resolved=1/合计=14 与实际一致；新增 R016 后 P2=8、合计=15。

### 证据等级变化
- **R006**：由"Code-Confirmed（字段有效性 Environment-Limited）"升级为"Code-Confirmed 且反射目标在当前版本已核实存在、有公开 API 替代"；**尚无证据证明 R006 是 A/B 故障根因**，运行期调用是否成功仍待验证（第二轮修订，见第 I 节）。
- 新增证据类型：SSH.NET/xterm.js/Tabby 的**已核查源码**与 xterm.js/WebView2 的**官方契约/文档**；工程推断与未验证事项单独标注，不冒充源码事实。

### 新增/关闭风险
- **新增**：R016（终端焦点、输入路由及标签切换输入目标错误，P2/Suspected）。
- **关闭**：无新关闭项；R014 维持 Resolved；R006 的 Environment-Limited 子项关闭（非风险关闭，是证据升级）。

## C. 参考项目研究结果

| 项目 | 版本 / Commit | 核查关键源码 | 发现的成熟实践 | 可借鉴程度 | 未能验证 |
| --- | --- | --- | --- | --- | --- |
| SSH.NET | `2026.0.1` / `eaa52db` | `ShellStream.cs`（L26/296/793-796/895-931/41-51）、`Channel.cs`（L789-815）、`ChannelSession.cs`（L242）、`Session.cs` | 公开 `ChangeWindowSize()`；Read 无超时 Monitor.Wait；WriteAsync 依赖基类同步 Flush；Channel 远端窗口 0 时 WaitOnHandle（受 Timeout 约束）；连接/通道事件 | 高（直接替换反射；认知 I/O 不可取消限制） | 真实 SSH 互操作、cancel 实测（NRP-1B） |
| xterm.js | `6.0.0` / `196f7bc` | `WriteBuffer.ts`（L11-33/73-119/170-200/237+）、`CoreTerminal.ts`（L162-197）、`Terminal.ts`（L224）、`typings/xterm.d.ts`（L1381） | `write(data, callback)` 消费确认；50MB 水位抛错而非静默丢；resize 前 flushSyncAttempt；分批写入 12ms | 高（流控蓝本，需适配 WebView2 消息桥） | 本地 bundle 与上游源码逐字对应；端到端吞吐（NRP-1B/2） |
| Tabby | `1.0.0-alpha.1` / `4f0654d` | `session/shell.ts`（L59-119/125-137）、`frontends/xtermFrontend.ts`（L50-89）、`api/baseTerminalTab.component.ts`（L307-309/174/448）、`services/multifocus.service.ts`、`session.ts`（L99-118） | 写入 Promise 链串行；FlowControl（128KB+高低水位+回调 ACK）；双 EOF/close 订阅；destroy 幂等；focused$→focus；显式多焦点路由 | 中-高（机制借鉴，架构不照搬） | 迁移成本与 WPF 适配实测 |
| xterm.js 官方文档 | Flow Control Guide（在线，2026-12-17） | `write` callback、watermark、WebSocket 自定义 ACK 模式、HIGH≤500K | 跨层 ACK 流控标准模式 | 高（R004 设计依据） | 无固定 commit |
| WebView2 官方文档 | ProcessFailedKind（在线，2026-12-17） | 各 ProcessFailedKind 枚举与恢复建议 | Render→Reload / Browser→重建分级 | 高（直接采用） | NexShell runtime 实际触发（NRP-1B） |

第二优先级项目（PuTTY/Windows Terminal/WinSCP）**未克隆**，理由见 `NRP_00R_REFERENCE_INDEX.md` 第 1 节——第一优先级证据充分，避免无差别扩张。

## D. 核心架构建议

- **TerminalSession 是否需要拆分**：不建议整体拆分或重写。采用**方案 B**——保留为会话协调者，完善现有四个协作类，仅做必要局部职责提取（输出流控器、连接健康状态聚合器、读泵公共解码逻辑；详见 DESIGN_RECOMMENDATIONS 1.3）。
- **最小必要拆分范围**：限于 `Terminal/` 协作类能力增强与 `TerminalSession` 输入/输出/健康方法，不引入 MVVM/消息总线/框架替换。
- **保留组件**：.NET/WPF、WebView2、xterm.js、SSH.NET、OpenSSH 回退全部保留（D-NRP-02）。
- **可参考机制**：xterm.js write callback + WebView2 自定义 ACK 的端到端流控（R004）；Tabby FlowControl 水位与写入串行化（R001/R004）；Tabby 双 EOF + 幂等 destroy（R010/R011）；Tabby focused→focus（R016）；官方 ProcessFailed 分级（R005）；SSH.NET 公开 ChangeWindowSize（R006）。
- **不能直接移植**：node-pty `pause/resume`（NexShell 无该 API，改 WebView2 ACK）；Tabby Angular/Promise 架构（不照搬）；xterm.js `writeSync`（官方标注不可靠）。
- **需进一步验证的底层限制**：SSH.NET 2026.0.1 的 ShellStream I/O 无法真正取消（Read 无超时、WriteAsync 基类同步 Flush、Channel 窗口 WaitOnHandle），必须在 NRP-1B 用真实 SSH 验证其表现，整改只能用隔离/代次/明确状态语义，不得形式化异步。

## E. 风险与整改映射（汇总）

15 项未关闭风险均已在 `NRP_00R_GAP_ANALYSIS.md` 第 2 节逐项建立映射（当前实现/问题/参考项目/版本/源码依据/成熟实践/适配分析/建议/阶段/验证方法/证据等级）。要点：

| 阶段 | 风险 | 核心整改方向 |
| --- | --- | --- |
| NRP-1 | R012（+R003/R005/R007/R013/R016 埋点） | 最小诊断指标、单调时钟、Page Epoch、快照、限流 |
| NRP-1B | 全部风险的整改前基线；R016/R005/R007 收敛 | Windows+WSL sshd 隔离环境 + 故障注入基线 |
| NRP-2 | R001/R002/R003/R004/R006 | 有界队列+状态语义；端到端 ACK 流控（不静默丢）；公开 resize API |
| NRP-3 | R005/R007/R008/R010/R011/R016(若复现) | 多维健康；幂等释放；ProcessFailed 分级；显式焦点联动 |
| NRP-4 | R009/R013/R015（R014 维持） | 辅助通道验证/隔离；SCP 异步化；不预设独立连接 |
| NRP-5 | 全部 Suspected/受限项 | 故障注入/压力/回归矩阵 |
| NRP-6 | 全部关闭复核 | Codex 独立审查，不得自审替代 |
| NRP-7 | 稳定版门禁 | 72h/10 会话/500 连接/10000 输入/1000 切换/100 注入/7 天使用 |

找不到可靠参考的项（R009/R012/R008 的取消部分）已在 GAP_ANALYSIS 第 3 节如实标注，未强行映射。

## F. 文档变更清单

**新增（5 份 NRP-00R）**：
- `NRP_00R_REFERENCE_INDEX.md`：参考项目/版本/Commit/源码路径/官方文档/许可证/证据等级/未验证事项。
- `NRP_00R_ENGINEERING_PRACTICES.md`：输入输出、连接生命周期、流控背压、资源释放、焦点、SFTP 实践与技术栈适配限制。
- `NRP_00R_GAP_ANALYSIS.md`：合理部分、15 项风险逐项映射、无参考项、差异根因。
- `NRP_00R_DESIGN_RECOMMENDATIONS.md`：A/B/C 方案比较（推荐 B）、局部提取范围、取消/释放/隔离/流控/健康契约、组件决策。
- `NRP_00R_REVIEW_REPORT.md`：本总报告。

**修改（权威/NRP-0 文档）**：
- `DECISIONS.md`：新增 D-NRP-01~10 十项决策。
- `CURRENT_PLAN.md`：NRP 状态更新为 NRP-0R 完成、NRP-1 已批准未执行、修订统计与新证据。
- `HANDOFF.md`：NRP 状态、Exact Next Action 更新。
- `NRP_00_RISK_REGISTER.md`：新增 R016；修正统计口径；R006 证据升级；修订说明。
- `NRP_00_TERMINAL_FAILURE_ANALYSIS.md`：R016 焦点候选与 Tabby 对照；强化"未确认根因"；底层 I/O 限制。
- `NRP_00_REMEDIATION_PLAN.md`：正式路线插入 NRP-0R/NRP-1B；NRP-1 指标扩充；NRP-2/3 技术方案按新证据更新。
- `NRP_00_TEST_MATRIX.md`：T12→R016、T17 更新、新增 T18；历史结果口径声明；测试环境/字段模板/重点验收项。
- `.workbuddy-ai/memory/2026-12-17.md`：追加工作日志。

历史审计证据均保留，未覆盖、未删除；修订原因与新证据在上述文档中记录。

## G. 原待确认决策已落实

用户已确认 D-NRP-11～D-NRP-19（2026-12-17），原第 G 节的推荐项不再待确认：

| 原问题 | 已确认决策 | 后续约束 |
| --- | --- | --- |
| TerminalSession 是否大范围拆分 | **方案 B**（D-NRP-12） | 保留会话协调者，仅按必要性局部提取；不以行数/类数/模式数衡量架构质量 |
| 端到端 ACK 流控（R004） | **采用方向**（D-NRP-13） | 先验证 SSH.NET 窗口/内部缓冲/真实背压，再定 ACK 与水位；本轮不实现 |
| 输入状态语义（R003） | **六状态候选**（D-NRP-14） | 允许简化；Unknown 禁止自动重发；本轮仅埋点 |
| NRP-1B 隔离环境 | **Windows + WSL**（D-NRP-17） | 本轮只落实决策与测试计划，不搭建 |
| R016 处置时机 | **先诊断后整改**（D-NRP-18） | 保持 P2 / Suspected；不预设根因、不改焦点行为 |
| NRP-0R 审查结论 | **有条件通过**（D-NRP-11） | 补充修订技术契约与证据表述，不重做全面审计 |

详见 `DECISIONS.md` 与 `NRP_00R_DESIGN_RECOMMENDATIONS.md` 第 4 节。

## H. 执行边界核验

| 核验项 | 结论 | 依据 |
| --- | --- | --- |
| 是否修改业务代码 | **否** | `git diff --name-only HEAD -- 'win/*.cs'` 无输出 |
| 是否修改测试代码 | **否** | 同上，`win/tests/` 无改动 |
| 是否修改依赖 | **否** | `*.csproj/*.props/*.targets` 无改动 |
| 是否修改版本号 | **否** | `NexShell.csproj` 版本仍 `0.2.1`，未改 |
| 是否执行 Git commit | **否** | HEAD 仍 `0c62b87`，无新提交 |
| 是否执行 Git push | **否** | 未执行任何 push |
| 是否提前进入后续阶段 | **否** | 本轮首轮未实施 NRP-1 代码；后续授权批次才实现轻量诊断，未搭建 NRP-1B 环境或进入核心整改 |
| 是否存在未授权操作 | **否** | 参考项目克隆于仓库外临时目录，未复制源码入仓；未连接生产服务器；未读取凭据 |
| Git 状态 | `dev`，HEAD `0c62b87`；变更仅限 `docs/` 文档与工作日志 | `git status --short` |

## 本轮停止状态

- **NRP-0**：审计修订完成，等待复核（有条件通过）。
- **NRP-0R**：工程实践对照审查完成，等待用户审阅。
- **NRP-1**：首轮时尚未执行；在同一用户授权的后续批次中已实现并通过自动化验证，详见 `NRP_01_EXECUTION_REPORT.md`。
- **后续阶段**：NRP-1B 与 NRP-2～7 尚未执行。

**不自动进入 NRP-1B 或任何核心整改**。NRP-1 完成后仍等待用户审阅并明确下达下一阶段执行指令。

---

## I. NRP-0R 补充修订（2026-12-17 第二轮）

用户审阅后确认 D-NRP-11～19，并要求在 NRP-1 实施前修正技术契约与证据表述。本轮补充修订结果：

### I.1 补充核查结论（区分已确认 / 工程推断 / 待验证）

| 核查项 | 结论 | 证据等级 |
| --- | --- | --- |
| SSH.NET I/O 终止 | `ShellStream.Dispose` 会 `PulseAll` 唤醒阻塞 `Read`；关闭 socket 可中断 session socket 读；阻塞 `Channel.SendData` 无公开取消；`Disconnect()` 内含无超时 `WaitOne` | **已核查源码**；真实终止时延 **待验证**（NRP-1B） |
| `ConnectAsync(CancellationToken)` | **存在**于 `BaseClient`/`Session`，但 KEX/ServiceAccepted 走无 token 的 `WaitOnHandle`，认证为同步；属部分可取消。NexShell 当前走同步 `Connect()` | **已核查源码** |
| 接收窗口 / 内部缓冲 | WINDOW_ADJUST 在协议收包时发出，早于应用消费；`ShellStream._readBuffer` 随到达数据增长；暂停 ReadPump 不形成端到端背压 | **已核查源码**；真实吞吐 **待验证** |
| 本地 xterm.js 版本 | 与 npm `@xterm/xterm@6.0.0` 发布文件字节一致（规范化换行后），`write(data, callback)` 可用 | **已确认** |
| Tabby 背压传播 | FlowControl 只节流前端渲染；`output$` 订阅未 await，未传播到 SSH 生产端；Promise 链只是写入串行化 | **已核查源码** |
| WebView2 影响范围 | browser process 失败影响同一 environment 的**所有标签**；renderer 失败只影响该控件；GPU/Utility 进程组级事件可能跨标签重复；SDK ≠ Runtime | **官方契约 / 文档**；实际 Runtime 版本由 NRP-1 快照读取，触发表现 **待验证** |

### I.2 契约与文档变化

- `NRP_00R_DESIGN_RECOMMENDATIONS.md` 第 2 节重写：取消/释放四层次与五状态、ACK 候选字段与语义边界、WebView2 五层恢复、输入六状态、Resize 三机制、八维健康状态。
- `NRP_00_RISK_REGISTER.md` 与 `NRP_00_TERMINAL_FAILURE_ANALYSIS.md`：R006 改为「尚无证据证明是 A/B 故障根因」；R001 区分串行化与有界队列；R002/R008/R010/R011 区分逻辑取消、I/O 终止、资源释放；R004 增加上游背压待验证；R005 增加失同步与多实例影响；R016 保持 Suspected。
- `NRP_00_TEST_MATRIX.md`：新增 T19～T27，修订历史结果口径、T08/T17 等旧章节；稳定版门禁数值保留，最终性能阈值须有 NRP-1B 基线后才能确定。
- `NRP_00R_REFERENCE_INDEX.md` 第 7 节：固定 Commit 永久链接、精确路径/方法、证据等级、已验证/待验证边界；本地 xterm.js 版本核验方法。
- `NRP_00R_ENGINEERING_PRACTICES.md` 第 7 节与 `NRP_00R_GAP_ANALYSIS.md` 第 5 节：修正首轮简化表述。

### I.3 内部检查关口

D-NRP-11～19 已全部写入 `DECISIONS.md`；风险统计未变（未关闭 15 = P1 7 + P2 8，Resolved 1，Code-Confirmed 12 / Suspected 3 / Reproduced 0）；未把成熟项目实践写成 NexShell 实际验证结果；技术方案保持原技术栈与最小必要重构。详细检查结论见 `NRP_01_EXECUTION_REPORT.md`。
