# NRP-0 核心架构可靠性审计报告

## 1. 审计基线

| 项目 | 值 |
| --- | --- |
| 项目 / 仓库 | NexShell / `ssh://git@ssh.github.com:443/miozen/nexshell.git` |
| 审计分支 | `dev`（tracking `origin/dev`） |
| HEAD Commit | `0c62b87cc68b8c17d9ef423dc5a61c02b81f2312`（2026-12-17 `fix(ui): show host group and format monitor memory units`） |
| 工作区状态 | CLEAN（`git status --short` 无输出，无未提交修改需保留） |
| 目标框架 | `net10.0-windows` / WPF / win-x64 |
| 运行依赖 | .NET SDK `10.0.405`（本轮实测） |
| 技术栈 | C# / WPF / WebView2 `1.0.3065.39` / xterm.js（本地 `win/web/`）/ SSH.NET `2026.0.1` / 系统 OpenSSH（回退） |
| 测试框架 | xUnit（`win/tests/NexShell.Tests.csproj`） |

> **修订记录**：NRP-0 初版 → NRP-0R 对照审查修订 → 2026-12-17 第二轮补充修订。本表记录的是**审计时基线**；后续文档修订不改变该 Commit 与历史审计证据。风险统计按第二轮口径统一为未关闭 15 / Suspected 3，R006 表述按 `NRP_00R_REFERENCE_INDEX.md` 7.2 修正。

## 2. 审计范围与方法

方法：**定向审计**（入口定位 → 调用链追踪 → 风险识别 → 证据核验）。禁止无目的全仓扫描与全量源码读取；仅在发现调用关系或风险证据时扩大对应读取范围。

实际读取的文件（按审计模块）：

| 模块 | 文件 |
| --- | --- |
| 核心会话 | `win/TerminalSession.cs`（2103 行，分段定向读取约 1200 行覆盖连接/读写/桥/生命周期） |
| 终端管线 | `win/Terminal/TerminalSerialWriter.cs`、`TerminalOutputBatcher.cs`、`ConnectionLifecycle.cs`、`OpenSshFallbackPolicy.cs` |
| WebView2 桥 | `win/web/terminal.html` |
| SSH 安全 | `win/Store/SshHostKeyGuard.cs`、`win/Proxy/ProxyPolicy.cs` |
| 日志/任务 | `win/Logging/Log.cs`、`win/Store/AsyncTaskObserver.cs` |
| 主程序编排 | `win/MainWindow.xaml.cs`（2839 行，定向读取初始化/命令框/标签切换/监控/关闭等区间） |
| SFTP 安全 | `win/Sftp/RemoteFileOverwrite.cs`、`RemoteFs/RemoteFsAtomicStore.cs`、`SftpConnectionEpoch.cs`、`RemoteDirectoryRefreshCoordinator.cs` |
| 测试 | `TerminalStabilityTests.cs`、`ConnectionLifecycleTests.cs`、`R4ReliabilityTests.cs`、`SshNetUpgradeTests.cs` |
| 文档/配置 | `AGENTS.md`、`docs/ARCHITECTURE.md`、`DECISIONS.md`、`CURRENT_PLAN.md`、`HANDOFF.md`、`win/NexShell.csproj` |

未读取：UI 样式、图标、资源文件及与本专项无关模块的全部文件（遵守禁止事项）。

## 3. 各模块审计结论

### 3.1 核心架构及职责边界
- 每标签独立 `TerminalSession` + 独立 WebView2 + 独立 SSH 连接，会话隔离清晰；`SessionId`/`HostEntry.Id` 用于命令定向，无全局会话共享导致串扰的证据。
- **TerminalSession 职责过度集中**（2103 行，涵盖 WebView2/连接/读泵/桥/写入/输出/主题/SFTP 工厂/ExecAsync/resize/生命周期共 8 类职责），但已抽出 4 个协作类（SerialWriter/OutputBatcher/Lifecycle/FallbackPolicy），不属于「无依据的整体重写」情形，建议局部职责拆分。
- 三套读泵（SSH.NET/本机/OpenSSH）重复实现「UTF-8 跨块解码 + ANSI 完整性提取 + 高亮装饰」，行为一致性依赖人工同步，属维护风险。
- 无跨层访问私有实现（除 `_channel` 反射，见 NRP-R006）。

