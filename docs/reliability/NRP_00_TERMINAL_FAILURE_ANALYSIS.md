# NRP-0 A/B 类终端故障专项分析

> 审计基线：`dev` / `0c62b87`（2026-12-17）。**本轮未复现任何故障，未确认任何根因。** 本文建立故障树、区分候选原因与已排除因素，并记录诊断缺口与后续验证计划。

## 关键前提：字符回显的来源

xterm.js 页面（`web/terminal.html`）**未启用本地回显**（无 `echo` 相关选项），`term.onData` 仅把按键 post 给 C#。

**因此 SSH 会话中的字符回显主要来自远端 PTY/Shell**：按键 → JS→C# 桥 → 输入队列 → `shell.Write` → 远端 PTY → 远端回显 → SSH 输出读取 → 输出合批 → C#→JS 桥 → `term.write` 显示。

这意味着：**「是否显示字符」不能单独判断本地输入链路是否正常**——它同时依赖输入写入链路和输出回传/渲染链路。这是 A/B 两类故障树都存在「输入侧」与「输出侧」双重分支的根本原因。命令框（`CmdInput`）输入是 WPF TextBox，不经过 xterm，属另一条采集路径。

---

## A 类故障：键盘输入后没有字符回显

### A. 故障现象

用户在终端内按键后，xterm 不显示任何字符。暂未形成稳定复现条件，未确认与焦点/WebView2/xterm.js/SSH.NET 任一组件的因果关系。

### B. 故障树

```mermaid
graph TD
    A[A类: 按键无字符回显] --> B1[1 键盘事件未被捕获]
    A --> B2[2 WebView2/xterm 未接收输入]
    A --> B3[3 JS→C# 消息桥异常]
    A --> B4[4 输入队列阻塞/积压]
    A --> B5[5 SSH 写入阻塞/失败]
    A --> B6[6 SSH Channel 状态异常]
    A --> B7[7 远端 PTY/Shell 未回显]
    A --> B8[8 SSH 输出读取异常]
    A --> B9[9 输出渲染异常/WebView2 进程崩溃]
    A --> B10[10 正常行为: 无回显输入场景]

    B1 --- E1[焦点未落在 xterm; 命令框聚焦时按键进 CmdInput<br/>切标签后未自动 FocusTerminal — OnTabSelectionChanged L951-967 无聚焦调用]
    B2 --- E2[WebView2 渲染进程崩溃, 消息无人接收 — 无 ProcessFailed 订阅]
    B3 --- E3[OnWebMessageReceived JSON 解析失败静默 return — L1010-1013]
    B4 --- E4[输入队列无界积压, worker 卡在同步写 — R001/R002]
    B5 --- E5[shell.Write/Flush 同步阻塞无超时 — R002/R007]
    B6 --- E6[半开连接 Channel 未关闭, 写入进缓冲不达远端 — R007]
    B7 --- E7[远端程序关闭 ECHO 如密码输入/su — 正常行为, 需区分]
    B8 --- E8[ReadPump 阻塞/EOF, 状态未同步 — R007]
    B9 --- E9[DroppedChunkCount 丢弃含提示符块 — R004; PostWebMessage 静默 catch — R005]
    B10 --- E10[密码/密钥 passphrase 输入本就不回显]
```

### C. 已确认的相关缺陷（源码证据）

| 候选原因 | 源码证据 | 触发条件 | 是否符合症状 | 复现条件 | 当前能否排除 | 后续诊断指标 |
| --- | --- | --- | --- | --- | --- | --- |
| 输入队列无界积压 + 同步写阻塞 | `TerminalSerialWriter.cs:18,38-44,76-84`；`TerminalSession.cs:1031-1057`（R001/R002） | 网络抖动/通道背压 + 持续输入 | 符合：远端收不到字符→无回显 | 可构造（故障注入 worker 阻塞） | **不能排除** | 输入队列深度、最近入队时间、最近写入开始/完成时间 |
| 输出块丢弃破坏回显/提示符 | `TerminalOutputBatcher.cs:53-58`（R004） | 大量输出 + UI 消费慢 | 部分符合：回显被丢弃看不到 | 可构造（输出洪峰） | **不能排除** | 输出队列深度、丢弃计数、最近渲染提交时间 |
| WebView2 进程崩溃无感知 | 无 ProcessFailed 订阅；`PostWebMessage` 静默 catch（R005） | 渲染进程被回收/崩溃 | 高度符合：终端完全无响应但 UI 显示已连接 | 需 kill msedgewebview2（隔离环境） | **不能排除** | WebView2 健康状态、桥消息成功/失败计数 |
| 半开连接输入静默丢失 | `Connect` L845 KeepAlive；`ReadPump` L881（R007） | 网络半开/休眠唤醒 | 符合：状态已连接但输入不达远端 | 需网络故障注入 | **不能排除** | 最近输出读取时间、连接 Epoch、连接状态 |

