# NRP-0 测试体系与测试矩阵

审计基线：`dev` / `0c62b87`（2026-12-17）。

## 1. 现有测试项目与覆盖

测试工程：`win/tests/NexShell.Tests.csproj`（xUnit，`net10.0`）。按测试文件归类：

| 测试文件 | 层级 | 主要覆盖 |
| --- | --- | --- |
| `TerminalStabilityTests.cs` | 单元 | 输出合批/信号合并、背压丢弃、SerialWriter FIFO+resize 合并+调用方不阻塞、写失败回调、语义高亮性能 |
| `ConnectionLifecycleTests.cs` | 单元 | 代次作废、Invalidate/Dispose、SyncRoot 发布互斥、并发 Invalidate/Publish |
| `R4ReliabilityTests.cs` | 单元 | AsyncTaskObserver 异常上报/取消、远端文件名安全 |
| `SshNetUpgradeTests.cs` | 单元 | SSH.NET 版本 ≥2026.0.1 断言、SCP ShellQuote 安全、ConnectionInfo/代理类型构造 |
| `S1DataSafetyTests.cs` / `LocalTransactionAndTargetTests.cs` / `LocalArchiveIntegrationTests.cs` | 单元/本地集成 | 数据安全、本地事务、备份归档脚本 |
| `SftpEditorAndRefreshTests.cs` / `SftpScpAndTransferTests.cs` / `RemoteScriptsTests.cs` | 单元 | SFTP 编辑器/刷新、SCP 解析、监控脚本 |
| `HostKeyVerificationTests.cs` / `ProxyAndSecurityPolicyTests.cs` / `CredentialMigrationTests.cs` | 单元 | HostKey 校验、代理安全、凭据迁移 |
| `S2UiClosureTests.cs` / `S3FallbackAndMonitorTests.cs` / `QuickCommandStoreTests.cs` | 单元 | UI 闭环、回退策略、快捷命令 |
| `DiagnosticsTests.cs` | 单元 | NRP-1 诊断：事件环、计数器线程安全、脱敏快照、增量聚合 |
| `Nrp2TerminalPipelineTests.cs` | 单元/静态证据 | **NRP-2**：有界队列（条目/字节）、输入状态语义、resize 解耦与公开 API、输出失同步上报 |
| `Nrp3LifecycleTests.cs` | 单元 | **NRP-3**：worker 退出可判定、Dispose 非阻塞、阻塞写后收敛、重复 Dispose 幂等 |
| `Nrp3HalfOpenTests.cs` | 单元 | **NRP-3 补充**：半开判定纯逻辑、网络活动观测、快照 Unknown/Suspected 状态 |

历史记录（HANDOFF/CURRENT_PLAN）：最近一次全量 `dotnet test -c Release` 为 **116/116 通过**（S7 后）；更早记录 115/115、114/114。**这些是历史记录，不作为本轮测试结果。**

### NRP-2 本轮结果（2026-12-18，D-NRP-26）

```
命令：dotnet test win/tests/NexShell.Tests.csproj --configuration Release --nologo
结果：133/133 通过（失败 0，跳过 0，约 726ms）—— 原 125 + 新增 8（Nrp2TerminalPipelineTests）
构建：dotnet build win/NexShell.csproj -c Release -f net10.0-windows -r win-x64 → 0 错误 / 0 警告
```

| 新增测试 | 对应风险 | 覆盖点 |
| --- | --- | --- |
| `R001_InputQueueIsBoundedByItemCountAndRejectsExplicitly` | R001 | 条目上限、拒绝回调、不静默丢弃 |
| `R001_InputQueueIsBoundedByByteBudget_WholeChunkRejected` | R001 | 字节上限、整段拒绝不截断 |
| `R003_EnqueueInputStatusIsPendingAndDoesNotMeanWritten` | R003 | 入队仅 Pending，非已写出 |
| `R002_ResizeIsFlushedBetweenWrites_NotStarvedByLongInputRun` | R002 | 写阻塞期间 resize 不被饿死、输入 FIFO |
| `R004_OutputDropReportsDesyncWithByteCountNotSilent` | R004 | 丢弃携带字节数明确上报 |
| `R004_NoDropWhenWithinBudget_DoesNotReportDesync` | R004 | 预算内不误报失同步 |
| `R006_PublicChangeWindowSizeApiExistsAndReflectionFieldsRemoved` | R006 | 公开 resize API 存在、反射字段移除 |
| `R001_DefaultBoundIsLargeEnoughForNormalPaste` | R001 | 默认上限足够正常粘贴 |

