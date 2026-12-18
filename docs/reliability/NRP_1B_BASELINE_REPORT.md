# NRP-1B 整改前基线报告

- 状态：**BASELINE NOT COLLECTED（隔离环境已就绪；GUI 采集待用户执行）**
- 关联决策：D-NRP-23（授权采集）、D-NRP-25（停止与审阅门禁）
- 基线：`dev` @ `0c62b87cc68b8c17d9ef423dc5a61c02b81f2312`（2026-12-17）
- 证据原则：不预设 A/B 故障根因；未执行的测试不得标记为通过；历史证据不充当本轮结果。

## 1 结论摘要

**隔离测试环境已就绪并通过回环自检**：用户在外部 PowerShell 执行 `-Action rebuild` 得到 `NRP1B_SMOKE_OK`（详见执行报告第 9 节），账户 `nrp1b_test`、端口 `127.0.0.1:22222`、专用密钥认证均验证正常，系统 sshd(22) 未受影响。

但本轮**仍未采集到任何整改前实测基线**：隔离环境只是基线采集的前提，实际基线需要在 NexShell GUI 中由用户操作采集（连接、输入/输出、Resize、标签切换、故障注入、WebView2 进程故障、三后端对照等），而本会话无桌面控制能力、无法驱动 GUI。因此测试矩阵中依赖 NRP-1B 的用例（T19/T20/T21/T23/T25/T26/T27）仍全部为 `Not Executed / Pending GUI`；依赖 NRP-2 实现的 T22/T24 本就不在本阶段范围。

本报告保留完整的采集项定义、执行状态、证据等级与 NRP-2 方案建议，作为 GUI 采集清单与对照框架。**当前所有"建议"均为基于 NRP-0/0R 源码与文档证据的工程判断，不是实测结论；隔离环境自检通过不构成任何基线测试结果。**

## 2 基线采集项与执行状态

字段沿用测试矩阵第 8.3 节模板。证据等级：`Code-Confirmed`（源码确认）、`Suspected`（推断）、`Observed`（用户执行/实测）、`Not Executed`（未执行）。隔离环境本身已就绪（`NRP1B_SMOKE_OK`，`Observed`），但下表的**基线结果**仍未采集——二者不可混淆。

| 用例 | 基线主题 | 关键观测 | 本轮状态 | 证据等级 |
| --- | --- | --- | --- | --- |
| T19 | SSH.NET 接收窗口/内部缓冲/背压 | Channel 窗口、`_readBuffer` 增长、输出队列/丢弃、远端减速映射 | Not Executed（待 GUI） | 无实测；源码侧已有 Code-Confirmed 结论，见第 3 节 |
| T20 | 阻塞读写终止、连接取消、资源回收 | 逻辑取消/I/O 退出/资源释放三时间线、残留任务 | Not Executed（待 GUI） | 无实测 |
| T21 | 异常重连资源趋势 | 内存/线程/句柄趋势、旧 Epoch 回调污染 | Not Executed（待 GUI） | 无实测 |
| T23 | WebView2 进程故障与终端失同步 | ProcessFailed 类型、Bridge ready、Page Epoch、xterm/SSH 状态 | Not Executed（待 GUI） | 无实测 |
| T25 | 输出洪峰下 Ctrl+C 传递 | 输入入队/写入时间、输出积压、响应延迟 | Not Executed（待 GUI） | 无实测 |
| T26 | 多标签共享 WebView2 环境影响 | 各标签 ProcessFailed 事件、控件存活、事件重复 | Not Executed（待 GUI） | 无实测 |
| T27 | 三后端行为差异 | SSH.NET/OpenSSH/本地 Shell 的队列/写/读/丢弃/生命周期指标 | Not Executed（待 GUI） | 无实测 |
| 常规 | 正常连接/IO/Resize/标签切换/连接释放 | 诊断快照计数、代次隔离、焦点观测 | Not Executed（GUI 冒烟未做） | 无实测 |
| 环境自检 | 隔离 sshd 认证与命令回环 | 专用密钥认证、`echo`/`id`/`uptime` | **Passed** | **Observed**（`NRP1B_SMOKE_OK`，用户执行） |

诊断运行验收（D-NRP-22 首个检查关口）：快照、计数准确性、代次隔离、焦点观测、隐私脱敏、诊断性能、WebView2 无响应时 C# 侧诊断获取——**均未做运行验收**；自动化单元层已在 NRP-1 通过 125/125，但不替代运行验收。

## 3 已有的非实测证据（来自 NRP-0/0R，保留不重复审计）

以下为源码/文档层已确认结论，作为基线对照的理论参照，**不是本轮实测**：