### D. 已排除 / 基本排除因素

| 因素 | 排除依据 | 排除程度 |
| --- | --- | --- |
| WebView2 初始化失败导致黑屏 | `InitAsync` 有 ready 握手 + 10s/25s 超时，失败时 MainWindow 回滚 tab 并明确报错，不会「假成功」 | 基本排除（初始化阶段） |
| 消息桥调用方完全不阻塞 | `SerialWriterNeverBlocksCaller` 测试验证 Enqueue 调用方 <200ms 返回 | 已排除（调用方阻塞角度） |
| 写失败完全静默 | S4 已加 `_onWriteError` → `MarkSessionUnavailable`（`TerminalSession.cs:1874-1875`）+ `SerialWriterReportsWriteFailure...` 测试 | 部分排除（有上报，但不逐条关联命令） |

### E. 尚未排除因素

- **焦点 / 输入路由问题（登记为 NRP-R016，P2 / Suspected）**：`OnTabSelectionChanged`（MainWindow L951-967）只切换 WebView2 Visibility，**未调用 `FocusTerminal()`**。切标签后若焦点未落回 xterm，按键可能不进终端。命令框发送后 `CmdInput.Focus()`（L1621）也会把焦点留在命令框。此路径**未被任何现有测试覆盖**，是 A 类的高优先级候选。**NRP-0R 对照**：Tabby 在 `baseTerminalTab.component.ts:307-309` 以 `focused$.subscribe(() => frontend?.focus())` 显式于标签聚焦时恢复前端焦点，并以 `MultifocusService`（`multifocus.service.ts`）显式、可取消地管理多目标输入路由；NexShell 当前无等价联动。此为结构性差异（Suspected），**不是已确认的 A 类根因**。
- **远端无回显输入场景**（密码/passphrase）：属正常行为，须通过诊断指标区分。
- **输入法/组合输入**：xterm.js `onData` 对 IME 组合输入的处理未审计（需实机）。

---

## F. B 类故障：能显示输入内容，但 Enter 后无响应

### F. 故障现象

终端能够显示输入内容，但按下 Enter 后没有正常的命令执行/输出响应。未稳定复现，未确认根因。

> 注意：「能显示输入」可能是**远端回显**（说明输入写入链路到远端至少部分通畅），也可能是本地渲染残留。需区分。

### G. 故障树

```mermaid
graph TD
    B[B类: Enter 后无响应] --> C1[1 Enter 字符未捕获/未发送]
    B --> C2[2 命令已入队但未写入远端]
    B --> C3[3 SSH 写入阻塞/Channel 异常]
    B --> C4[4 远端 Shell 未执行/执行慢]
    B --> C5[5 输出未回传/读取异常]
    B --> C6[6 输出被丢弃/渲染异常]
    B --> C7[7 正常: 远端命令等待/流控]

    C1 --- F1[xterm onData 是否发送 r; 命令框 Enter → SendCurrentCommand L1592]
    C2 --- F2[入队成功即清空输入框, 写失败异步反馈不关联 — R003]
    C3 --- F3[shell.Write 同步阻塞无超时 — R002; 半开连接 — R007]
    C4 --- F4[远端 PTY/Shell 卡住; 命令本身长时间运行]
    C5 --- F5[ReadPump 阻塞/EOF; 状态未同步 — R007]
    C6 --- F6[输出块丢弃含结果/提示符 — R004; WebView2 崩溃 — R005]
    C7 --- F7[Ctrl-S 流控暂停; 服务端慢命令; 需区分]
```

### H. 已确认的相关缺陷（源码证据）