> 上述为纯逻辑/静态证据测试；GUI 实机与真实 SSH 端到端仍 `Not Executed / Pending GUI`，不计入通过。

### NRP-3 本轮结果（2026-12-18，D-NRP-27）

```
命令：dotnet test win/tests/NexShell.Tests.csproj --configuration Release --nologo
结果：137/137 通过（失败 0，跳过 0）—— 原 133 + 新增 4（Nrp3LifecycleTests）
构建：dotnet build win/NexShell.csproj -c Release -f net10.0-windows -r win-x64 → 0 错误 / 0 警告
```

| 新增测试 | 对应风险 | 覆盖点 |
| --- | --- | --- |
| `R010_DisposeLetsWorkerConvergeAndReportsExited` | R010 | worker 退出可判定、释放后收敛 |
| `R010_DisposeDoesNotBlockCaller` | R010/R011 | 写阻塞时 Dispose 立即返回、不虚报释放 |
| `R010_BlockedWriteEventuallyConvergesAfterGateOpens` | R010 | 阻塞期间保持 Quarantined，底层写返回后收敛 |
| `R011_MultipleDisposeIsIdempotent` | R011 | 重复 Dispose 幂等 |

> NRP-3 底层 I/O 终止、连接取消、WebView2 恢复、焦点整改均暂缓（须 NRP-1B 实测）；上述测试不覆盖真实 SSH，实机仍 `Not Executed / Pending GUI`。

### NRP-3 补充：R007 半开可观测判定（2026-12-18）

```
命令：dotnet test win/tests/NexShell.Tests.csproj --configuration Release --nologo
结果：141/141 通过（失败 0，跳过 0）—— 原 137 + 新增 4（Nrp3HalfOpenTests）
构建：dotnet build win/NexShell.csproj -c Release -f net10.0-windows -r win-x64 → 0 错误 / 0 警告
```

> 半开判定为纯逻辑、无副作用（不自动断连/重连/发命令）；真实半开场景 T02/T03/T04/T05/T23 需故障注入 + GUI，`Not Executed / Environment-Limited`，已列明于 `NRP_MANUAL_TEST_PENDING.md`。

### CI flaky 修复：SnapshotReportsUnknownByDefaultAndSuspectedWithThreshold（2026-12-18）

```
背景：GitHub Actions run 50198970737（dev）141 项中 1 项失败：
  Nrp3HalfOpenTests.SnapshotReportsUnknownByDefaultAndSuspectedWithThreshold
  Expected "SuspectedHalfOpen"，Actual "Active"。
根因：测试缺陷（非产品逻辑）。原测试调用 ObserveNetworkActivity() 后立即 CreateSnapshot()，
  依赖两者之间的真实时间流逝使 idle >= 1ms。本地因 JIT/调度偶发 >1ms 通过，CI 更快时 <1ms 失败。
  注释声称"伪造 1e9 tick 差"但代码从未真正注入时间差；上次修复只改了另一测试用例，遗漏此项。
修复：
  - SessionDiagnostics 新增 internal ObserveNetworkActivityAt(long timestamp) 显式时间戳注入点，
    无参 ObserveNetworkActivity() 委托给它（生产行为完全等价，不改变判定逻辑）。
  - 测试改为注入确定性的 100 秒前时间戳（按 Stopwatch.Frequency 换算），消除对机器速度的依赖。
验证：构建 0/0；定向测试 4/4；全量 141/141 连续 3 次通过（783–964ms）；git diff --check 通过（仅 LF/CRLF 提示）。
影响面：仅测试稳定性 + 一个 internal 注入方法；不涉及 A/B 故障、风险状态或任何暂缓项的门禁。
```

## 2. NRP-0 历史定向测试（非本轮结果）

> **口径声明**：本节记录的是 **NRP-0 审计当时**执行的定向测试，仅作为历史审计证据；不是 NRP-0R 补充修订或 NRP-1 本轮测试结果。NRP-1 本轮实际结果见 `NRP_01_EXECUTION_REPORT.md`。

