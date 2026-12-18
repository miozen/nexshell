# NRP-0R 技术设计建议

> 本文回答"TerminalSession 是否拆分、最小必要重构范围、关键契约"。**不预设必须拆分，不以代码行数/类数量/设计模式数量作为架构质量指标**（遵循用户核心工程原则与 D-NRP-02）。以下均为设计建议，本轮不实施。

## 1. TerminalSession 职责边界评估

### 1.1 当前职责划分（哪些合理、哪些耦合）
基于 `TerminalSession.cs`（2103 行）与 `NRP_00_ARCHITECTURE_MAP.md`：

- **已合理**：每标签一个会话实例 + 独立 WebView2/SSH；已抽出 `TerminalSerialWriter`（输入）、`TerminalOutputBatcher`（输出）、`ConnectionLifecycle`（代次闸门）、`OpenSshFallbackPolicy`（纯函数回退判定）四个协作类；连接发布与拆除通过 `SyncRoot` 互斥。
- **不必要耦合**：
  - 连接引擎（SSH.NET/OpenSSH/本机 shell 三路径）+ 读泵（3 套）+ 消息桥 + 写入 + 输出 + SFTP/SCP 工厂 + ExecAsync + resize 反射 + 生命周期全部集中在一个类。
  - 三套读泵重复"UTF-8 解码 + ANSI 提取 + 高亮 + 入缓冲"逻辑，行为一致性依赖人工同步。
- **共享状态/阻塞影响**：
  - `_connected`（volatile bool）单状态代表全局可用（R005/R007 根因之一）。
  - 输入与 resize 共用串行 worker，写入阻塞连带 resize（R002）。
  - `_channel` 反射缓存随每次连接重建（`EnsureIoPipelines`），与连接生命周期耦合。

### 1.2 三候选方案比较

| 维度 | A. 保留结构，仅修缺陷 | **B. 保留为协调者 + 完善组件 + 必要局部职责提取（推荐）** | C. 大范围结构调整 |
| --- | --- | --- | --- |
| 可靠性目标达成 | 部分：可修 R001/R003/R004/R006，但多维健康/解耦难落地 | **可完整达成**：契约清晰、状态可观测 | 可达成，但引入新风险 |
| 维护成本 | 低（短期）/ 中（长期仍集中） | 中（可控） | 高 |
| 迁移风险 | 低 | 中 | 高 |
| 回归风险 | 低 | 中（需回归测试） | 高（大规模重写易引入新缺陷） |
| 测试能力 | 中（仍难独立测试连接/桥） | 高（接口清晰后可读泵/桥独立测试） | 高 |
| 实施成本 | 低 | 中 | 高 |
| 符合 D-NRP-02/最小重构 | 是 | **是** | 否（与"不整体重写"冲突） |

**推荐方案 B**：保留 `TerminalSession` 作为会话协调者，完善已有四个协作类，仅做**必要的局部职责提取**（见 1.3），不做整体重写。理由：能完整支撑可靠性目标且符合"最小必要重构、不为架构形式而重构"。

### 1.3 最小必要职责提取（限于方案 B 范围）

建议按优先级，均**可在 NRP-2/3 分阶段独立验证**：

1. **输出流控器**（NRP-2，必要性高）：将"输出→合批→ACK 消费确认→背压"从 `TerminalOutputBatcher` 扩展为端到端流控组件（借鉴 Tabby `FlowControl` + xterm.js callback）。可继续放在 `Terminal/` 命名空间，不新建大型类体系。
2. **连接健康状态聚合器**（NRP-3，必要性高）：把分散的 `_connected`、读泵 finally、`MarkSessionUnavailable`、WebView2 健康、Bridge 状态，收敛为**多维健康状态**（Transport/Channel/输入/输出/Bridge/Renderer/Lifecycle），供诊断与 UI 消费。
3. **读泵公共逻辑提取**（NRP-3，必要性中）：把三套读泵重复的"UTF-8 解码 + ANSI 完整性提取 + 高亮 + 入缓冲"提取为一个可单元测试的纯逻辑组件（如 `OutputDecoder`），降低行为不一致风险。
4. **resize/输入调度**（NRP-2，必要性中）：`TerminalSerialWriter` 内 resize 走独立优先路径，加入 flush 前置；不需新增独立类。

**明确不在范围**：拆分 WebView2 生命周期为独立宿主类、引入 MVVM 框架、引入消息总线、替换为 Tabby 式 Session/Frontend 架构。

## 2. 关键契约（NRP-2 与 NRP-3 共享）