| 候选原因 | 源码证据 | 触发条件 | 是否符合症状 | 复现条件 | 当前能否排除 | 后续诊断指标 |
| --- | --- | --- | --- | --- | --- | --- |
| 入队成功被当作发送成功 | `TerminalSerialWriter.cs:43`；`TerminalSession.cs:1023`；`MainWindow.cs:1613-1621`（R003） | 入队后写失败/会话断开 | 高度符合：Enter 后输入框清空但无执行 | 可构造（注入写失败） | **不能排除** | 最近写入完成时间、写失败计数、按 Session/Epoch 关联 |
| 同步写阻塞/半开连接 | `TerminalSession.cs:1031-1057,845`（R002/R007） | 通道背压/网络半开 | 符合：Enter 写入卡住或进缓冲不达远端 | 需网络故障注入 | **不能排除** | 最近写入开始/完成时间、连接状态 |
| 输出块丢弃隐藏命令结果 | `TerminalOutputBatcher.cs:53-58`（R004） | 大量输出 | 符合：结果/提示符被丢弃看不到 | 可构造（输出洪峰） | **不能排除** | 丢弃计数、最近渲染提交时间 |
| WebView2 崩溃导致无渲染 | 无 ProcessFailed（R005） | 渲染进程崩溃 | 符合：输入显示后崩溃，Enter 无响应 | 需 kill 渲染进程 | **不能排除** | WebView2 健康状态 |

### I. 已排除 / 基本排除因素

| 因素 | 排除依据 | 排除程度 |
| --- | --- | --- |
| 命令框「静默空串」导致无响应 | S4 已修复：`ExecAsync` 失败/空结果写日志并返回明确错误前缀，命令框只有真正入队/写入成功才清空（`MainWindow.cs:1612-1621`） | 已排除（命令框路径） |
| 辅助命令失败拖垮主终端 | `ExecAsync` 独立通道 + 超时 + 单飞；失败不走静默空串 | 部分排除（见 R013 共享 SshClient 残留风险） |

### J. 尚未排除因素

- **远端正常等待**：命令本身长时间运行、Ctrl-S 流控暂停、服务端慢响应——属正常行为，须用「最近输入事件时间」「最近输出读取时间」区分。
- **Enter 字符本身**：xterm.js `onData` 对 Enter 发送 `\r`（需实机抓包确认桥消息），命令框 Enter 走 `SendCurrentCommand`（L1592）。
- **IME 组合输入**：Enter 用于确认输入法候选时可能未作为命令提交。

---

## K. 最小复现方案（建议，本轮未执行）

| 场景 | 环境 | 步骤 | 观测点 |
| --- | --- | --- | --- |
| 输入队列背压 | 隔离测试工程（不连真实服务器） | 用 TestDouble 替换 `_writeBytes` 为可控 gate，阻塞后连续 `EnqueueInput` | 队列深度、内存、恢复后是否批量写出历史输入 |
| 输出洪峰丢弃 | 单元测试 + xterm 屏幕比对 | 注入带光标/颜色控制序列的大输出，触发 2MiB 上限 | 丢弃计数、最终屏幕状态一致性 |
| WebView2 进程异常 | 隔离 GUI + 本地 sshd（如可用） | 连接后 kill msedgewebview2 渲染进程 | UI 状态、是否报错/恢复、桥健康 |
| 半开连接 | 隔离网络故障注入 | 建立连接后单方面断开网络 30–120s | 多久标记断开、输入是否有反馈 |
| 焦点恢复 | Windows GUI 实机 | 打开多标签，切换后直接打字，观察是否需手动点击终端 | 按键是否进入 xterm |

## L. 后续验证计划

1. **NRP-1 优先落地最小诊断指标**（Session ID、Epoch、最近输入/入队/写入/读取/渲染时间、输入/输出队列深度、丢弃计数、活跃后台任务、WebView2 健康、最近异常），全部按 Session/Epoch 关联，禁止记录命令正文与凭据。
2. 在 NRP-5 用故障注入分别验证 A/B 故障树每个分支，逐条把「不能排除」收敛为「已确认」或「已排除」。
- 每个分支验证后回填本文 C/H 表的「当前能否排除」列，并同步 RISK_REGISTER 的证据状态。
3. 优先验证高价值候选：焦点/切标签（A）、入队即成功（B）、同步写阻塞（A/B）、WebView2 崩溃（A/B）、输出丢弃（A/B）。

## M. 结论（NRP-0R 修订后）