严格限定为与当时风险直接相关的定向测试，使用过滤器运行，未运行全量构建/压力测试。

```
命令：dotnet test win/tests/NexShell.Tests.csproj -c Release \
      --filter "FullyQualifiedName~TerminalStabilityTests|FullyQualifiedName~ConnectionLifecycleTests|FullyQualifiedName~R4ReliabilityTests|FullyQualifiedName~SshNetUpgradeTests"
环境：.NET SDK 10.0.405 / Windows
结果：通过 23 / 失败 0 / 跳过 0 / 耗时约 296ms（测试执行）
```

覆盖到本轮风险的测试项：

- `OutputBatcherCoalescesHighFrequencyFloodIntoSinglePendingDrainSignal` → 合批信号行为
- `OutputBatcherDropsOldestChunksUnderBackpressureAndSplitsByMaxBatchBytes` → 关联 NRP-R004（验证丢弃行为，但**未验证丢弃后终端状态一致性**）
- `SerialWriterNeverBlocksCallerDuringStalledStreamAndPreservesFifoPlusCoalescedResize` → 关联 NRP-R001/R002（验证调用方不阻塞与 FIFO，**未验证 worker 卡死时 resize 命运**）
- `SerialWriterReportsWriteFailureInsteadOfSwallowingIt` → 关联 NRP-R003（写失败上报）
- `ConnectionLifecycleTests`（5 项）→ 生命周期代次与并发（NRP-R010/R011 相关逻辑层）
- `R4ReliabilityTests`（4 项）→ AsyncTaskObserver、文件名安全
- `SshNetUpgradeTests`（3 项）→ 关联 NRP-R006 的版本基线断言（**不验证 `_channel` 字段**）

> 本轮测试结果说明上述逻辑级行为在当前 HEAD 正常。不能据此推断真实 SSH/终端链路无故障。

## 3. 未执行的测试及原因

| 测试类型 | 原因 |
| --- | --- |
| 全量 `dotnet test`（116 项） | 本轮禁止无目的运行全部测试；仅执行风险相关定向测试 |
| 完整 Release 构建 / publish / 安装包打包 | NRP-0 为只读审计，禁止生成发布产物；工具链未变更 |
| 真实 sshd / 代理 / 旧算法回环 | **Environment-Limited**：本机与 WSL 无 Docker / `openssh-server` |
| Windows GUI 人工冒烟 | 需实机交互，本轮未复现 A/B 故障且禁止连接生产服务器 |
| 长时间稳定性（72h）/ 压力（10000 输入、100 次故障注入） | 属 NRP-5/NRP-7 范围，禁止本轮大规模压力测试 |
| WebView2 进程崩溃 / 半开连接 / 休眠唤醒 | 需故障注入与隔离环境，本轮未搭建 |
| SSH.NET `_channel` 运行期调用成功性 | 源码目标与方法签名已由 NRP-0R 核查；真实 ShellStream 调用仍 Environment-Limited，列为 NRP-1B/T17 基线 |

## 4. 环境限制汇总

- 无实时 SSH 服务端（sshd）、无代理、无旧算法协商环境。
- 无 WebView2 运行期进程异常的可控注入环境。
- 无网络半开/休眠唤醒的可控故障注入。
- 以上均标记为 **Environment-Limited**，不得在后续阶段将其当作已通过。

## 5. 后续测试设计（测试矩阵）

按 NRP-0 风险设计的测试矩阵（后续阶段实施，非本轮任务）：