### 3.2 SSH 连接引擎
- TCP/DNS/握手/认证路径清晰：DNS 500ms 快解析、私钥优先+密码+keyboard-interactive 兜底、Host Key 通过 `SshHostKeyGuard` 校验（known_hosts + trust-new）、代理策略严格拒绝 ssh-jump/静默直连。
- 回退逻辑（D-005）为**安全回退**：FIDO2/私钥不支持/算法不匹配 → 系统 OpenSSH，保留 `accept-new`，不关闭主机密钥校验；代理路径 `EnsureOpenSshSupported` 明确拒绝。
- KeepAlive 30s（SSH.NET + OpenSSH ServerAliveInterval）；无应用层半开检测（NRP-R007 Suspected）。
- **反射 `_channel`** 依赖私有实现（NRP-R006 Code-Confirmed）。SSH.NET 2026.0.1 固定版本源码已核实 `_channel` 字段与 `SendWindowChangeRequest` 签名存在，且有公开 `ChangeWindowSize()` 替代；运行期调用是否成功仍待 NRP-1B 验证，**尚无证据证明 R006 是 A/B 故障根因**。
- 连接取消依赖第三方库同步 `Connect()`，仅在关键节点 `ThrowIfStale`（NRP-R008 P2）。

### 3.3 终端输入输出管线（最高优先级）
- 调用链完整：`onData` → 桥 → `WriteInput` → 无界队列 → 后台同步写 → 远端 → 读泵 → 2MiB 合批 → Dispatcher → `term.write`。
- 已确认 4 项 P1 缺陷：输入队列无界（R001）、同步写阻塞 worker 与 resize（R002）、入队即成功语义（R003）、输出块丢弃破坏状态连续性（R004）。
- 已有改进（相比历史）：写入移出 UI 线程、写失败回调上报、ready 握手与 pending 消息暂存、UTF-8/ANSI 跨块处理。
- 运行期 WebView2 无健康监测（R005 P1）。

### 3.4 会话生命周期与并发
- `ConnectionLifecycle`（代次 + token + `SyncRoot`）设计合理，连接中关闭/断开重连竞态有明确防护，且有并发单元测试覆盖。
- `MainWindow._sessionLifecycleGate` 串行化断开/重连/关标签；`PollMonitor` 单飞 + 防抖 + 超时。
- 薄弱点：SerialWriter.Dispose 不等待 worker（R010）、不 Join 读线程（R011）导致释放完成无明确判定依据。

### 3.5 SFTP/SCP 与文件安全
- 历史 R1/W2 整改**已核验生效**（R014 Resolved）：临时文件 + 字节数校验 + 权限同步 + 原子替换/备份回滚；会话/连接/目录三重启校验；编辑器保存会话绑定校验。
- 剩余：SCP 后端 `.GetAwaiter().GetResult()` 同步桥接可能阻塞（R015 P2）。

### 3.6 辅助功能隔离
- 监控/系统信息/工具/补全/打包/W4c 均复用同一 SshClient 的独立命令通道；有超时、单飞、并发上限（3）等保护。共享本身属正常设计，缺少通道失败隔离/熔断构成 Suspected 风险（R013），验证前不建议默认改为独立 SSH 连接。

### 3.7 诊断、异常处理与安全
- 日志按天归档 + 运行时滚动；`AsyncTaskObserver` 统一观测 fire-and-forget 任务；无空 catch 大规模吞错（多为结释放阶段的防御性 catch）。
- **诊断能力不足以定位 A/B 故障**（R012 P1）：缺 Session/Epoch 关联与关键时序/队列/丢弃/健康指标。
- 安全：Host Key 校验、凭据 DPAPI、凭据不写日志/主机 JSON、代理拒绝静默直连均核验为有效保护。