> 按 D-NRP-05，NRP-2/3 必须共享明确的**取消、资源释放、会话隔离**契约。定义如下。

### 2.1 取消与资源释放契约（第二轮修订，覆盖原简化表述）

必须区分四个层次，**不得混用**：

| 层次 | 含义 | 当前可达性 |
| --- | --- | --- |
| 逻辑取消 | 代次失效、token 置位、结果作废 | 已具备（`ConnectionLifecycle.Begin/Invalidate`） |
| 资源隔离 | 旧任务/回调不得污染新会话，资源引用从会话中移出 | 部分具备，需 NRP-3 补强 |
| 底层 I/O 终止 | 阻塞中的 `Read`/`Write`/`WaitOnHandle` 真正退出 | 公开 API 不支持可靠终止；关闭资源可间接解除，时延待测 |
| 物理资源释放 | socket、channel、进程、定时器、worker 确实退出且句柄释放 | 当前无判定依据 |

`Epoch` 失效**只阻止旧任务污染新会话**，不代表底层 I/O 已终止；仅置 token 不代表释放完成；仅清空字段不代表资源已释放。

生命周期至少能够表达以下语义（不要求机械实现为五个枚举）：

| 状态 | 含义 |
| --- | --- |
| Active | 正常运行 |
| Closing | 正在关闭 |
| Quarantined | 已隔离，但仍存在未退出任务或未释放资源 |
| Released | 后台任务与应释放资源确实完成释放，有可验证依据 |
| ReleaseFailed | 释放失败或超过允许时限 |

**禁止**：

- 使用 `Task.WhenAny(task, delay)` 制造表面超时并遗留阻塞任务；
- 仅设置 `CancellationToken` 就宣称底层 I/O 已终止；
- 仅清空字段就宣称资源已释放；
- 在 UI 线程执行可能长时间阻塞的 `Join` 或 `Dispose`；
- 无限积累隔离中的旧任务或旧连接。

底层终止方案必须等待 NRP-1B 验证后最终确定。本轮仅修订契约并增加诊断观测。

### 2.2 输出 ACK 流控契约（D-NRP-13 候选字段）

链路：SSH Channel → C# 读取 → 输出缓冲 → WebView2 Bridge → JS → xterm.js。后续 NRP-2 的 ACK 协议至少定义：

- `Session ID`、`Session Epoch`、`Page Epoch`；
- 输出批次 `Sequence`、`Payload Size`（统一字节单位）；
- `ACK Sequence`、`在途数据容量`、`High/Low Watermark`、`ACK Timeout`；
- 重复 ACK、过期 ACK、ACK 丢失、页面重载、会话关闭的处理规则。

明确语义边界：

- xterm.js `write(data, callback)` 的 callback 表示**数据已被解析完成**；
- **不**代表画面已绘制完成，**不**代表用户已看到，**不**代表远端命令执行成功。

禁止静默丢弃最旧输出；无法保证完整性和顺序时必须明确报告**终端失同步或故障**。水位参数、ACK 策略与上游背压实现方式等待 NRP-1B 验证后确定；本轮不实现 ACK 协议或流控。

### 2.3 WebView2 恢复契约（D-NRP-16）

必须分别表达五个层次，不可用其中一项代替另一项：

1. WebView2 进程恢复（`BrowserProcessExited` 须重建；`RenderProcessExited` 可 Reload 或重建；`RenderProcessUnresponsive` 应交给用户决策并限流）；
2. JavaScript Bridge 恢复（消息通道与 `ready` 握手重新建立）；
3. xterm.js 实例恢复（Terminal 实例、scrollback、主题、fit 状态）；
4. SSH 会话仍然存活（与 WebView2 故障无关，不得误断）；
5. 终端状态重新同步（ANSI 状态、光标位置、Alternate Screen、Vim/Top/Htop/Tmux 全屏程序、滚动历史、尚未解析的输出）。

页面 Reload 成功**不等于**终端恢复成功。无法证明终端状态完整同步时进入明确的**失同步**状态，后续由用户选择处理方式；不得自动发送 `clear`、`reset` 或其他 Shell 命令。本轮仅增加故障事件观测，不实现自动 Reload、重建或重连。

### 2.4 输入状态契约（D-NRP-14）

| 状态 | 边界 |
| --- | --- |
| Pending | 已接受，尚未开始写入 |
| Writing | 正在执行底层写入 |
| Written | 本地传输写入完成，**不代表远端执行成功** |
| Failed | 有明确失败依据，能够确认未发送 |
| Unknown | 可能部分发送、已发送但结果不确定，或无法确认是否发送；**禁止自动重发** |
| Cancelled | 能够确认尚未写入且已经取消 |

