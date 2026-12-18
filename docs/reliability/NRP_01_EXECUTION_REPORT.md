# NRP-1 执行报告：基础诊断体系建设

- **执行状态**：`NRP-1 — Diagnostics Implemented / Pending User Review`
- **执行日期**：2026-12-17
- **基线**：分支 `dev`，HEAD `0c62b87cc68b8c17d9ef423dc5a61c02b81f2312`
- **工作区**：未提交、未推送；保留本轮文档与代码改动。
- **前置关口**：任务 A（NRP-0R 补充修订）已完成并通过内部一致性检查后，才开始任务 B。

## 1. 执行范围

### 已完成

- 新增 `win/Diagnostics/` 三个诊断文件：模型、单会话状态、快照写入。
- 在 `TerminalSerialWriter`、`TerminalOutputBatcher`、`ConnectionLifecycle` 中增加轻量观测，不改变队列容量、FIFO、丢弃策略或代次语义。
- 在 `TerminalSession` 中完成连接、输入、输出、WebView2、页面桥、焦点与生命周期埋点。
- 在 `MainWindow` 中新增「帮助 → 生成诊断快照…」入口，并记录命令发送、标签切换与输入目标不一致观察。
- 在 `win/web/terminal.html` 中增加 xterm.js 解析回调聚合计数；不参与 ACK、不参与输出调度、不传输正文。
- 新增 9 项诊断单元测试，并链接诊断源文件到测试工程。
- 新增三份 NRP-1 文档并更新计划/接力/索引。

### 未执行 / 明确不在范围

- NRP-1B 隔离 SSH 环境搭建与整改前基线。
- NRP-2～NRP-7。
- 有界输入队列、ACK 流控、输出丢弃策略修改、Resize 替换、新连接状态机、取消/释放/重连机制、WebView2 自动恢复、焦点行为修改。
- SFTP/SCP 重构、HostKey 策略修改、遥测、版本号修改、发布、合并 main、commit/push。
- 未连接真实生产服务器，未读取或使用真实凭据。

## 2. 具体代码变化

| 文件 | 变化 |
| --- | --- |
| `win/Diagnostics/DiagnosticModel.cs` | 新增诊断后端/输入来源/固定计数器、事件记录、固定容量环、单调时钟、脱敏工具 |
| `win/Diagnostics/SessionDiagnostics.cs` | 单会话计数器、关联 ID、Epoch 推进、详细事件开关、快照生成 |
| `win/Diagnostics/DiagnosticSnapshot.cs` | 快照模型、本地 JSON 写入、最多保留 5 份；增加测试用可注入目录参数 |
| `win/Terminal/TerminalSerialWriter.cs` | 入队/字节/队列峰值、写入开始/完成/失败、resize、worker 退出观测 |
| `win/Terminal/TerminalOutputBatcher.cs` | 输出入队、合批、丢弃块/字节、队列峰值观测 |
| `win/Terminal/ConnectionLifecycle.cs` | 新增只读 `Epoch` 属性 |
| `win/TerminalSession.cs` | 会话诊断字段、快照/前端计数采集、连接/读泵/桥/焦点/生命周期/WebView2 埋点 |
| `win/MainWindow.xaml.cs` | 快照菜单入口、命令发送/标签切换观测、输入目标判断接口 |
| `win/web/terminal.html` | `term.write` callback 计数与 `window.pixDiagSnapshot()` |
| `win/tests/NexShell.Tests.csproj` | 链接新增诊断源文件 |
| `win/tests/DiagnosticsTests.cs` | 新增 9 项诊断单元测试 |

## 3. 验证结果

### 3.1 自动化测试

命令：

```bash
dotnet test win/tests/NexShell.Tests.csproj --configuration Release --nologo
```

结果：

```text
已通过! - 失败: 0，通过: 125，已跳过: 0，总计: 125，持续时间: 999 ms
```

最终复核再次执行：

```text
已通过! - 失败: 0，通过: 125，已跳过: 0，总计: 125，持续时间: 776 ms
```

新增测试覆盖：

- 固定容量事件环按时间顺序保留最新事件。
- 并发计数器与峰值 CAS 不回退。
- 快照携带 Session/Connection/Page Epoch 与 Backend。
- 详细事件默认关闭。
- 脱敏与异常摘要不泄露邮箱、IP、长 token 和引号内容。
- 单调时钟耗时为正。
- 串行写入器输入入队和写完成计数。
- 输出合批器丢弃块/字节与队列峰值。
- 生命周期 Epoch 与旧尝试失效。
- 快照写入 JSON、最多保留 5 份。