| # | 场景 | 层级 | 对应风险 | 目标阶段 |
| --- | --- | --- | --- | --- |
| T01 | 正常连接及认证（密码/私钥/kbd-interactive） | 真实协议集成 | R008/R009 | NRP-2/NRP-5 |
| T02 | 网络中断（断线检测与 UI 同步） | 故障注入 | R007 | NRP-3/NRP-5 |
| T03 | 网络半开连接 | 故障注入 | R007 | NRP-3/NRP-5 |
| T04 | SSH 服务端主动断开 | 真实协议集成 | R007/R011 | NRP-3 |
| T05 | 休眠及唤醒 | 实机/注入 | R007 | NRP-5 |
| T06 | 输入队列积压（有界性与溢出反馈） | 组件测试 | R001/R002 | NRP-2 |
| T07 | SSH 写入阻塞（超时/取消/无残留） | 故障注入 | R002/R003/R010 | NRP-2/NRP-3 |
| T08 | 大量终端输出（输出完整性、内存边界、丢弃计数与失同步判定） | 组件 + GUI | R004 | NRP-2 |
| T09 | WebView2 异常（ProcessFailed/重载） | Windows GUI | R005 | NRP-1/NRP-3 |
| T10 | 多会话并发（隔离/无串扰） | 集成 + 压力 | R013/R011 | NRP-3/NRP-4 |
| T11 | 快速连接及断开（代次竞态） | 组件 + 集成 | R010/R011 | NRP-3 |
| T12 | 标签切换及焦点恢复（输入目标正确性） | Windows GUI | **R016** | NRP-1B 基线 / NRP-3 |
| T13 | 文件传输中断（原子写回/回滚） | 真实协议集成 | R014/R015 | NRP-4 |
| T14 | 辅助功能与终端并发（通道隔离） | 集成 + 压力 | R013 | NRP-4 |
| T15 | 长时间运行（72h 建议） | 稳定性 | 全部 | NRP-7 |
| T16 | 程序退出及资源释放 | Windows GUI + 诊断 | R010/R011 | NRP-3 |
| T17 | resize 生效性：NRP-1B 记录整改前反射调用基线；NRP-2 验证改用公开 `ChangeWindowSize()` 后生效 | 真实协议集成 | R006 | NRP-1B（反射运行期基线）/ NRP-2（公开 API 验证）；源码目标存在已由 NRP-0R 核查，不等于运行期成功 |
| T18 | WebView2 ProcessFailed 分级恢复（Reload vs 重建） | Windows GUI + 故障注入 | R005 | NRP-1B/NRP-3 |

## 6. 建议稳定版发布门禁（基线建议，非本轮执行）

| 指标 | 建议基线 | 调整建议 |
| --- | --- | --- |
| 单会话持续运行 | 72 小时 | 个人自用场景可保留；至少覆盖 1 次休眠唤醒 |
| 并发 SSH 会话 | 10 个 | 自用场景 5–8 个即可，10 个作为压力上限 |
| 连接/断开 | 500 次 | 保留，验证代次竞态与资源泄漏 |
| 终端输入 | 10,000 次 | 保留，分粘贴/单键/控制字符 |
| 标签切换及焦点恢复 | 1,000 次 | 保留（直接对应 A 类候选） |
| 网络故障注入 | 100 次 | 保留，覆盖半开/中断/服务端断开 |
| 无静默输入阻塞 / 无命令误发重复 / 无文件损坏 / 无持续资源增长 | 硬性要求 | 必须满足 |
| 实际使用验收 | 至少 7 天 | 保留，覆盖日常 SSH/SFTP 工作流 |

门禁要求：自动化单元测试 + 隔离集成测试全绿、Release 构建 0 错误、Self-contained 发布与安装包检查、GUI 冒烟清单区分已通过/未执行/Environment-Limited。不得将 Environment-Limited 项标记为通过。

## 7. 测试体系缺口评估

- **过度依赖 Mock / 仅验证队列行为**：`TerminalStabilityTests` 多为队列/合批逻辑，未验证真实 SSH 通信中的异常（R012）。
- **缺少断线/取消场景**：无真实断线、取消、半开连接测试。
- **无法发现资源泄漏/线程阻塞**：无长时间运行与资源计数测试。
- **测试通过但真实软件仍可能异常**：NRP-0 定向测试 23/23 通过，但 A/B 故障未被覆盖——这是典型的「逻辑测试通过、真实链路仍异常」情形，印证 NRP-1 诊断、NRP-1B 基线与 NRP-5 故障注入的必要性。

---

## 8. NRP-0R 修订补充（2026-12-17）

### 8.1 历史结果口径声明

- **NRP-0 的 23/23 定向测试结果仅为历史审计证据**：不代表 NRP-0R 本轮重新执行，不代表完整可靠性验收通过，也不代表 A/B 类故障被排除。
- 历史 `116/116` 全量结果同样仅为历史记录。环境受限（Environment-Limited）、未执行、无法验证的测试**一律不得标记为通过**。

### 8.2 测试环境（NRP-1B 建立）