不强制为每个按键创建重量级状态对象；粘贴不得静默截断；旧 Epoch 输入不得进入新会话；后续异步发送结果不得错误清空用户新输入的命令框内容。本轮仅建设诊断观测，不改变发送结果、命令框清空或历史记录行为。

### 2.5 Resize 契约

必须区分三种机制，不得混淆：

- xterm.js 解析缓冲区冲刷（`flushSyncAttempt` 类机制，避免待解析数据用错误尺寸解析）；
- SSH.NET `ShellStream.Flush` 的网络发送；
- SSH Channel Window Change 请求（NexShell 当前通过 `_channel` 反射调用 `SendWindowChangeRequest`，2026.0.1 已有公开 `ChangeWindowSize()`）。

不得为追求 resize 优先级引入未经验证的并发 Channel 写入。R006 的公开 API 替换保留到 NRP-2；反射目标在固定版本存在且有公开替代，但**尚无证据证明 R006 是 A/B 故障根因**，运行期调用是否成功仍待验证。

### 2.6 多维健康状态契约

健康状态必须能够区分：SSH Transport、SSH Channel/PTY、输入写入链路、输出读取链路、WebView2 Bridge、xterm.js 解析与渲染、Session Lifecycle、焦点与输入路由。

允许表达 `Unknown` 或证据不足。不得因为没有收到异常事件就认定全部链路健康；不得仅根据终端长时间无输出认定 SSH 连接失效；不得自动执行 Shell 命令探活。本轮仅增加观测数据，不替换现有连接状态机。

## 3. 组件决策（对齐用户第九部分要求）

| 组件 | 建议 | 理由 |
| --- | --- | --- |
| .NET / WPF | 保留 | 无证据表明是故障源（D-NRP-02） |
| WebView2 | 保留组件，调整使用方式 | 采用官方 ProcessFailed 分级；补 Bridge ACK |
| xterm.js | 保留组件，调整使用方式 | 采用官方 write callback 流控；不改渲染库 |
| SSH.NET 2026.0.1 | 保留组件，调整使用方式 | 用公开 `ChangeWindowSize`；认知 I/O 不可取消限制 |
| OpenSSH 回退 | 保留 | 回退安全（不关 HostKey、不静默直连） |
| TerminalSession | 保留为协调者 + 局部职责提取（方案 B） | 最小必要重构，符合 D-NRP-02 |
| 输入/输出队列 | 局部重构 | 有界队列、状态语义、端到端 ACK 流控 |
| 会话生命周期 | 保留 + 多维健康/幂等改造 | ConnectionLifecycle 合理，补 Page Epoch 与释放可判定 |
| SFTP/文件传输 | 保留 | R014 已 Resolved；NRP-4 验证后再定（D-NRP-06） |
| 辅助功能调度 | 保留 + 验证 | 不默认独立连接；证据驱动（D-NRP-06） |
| 日志/诊断 | 局部整改 | NRP-1 最小指标 + 单调时钟 + 快照 |

**替换/大规模重构论证**：本方案不建议替换任何技术组件或整体重写，故不触发替换论证条款。方案 B 的局部重构仅限 `Terminal/` 协作类与 `TerminalSession` 的输入/输出/健康方法，不涉及框架/库替换。若后续提出替换，须按用户要求提供"现有方案无法解决问题证据、替代优势、迁移成本、回归风险、长期维护成本、Windows 影响、功能与数据兼容性影响"。

## 4. 决策落实状态（用户已确认）

原「待用户确认」项已于 2026-12-17 落实为 D-NRP-11～D-NRP-19，见 `DECISIONS.md`：

1. **方案 B 已确认**（D-NRP-12）：保留 TerminalSession + 必要局部职责提取，不以代码行数/类数量/模式数量衡量架构质量。
2. **端到端 ACK 流控方向已确认**（D-NRP-13）：先验证 SSH.NET 接收窗口、内部缓冲与真实背压，再定水位与 ACK 策略；本轮不实现。
3. **输入状态语义已确认**（D-NRP-14）：六状态候选，允许简化，Unknown 禁止自动重发；本轮仅埋点。
4. **取消/释放、WebView2 恢复、Resize、多维健康契约已按 D-NRP-15/16 及本文第 2 节修订**。
5. **NRP-1B 环境已确认 Windows + WSL**（D-NRP-17），本轮只落实决策与测试计划，不搭建。
6. **R016 先诊断后整改**（D-NRP-18）：保持 P2 / Suspected，不预设根因、不改焦点行为。