### 3.2 生产构建

命令：

```bash
dotnet build win/NexShell.csproj --configuration Release --framework net10.0-windows --runtime win-x64 --nologo
```

构建配置：`Release / net10.0-windows / win-x64`。

首次构建失败并已修复：

1. `CoreWebView2ProcessFailedKind` 枚举名应为 `RenderProcessUnresponsive`，不是 `RendererUnresponsive`。
2. `Enum.ToString(IFormatProvider)` 已过时，改为无参 `ToString()`。

最终构建结果：

```text
NexShell -> d:\20_Projects\pixshell\win\bin\Release\net10.0-windows\win-x64\NexShell.dll
已成功生成。
0 个警告
0 个错误
已用时间 00:00:03.01
```

可执行文件完整路径：

```text
D:\20_Projects\pixshell\win\bin\Release\net10.0-windows\win-x64\NexShell.exe
```

### 3.3 差异与格式

```bash
git diff --check
```

结果：通过。Git 仅提示既有 CRLF/LF 归一化警告，无空白错误。

### 3.4 运行状态

- 本轮未启动 GUI 程序，未执行人工 GUI 冒烟。
- 当前没有“正在运行且为最新构建版本”的 NexShell 实例；如需人工验证，应从上述 exe 路径启动最新构建。
- 未执行真实 SSH 服务器连接或 A/B 故障复现。

## 4. 测试覆盖分类

| 分类 | 覆盖内容 | 状态 |
| --- | --- | --- |
| 自动化单元测试 | 诊断模型、脱敏、计数、队列/合批观测、快照写入、生命周期 Epoch | `Passed`，125/125 |
| 自动化构建 | Release / net10.0-windows / win-x64 | `Passed`，0/0 |
| 静态差异检查 | `git diff --check` | `Passed` |
| 隔离集成测试 | WSL sshd、真实协议往返、故障注入 | `Not Executed / NRP-1B` |
| 人工 GUI 冒烟 | 快照菜单、详细事件开关、A/B 复现 | `Not Executed` |
| 真实生产服务器 | 禁止使用 | `Not Applicable` |

## 5. 决策合规

- D-NRP-14：输入状态语义是后续契约；NRP-1 只记录入队/写入/失败/Unknown，不引入状态机。
- D-NRP-15：取消与释放四层次仍为契约；本轮只把生命周期观测为 `Active/Closing/Quarantined/Unknown`，不宣称 `Released`。
- D-NRP-16：仅订阅 WebView2 `ProcessFailed` 观测，不做恢复。
- D-NRP-17：Windows + WSL 隔离测试环境仅保留决策与计划，未搭建。
- D-NRP-18：R016 只增加输入目标不一致观察，不预设为 A/B 根因。
- D-NRP-19：T19～T27 已登记在测试矩阵；NRP-1 未执行其中需要 NRP-1B 的项。

## 6. 已知限制与风险

- A/B 故障本轮未复现，不能据此判定根因或宣布解决。
- `InputQueueDepth` 仍是无界队列的当前深度；NRP-1 不改变容量，也不提供溢出保护。
- `OutputDroppedBytes` 仍来自既有“丢弃最旧块”策略；NRP-1 只让它可见。
- `BrowserVersionString` 读取失败时快照显示「未读取」，不把 SDK 版本冒充 Runtime。
- 事件环容量 256，超出后覆盖最旧事件；快照保留 5 份，超出后删除最旧文件。
- 详细事件关闭时无法从快照看到逐次输入输出事件，只能看到聚合计数。

## 7. 最终状态

- **NRP-0**：有条件通过，审计文档保留。
- **NRP-0R**：补充修订完成，等待用户复核。
- **NRP-1**：诊断体系已实现，自动化验证通过，等待用户审阅。
- **NRP-1B**：待执行，本轮未搭建环境。
- **NRP-2～NRP-7**：未执行。

## 8. 唯一 Next Action

等待用户审阅 `docs/reliability/NRP_01_*` 和本轮诊断实现；如批准进入 NRP-1B，再按 D-NRP-17 搭建 Windows + WSL 隔离 SSH 环境并采集整改前基线。在此之前不得进入 NRP-1B 或任何后续整改阶段。