- **优先环境**：Windows 主机 + WSL Ubuntu 隔离 `sshd`（独立端口、隔离测试账户），作为真实 SSH 协议与故障注入的主环境。
- **严禁**：使用生产服务器进行破坏性测试；使用真实用户凭据。
- **隔离**：测试文件、权限、目录与异常数据由测试程序自动准备、验证与清理（遵循 AGENTS.md 数据隔离铁律）。
- 当前状态：`Environment-Limited`（本机与 WSL 尚无 Docker / `openssh-server`），由 D-NRP-07 授权补齐；补齐前相关项保持 Environment-Limited。

### 8.3 单项测试用例字段模板（NRP-1B/NRP-5 使用）

每个测试用例必须填写以下字段，缺项视为未设计完成：

| 字段 | 说明 |
| --- | --- |
| 用例 ID / 对应风险 | 如 T07 / R002-R003 |
| 前置条件 | 环境、会话状态、诊断埋点就绪情况 |
| 测试环境 | Windows+WSL sshd / 组件测试 / GUI 实机 |
| 测试步骤 | 可重复的操作序列 |
| 故障注入方法 | gate 阻塞、网络中断/半开、进程终止等 |
| 可观察指标 | 引用 NRP-1 指标（队列深度、写入状态、ACK、健康维度等） |
| 通过标准 | 量化判定条件 |
| 失败判定 | 哪些观测视为失败（如静默输入失败、命令重发、状态失同步） |
| 诊断证据 | 失败时导出的快照/日志（不含敏感数据） |
| 对应风险编号 | 与 RISK_REGISTER 关联 |

### 8.4 重点验收项（对应任务第六部分）

- **无静默输入失败**、**无未经授权的命令自动重发**、**无静默输出损坏或丢失**、**无跨会话数据污染**、**无文件损坏**、**无持续增长的资源泄漏**、**无无法解释的终端假连接状态**。
- 保留基线：72h 持续运行 / 10 并发会话 / 500 次连接断开 / 10,000 次输入 / 1,000 次标签切换 / 100 次网络故障注入 / 7 天真实日常使用（NRP-7）。
- **标签切换 1,000 次**须结合 R016，重点验证输入目标正确性与焦点状态；**大量输出**须验证端到端 ACK 流控下终端状态一致性（R004）。
- 本轮（NRP-0R）仅完善测试设计，不实际执行完整压力测试。

---

## 9. T19～T27 专项测试（D-NRP-19，第二轮新增）

> 全部用例沿用第 8.3 节字段模板；下表压缩展示必填字段，缺项不得执行。以下测试**均为后续阶段设计**，本轮（NRP-0R 修订 + NRP-1 诊断建设）不执行、不标记通过。需要真实 SSH/故障注入的用例在 T19/T20/T21/T23/T25/T26/T27 均依赖 NRP-1B；T22 依赖 NRP-2 ACK 协议实现。