### 3.8 测试体系
- 测试以纯逻辑/隔离集成为主；真实 SSH/sshd/代理/旧算法回环为 Environment-Limited（本机与 WSL 无 Docker/openssh-server）。详见 TEST_MATRIX。

## 4. 风险分布

未关闭 15 项 = P1 7（R001/002/003/004/005/007/012）+ P2 8（R006/008/009/010/011/013/015/R016）；另有 Resolved 核验项 1（R014，不计入未关闭）。P0 = 0，P3 = 0。证据状态：Code-Confirmed 12、Suspected 3（R007/R013/R016）、Reproduced 0。完整台账见 `NRP_00_RISK_REGISTER.md`。

## 5. 当前架构可靠性评价

| 维度 | 评价 | 依据 |
| --- | --- | --- |
| SSH 连接可靠性 | 基本可靠 | 路径清晰、回退安全、HostKey/代理约束到位；半开检测与反射 resize 待验证 |
| 终端输入输出可靠性 | **存在明确风险** | 4 项 P1 已确认于输入队列/写语义/输出丢弃/桥健康 |
| 会话生命周期 | 基本可靠 | 代次闸门 + 生命周期门；释放判定不明确 |
| 并发及资源管理 | 基本可靠 | 单飞/防抖/并发上限；writer dispose 竞态待处理 |
| 文件操作安全性 | 可靠 | 历史整改核验生效，三后端对等、原子写回与回滚已确认 |
| 辅助功能隔离 | 存在明确风险 | 共享 SshClient，缺通道失败隔离（Suspected，待验证） |
| 故障诊断能力 | **存在明确风险** | 缺定位 A/B 所需最小指标集 |
| 测试体系完整性 | **证据不足** | 真实协议/GUI/故障注入覆盖不足，多为逻辑级 |

## 6. 已有保护措施（本轮确认，不重复整改）

- 写入移出 UI 线程（WIN-BUG-026）；写失败回调上报（S4）；命令框仅入队/写成功才清空。
- WebView2 ready 握手 + 超时 + 清锁重试；pending 消息暂存与 ready 后冲刷。
- ConnectionLifecycle 代次闸门 + SyncRoot 发布互斥；`_sessionLifecycleGate` 串行化关闭/重连。
- SFTP 原子写回、字节数校验、三重启校验、编辑器保存会话绑定（R1/W2/D-011）。
- HostKey 校验、DPAPI 凭据保护、代理拒绝静默直连（WIN-BUG-012A/013A）。
- `AsyncTaskObserver` 消除 CS4014 与 UnobservedTaskException。

## 7. 审计限制

- 未连接任何真实生产服务器；未使用真实凭据。
- 无实时 sshd / 代理 / 旧算法回环环境（Environment-Limited）。
- WebView2 运行期进程崩溃、A/B 故障均未实机复现。
- SSH.NET 2026.0.1 的 `_channel` 私有字段有效性未做程序集反射核验。
- 输入法/组合输入、Ctrl-S 流控等需实机交互场景未覆盖。
- 本轮定向测试仅覆盖与风险直接相关的逻辑级测试，未运行全量构建/压力测试。

## 8. 总体结论

NexShell 的**连接与文件传输安全边界**（HostKey、代理约束、SFTP 原子写回）经过历史整改后较为扎实；**会话生命周期的代次控制**设计合理。**主要可靠性风险集中在终端输入输出管线**：输入队列无界、同步写阻塞、入队即成功语义、输出块静默丢弃四项 P1 缺陷构成 A/B 类故障的 plausible 结构基础，但**均未被本轮复现或确认为根因**。**诊断能力不足**是阻碍故障收敛的关键短板，应作为 NRP-1 首要目标。

建议：**先建诊断（NRP-1），再整治管线（NRP-2），以故障注入验证（NRP-5）闭环**，不推荐以整体重写或技术栈替换作为整改路径。

状态：**NRP-0 — Audit Completed / Pending User Review**。NRP-0 完成不代表达到稳定版标准，未自动进入 NRP-1。