- SSH.NET 2026.0.1：`ShellStream.Read` 为无 token 的 `Monitor.Wait`；`WriteAsync` 依赖基类同步 Flush；`Channel.SendData` 远端窗口为 0 时等待 WINDOW_ADJUST，受 `ConnectionInfo.Timeout` 约束。token 不能真正中断底层阻塞 I/O。
- WINDOW_ADJUST 在协议层收到 SSH_MSG_CHANNEL_DATA 时发出，不等应用层消费；暂停应用层 Read 只会增长 `ShellStream._readBuffer`，不形成端到端背压。
- 本地 xterm.js 为 6.0.0；`write(data, callback)` 的 callback 表示解析完成，不代表绘制/用户可见/远端执行。
- Tabby FlowControl（commit `4f0654d`）128KB 阈值、高低水位，仅节流前端渲染，未传播到 SSH 后端。
- WebView2 SDK（`1.0.3065.39`）≠ Runtime；`ProcessFailed` 影响范围依 Kind 而定，Reload 成功不等于终端状态恢复。

证据等级：以上均为 `Code-Confirmed`（固定 Commit / 官方文档），未经本轮实机验证或反证。

## 4 故障前/中/后快照采集框架（待执行）

每类故障至少采集三份快照，均通过 GUI「帮助 → 生成诊断快照…」或等效入口触发，写入 `%APPDATA%\NexShell\diagnostics`（最多 5 份）：

1. **故障前**：会话稳定、计数清零后的基线快照（Session/Connection/Page Epoch、后端类型、初始计数）。
2. **故障中**：注入进行中的快照（队列深度、写入/丢弃计数、ProcessFailed 事件、失同步标记）。
3. **故障后**：清理/恢复后的快照（资源状态、生命周期标记、是否误标 Released、残留计数）。

快照只含聚合计数与脱敏事件，不含命令正文、键盘输入、终端输出正文或凭据。

## 5 NRP-2 技术方案建议（讨论稿，未实施）

> 以下建议基于第 3 节源码证据。因缺少 NRP-1B 实测基线，均为**待实验验证的方案方向**，不构成已定案的技术决策，不得据此提前实施 NRP-2/3。

### 5.1 输出流控（R004）
- 方向：端到端 ACK 消费确认（D-NRP-13）。但 XTERM 消费确认（解析回调）与"用户可见/远端减速"是不同层次；ACK 只能可靠表达前端解析进度。
- 前置：T19 必须先在隔离 sshd 上确认 SSH.NET 接收窗口/`_readBuffer` 的真实增长曲线。若积压仅从 NexShell 队列转移到 SSH.NET 内部缓冲，单纯 ACK 不解决端到端背压，需要额外的上游节流（如读泵速率门控 + 窗口协调）。
- 建议：把"本地队列水位""SSH.NET 内部缓冲""远端生产速率"作为三个独立指标分别采集，再决定 ACK 水位与是否引入读泵节流。

### 5.2 输入可靠性（R002）
- 采用输入六状态语义（D-NRP-14）：Pending/Writing/Written/Failed/Unknown/Cancelled；Unknown 禁止自动重发。
- `EnqueueInput` 成功仅表示入队；需区分入队/底层写入/远端执行。NRP-2 应让命令框的清空/历史只在 `Written` 后进行，`Unknown` 保持可感知但不重发。

### 5.3 取消与资源释放（R002/R008/R010）
- 遵守四层次契约（D-NRP-15）：逻辑取消、资源隔离、底层 I/O 终止、物理资源释放。
- 因 token 不能中断 SSH.NET 阻塞 I/O，底层终止可能需要受控的通道/socket 关闭；T20 必须先实测 `Dispose`/socket shutdown 是否能让阻塞 I/O 退出，再决定是否引入资源隔离层。禁止仅凭 `Task.WhenAny` 表面超时标记 Released。

### 5.4 WebView2 故障恢复（R005）
- 五层恢复契约（D-NRP-16）：进程/Bridge/xterm/SSH/终端状态同步。NRP-2/3 不做自动恢复；按 ProcessFailed Kind 分级，无法证明状态同步则标记失同步交由用户处理，禁止自动发送 clear/reset。

### 5.5 待实验决定的开放问题
- ACK 水位阈值：必须来自 T19 实测曲线，不用理论值。
- 读泵暂停是否能形成可观测背压：T19 实测确认或反证。
- 底层 I/O 终止机制是否可靠：T20 实测决定。
- 资源阈值（T21）：由 NRP-1B 基线确定，当前不设具体数值。

## 6 风险台账影响

本轮未采集新证据，风险台账统计不变：未关闭 15（P1 7 + P2 8），Resolved 1；Code-Confirmed 12 / Suspected 3（R007/R013/R016）/ Reproduced 0。R016 保持 P2/Suspected，未因本轮升级或降级。A/B 故障仍未复现、根因未确认。