| 编号 | 风险 / 阶段 | 前置条件 | 环境 | 故障注入方法 | 观测指标 | 预期结果 | 通过标准 | 失败标准 | 清理 / 恢复 | 证据保存 |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| T19 | R004 / NRP-1B+2 | NRP-1 缓冲指标就绪；隔离 sshd 可用 | Windows + WSL sshd | 远端持续大输出，逐步提高速率并暂停/恢复应用读泵 | SSH Channel 窗口、ShellStream `_readBuffer` 增长、输出队列/丢弃、远端生产速率 | 能区分「本地积压」与「远端减速」；源码结论（暂停读不背压）在实机得到确认或反证 | 得到可重复的窗口/缓冲/吞吐曲线，且 ACK 设计有明确上游映射 | 继续把积压仅转移到 SSH.NET 内部而无映射方案 | 停止输出进程、关闭会话、删除测试文件 | 快照 + 窗口/缓冲采样表（脱敏） |
| T20 | R002/R008/R010 / NRP-1B+3 | 可观测写入/释放状态；隔离 sshd | Windows + WSL sshd + 注入 gate | 在阻塞 `Read`/`Write` 期间调用 `Disconnect`/`Dispose`，并取消建连 | 逻辑取消、I/O 退出、资源释放三个时间；残留任务/线程；异常 | 可明确区分三层状态；无未观察异常 | I/O 在允许时限内退出或明确标记 Quarantined，无 Released 误标 | 表面超时后仍有阻塞任务或残留写 | 终止测试进程、释放 gate、核对无残留句柄 | 三状态时间线与异常清单 |
| T21 | R010/R011/R013 / NRP-1B+3 | 诊断计数与资源指标就绪 | Windows + WSL sshd | 重复异常重连 N 次（含建连失败、隧道关闭） | 进程内存/线程/句柄趋势；会话状态；旧 Epoch 回调 | 无持续增长，旧回调不污染新会话 | 趋势平稳且在阈值内（阈值由 NRP-1B 基线确定） | 资源单调增长或旧会话回填 | 关闭全部会话、回收测试账户连接 | 趋势图 + 快照 |
| T22 | R004 / NRP-2 | ACK 协议已实现（含 Sequence/Page Epoch/Timeout） | 组件 + WebView2 GUI | 人为丢弃/重复/延迟/过期 ACK，页面重载，会话关闭 | ACK Sequence、在途容量、水位、失同步标记 | 重复/过期 ACK 被忽略；丢失触发超时与明确失同步；不静默丢输出 | 各类异常按契约处理且无静默损坏 | 出现静默丢块或错误恢复为「正常」 | 恢复 ACK 注入、重建会话 | ACK 事件日志（无正文） |
| T23 | R005 / NRP-1B+3 | 已订阅 ProcessFailed 并有状态诊断 | Windows GUI + 进程终止注入 | 终止 renderer / browser process，观察 Reload 与重建 | ProcessFailed 类型、Bridge ready、Page Epoch、xterm 状态、SSH 会话状态 | Reload 成功不被误判为终端恢复；无法同步则标记失同步 | 各类型按官方契约分级处理，SSH 不被误断 | 页面 Reload 后显示「已恢复」而终端状态未同步 | 重建控件、恢复会话或明确报错 | ProcessFailed 事件表 + 快照 |
| T24 | R003 / NRP-2 | 输入状态语义可观测；粘贴测试样本自动生成 | 组件 + GUI | 注入部分写入、写失败、粘贴超队列上限、旧 Epoch 输入 | Pending/Writing/Written/Failed/Unknown/Cancelled 计数、命令框状态、历史 | Unknown 不自动重发；粘贴不静默截断；旧 Epoch 输入不进新会话 | 无重复发送、无误清空、失败可感知 | 出现自动重发或命令框被异步结果错误清空 | 清理注入、恢复会话 | 状态序列 + UI 断言结果 |
| T25 | R004/R002 / NRP-1B | 大量输出注入可用 | Windows + WSL sshd | 持续洪峰输出期间发送 Ctrl+C | 输入入队/写入时间、输出积压、响应延迟 | 高负载下 Ctrl+C 能被传送到远端并终止输出 | 响应延迟在 NRP-1B 基线阈值内且无命令丢失 | Ctrl+C 被积压吞掉或需要重连才生效 | 终止远端进程、关闭会话 | 时序图 + 延迟统计 |
| T26 | R005 / NRP-1B | 至少 2 个标签共享 `_sharedEnv` | Windows GUI | 终止共享 browser process / GPU 进程 | 各标签 ProcessFailed 事件、控件存活数、事件重复次数 | browser process 故障影响全部标签；GPU 事件被限流聚合 | 影响范围与官方契约一致，无重复风暴 | 误判为单标签故障或事件处理器泄漏 | 重建全部控件、核对事件退订 | 多标签事件矩阵 |
| T27 | R001–R016 / NRP-1B | 三种后端均可连接隔离 sshd / 本机 shell | Windows + WSL sshd + 本机 shell | 同一组输入/输出/断开用例分别跑 SSH.NET、OpenSSH、本地 Shell | 队列/写入/读取/丢弃/生命周期指标；功能差异 | 诊断指标语义一致；已知差异（如 SFTP 不可用）明确展示 | 三后端在共有能力上指标一致，差异有文档 | 某后端静默失败或指标语义不一致 | 关闭各后端会话、清理测试目录 | 三后端对照表 |

### 稳定版门禁量化后续项

保留 72 小时 / 10 并发会话 / 500 次连接断开 / 10,000 次输入 / 1,000 次标签切换 / 100 次网络故障注入 / 7 天真实使用。输入响应延迟、故障检测时间、资源释放时间、内存与线程增长趋势、输出积压上限的**最终阈值必须在 NRP-1B 取得基线后确定**，本轮不得凭空设定。