- **是否复现**：否。两类故障均未形成稳定复现条件，NRP-0 与 NRP-0R 均未复现。
- **是否确认根因**：否。**未认定任何单一组件为用户实际故障的根因**；下列缺陷与候选均不得表述为已确认根因。
- **已确认的相关缺陷（Code-Confirmed，源码层面）**：R001/R002/R003/R004/R005/R007/R012（见 RISK_REGISTER），均为「可能促成 A/B 的结构性缺陷」。其中 R006（反射 resize）经 NRP-0R 核查在当前版本字段与方法签名存在且有公开 API 替代；**尚无证据证明 R006 是 A/B 故障根因**，反射目标存在也不代表运行期调用必然成功。
- **新增候选（Suspected）**：R016 焦点与输入路由——切标签后未显式恢复 xterm 焦点、命令框发送后焦点停留输入框；有 Tabby 显式焦点联动作为对照，但未复现、未确认因果。
- **最值得优先验证的候选原因**：A 类——焦点/输入路由（R016/E1）、WebView2 渲染进程崩溃无感知（R005/E2）、同步写阻塞（R002/E4-E5）；B 类——入队即成功（R003/F2）、同步写阻塞/半开连接（R002/R007/F3）、输出块丢弃（R004/F6）。
- **当前无法排除的原因**：焦点、WebView2 进程崩溃、半开连接、输出丢弃、远端无回显输入、IME 组合输入、正常远端等待/流控。
- **底层限制（NRP-0R 新证据）**：SSH.NET 2026.0.1 的 `ShellStream.Read` 为 `Monitor.Wait` 无超时（ShellStream.cs:793-796），`WriteAsync` 内部依赖基类 `Stream.FlushAsync`（同步 `Flush` 包装，不响应取消），`Channel.SendData` 在远端窗口为 0 时 `WaitOnHandle`（受 `ConnectionInfo.Timeout` 约束）。因此「真正取消底层 I/O」在该版本无公开 API 支持，须在设计层用隔离/代次废弃而非形式上的异步封装掩盖（详见 GAP_ANALYSIS）。
- **后续诊断与复现建议**：先完成 NRP-1 最小诊断指标（含焦点状态、Event/Session/Page Epoch 与输入→写入→渲染时序），在 NRP-1B 建立整改前基线；再在隔离环境做故障注入；每类故障至少 20 次受控尝试建立复现率；未执行/环境受限项不得标通过。

---

## N. 第二轮补充修订：故障树的证据边界

- **WebView2 分支（B2/B9）扩展**：NexShell 每标签独立 WebView2，但共享 `_sharedEnv`。官方进程模型与事件契约确认：browser process 失败会影响同一 environment 配置的**所有标签**，全部控件关闭且必须重建；renderer 失败只影响该控件；GPU/Utility 进程事件可跨标签重复触发。因此 A 类「多标签同时无回显」应优先检查 browser process 故障，而非逐标签独立推断。`RenderProcessUnresponsive` 会周期性重复，不能自动 Reload 代替用户决策。SDK `1.0.3065.39` 不是实际 Runtime 版本。
- **输出丢弃分支（B8/E8、C6/F6）扩展**：暂停 NexShell 读泵不会让 SSH.NET 停止收数据——`_readBuffer` 继续增长，WINDOW_ADJUST 在协议收包时已发出。大量输出时「界面不更新」既可能是本地丢弃/渲染积压，也可能是内部缓冲增长，当前诊断只能区分本地队列/丢弃与提交状态，**不能证明远端是否减速**。
- **写入阻塞分支（B5/E5、C3/F3）扩展**：SSH.NET `ConnectAsync(CancellationToken)` 存在但部分可取消；`ShellStream.Read` 无 token；远端窗口为 0 时 `SendData` 受 `ConnectionInfo.Timeout` 约束的同步等待；关闭 socket/ShellStream 可间接解除阻塞。故障注入必须分别观测「逻辑取消」「I/O 退出」「资源释放」，不得只看 token 是否置位。
- **Tabby 对照边界**：其 `FlowControl` 只节流前端渲染，`output$` 订阅未 await，未传播到 SSH 生产端；Promise 链仅保证写入顺序。不得据此推断 NexShell 放弃 ACK 也能自然获得背压。
- **xterm.js 版本已确认**：本地 bundle 与 `@xterm/xterm@6.0.0` 发布文件字节一致，`write(data, callback)` API 可用；但本项目当前未使用 callback，因此**前端解析进度目前不可观测**，属 NRP-1 已知限制（见 `NRP_01_DIAGNOSTICS_DESIGN.md`）。
- **结论不变**：A/B 均未复现、未确认根因；上述均为结构性候选与证据边界修订，不得表述为已确认的用户故障原因。
