# NexShell 决策台账

状态含义：**Proposed** 待确认，**Accepted** 已确认并应遵守，**Superseded** 已被后续决策替代。这里记录稳定且影响开发方式的决策；实现细节以引用的源码或详细文档为准。

## D-001：Repository-driven Handoff 核心文档

- 状态：**Accepted**（2026-10-12）
- 决策：以 `AGENTS.md`、`docs/ARCHITECTURE.md`、`docs/DECISIONS.md`、`docs/CURRENT_PLAN.md`、`docs/HANDOFF.md` 作为 AI 协作的统一恢复入口；Git 是跨机器同步的唯一可靠事实来源。
- 理由：支持新会话、上下文压缩和多电脑接力，避免依赖聊天历史或重复审计。
- 依据：[AGENTS.md](../AGENTS.md)。

## D-002：双原生单仓库

- 状态：**Superseded**（由 D-018 取代；macOS 端已移除）
- 决策：macOS 使用 AppKit/SwiftTerm/SwiftNIO，Windows 使用 WPF/WebView2/xterm.js/SSH.NET；两端独立实现但对齐核心模型、布局和桥契约。
- 理由：保留平台原生集成和 SSH 实现选择，同时维持用户工作流一致。
- 依据：[mac/Package.swift](../mac/Package.swift)、[win/NexShell.csproj](../win/NexShell.csproj)、[mac/docs/LAYOUT-PARITY.md](../mac/docs/LAYOUT-PARITY.md)。

## D-003：本地优先、无服务端数据库

- 状态：**Accepted**
- 决策：主机与应用数据保存在本机；密码不进入 hosts JSON，使用平台安全存储保护。WebDAV 仅是可选备份渠道。
- 理由：SSH 客户端需要离线可用，并减少集中式服务依赖与敏感数据暴露面。
- 依据：[mac/Sources/NexShell/Store/HostStore.swift](../mac/Sources/NexShell/Store/HostStore.swift)、[mac/Sources/NexShell/Store/Keychain.swift](../mac/Sources/NexShell/Store/Keychain.swift)、[win/Storage.cs](../win/Storage.cs)。

## D-004：本机 Agent 桥与 GUI 会话隔离

- 状态：**Superseded**（由 D-018 取代；Agent 桥整层已移除，GUI 会话隔离仍由每标签独立会话保证）
- 决策：CLI/MCP 经 token 保护的回环 HTTP 桥调用无头会话池；不得复用、抢占或在 GUI 中隐式创建用户标签会话。
- 理由：自动化并发、断线重连与用户交互彼此隔离，避免 Agent 影响可见工作区。
- 依据：[mac/Sources/NexShell/App/AppDelegate+Bridge.swift](../mac/Sources/NexShell/App/AppDelegate+Bridge.swift)、[mac/Sources/NexShell/Bridge/HeadlessBridgeHost.swift](../mac/Sources/NexShell/Bridge/HeadlessBridgeHost.swift)、[win/Bridge/HeadlessBridgeHost.cs](../win/Bridge/HeadlessBridgeHost.cs)。

## D-005：兼容优先的 SSH 回退

- 状态：**Accepted**
- 决策：常规交互优先使用内置 SSH 实现；遇到算法兼容、私钥或 FIDO2 限制时，允许使用系统 OpenSSH 回退。SFTP 同样可采用回退实现。
- 理由：覆盖老旧服务器、网络设备和硬件安全密钥场景。
- 依据：[mac/Sources/NexShell/SSH/OpenSSHSession.swift](../mac/Sources/NexShell/SSH/OpenSSHSession.swift)、[mac/Sources/NexShell/App/AppDelegate+Sessions.swift](../mac/Sources/NexShell/App/AppDelegate+Sessions.swift)、[win/TerminalSession.cs](../win/TerminalSession.cs)。

## D-006：Windows FinalShell 工作流对齐

- 状态：**Accepted**（仅范围原则）
- 决策：借鉴 FinalShell 的高频工作流，仅改造 Windows 端；优先复用已存在的远端编辑器和快捷命令模块，不复制第三方代码、资源或品牌，不为功能表对齐进行大规模重构。
- 理由：用户明确要求 Windows 端改造，目标是改善日常运维效率而非替换现有架构。
- 依据：[WINDOWS_FINALSHELL_ALIGNMENT_CONTRACT.md](WINDOWS_FINALSHELL_ALIGNMENT_CONTRACT.md)。具体 W2–W4 功能仍为 Proposed，须逐项确认。

## D-007：dev 集成分支与可安装 Windows 交付门

- 状态：**Accepted**
- 决策：`main` 仅作为发布分支；Windows 改造及后续功能切片完成后，必须经验证并推送到远程 `dev` 集成分支，不直接合并 `main`。`dev` 不自动运行完整 GitHub 构建，需要时通过手动触发构建；`main` push 自动运行构建。`dev → main` 需用户明确批准，合入后以 `main` CI 作为发布构建证据。
- 理由：让多电脑/多会话接力有稳定集成点，同时避免每次开发提交消耗完整跨平台打包资源。
- 约束：`origin/dev` 已于 F0 创建；功能切片仍不得以直接推送 `main` 替代。CI 已支持手动触发，且 `main` push 自动构建已由 F0 补齐；`dev` 不得添加自动完整构建。
- 依据：[AGENTS.md](../AGENTS.md)、[WINDOWS_FINALSHELL_ALIGNMENT_CONTRACT.md](WINDOWS_FINALSHELL_ALIGNMENT_CONTRACT.md)、[.github/workflows/build.yml](../.github/workflows/build.yml)。

## D-008：W4 分阶段交付

- 状态：**Accepted**（2026-10-14）
- 决策：Windows W4 按风险拆分：先实现 W4a（监控图表时间窗与网卡选择），再实现 W4b（命令建议），最后单独设计 W4c（批量主机任务）。W4a 保持既有三秒采样频率与单会话监控模型；W4b 仅提供本地候选回填，不能发送命令、触发远端查询或改变广播语义；W4c 不创建后台常驻任务。
- 理由：批量主机任务涉及目标选择、并发与失败呈现，属于独立业务语义；先交付可复用且不改变 SSH 会话边界的监控增强。
- 依据：用户于 2026-10-14 确认 W4 并同意顺序；[WINDOWS_FINALSHELL_ALIGNMENT_CONTRACT.md](WINDOWS_FINALSHELL_ALIGNMENT_CONTRACT.md)、[win/UI/MonitorSidebar.xaml.cs](../win/UI/MonitorSidebar.xaml.cs)。

## D-009：W4c 已连接会话批量执行语义

- 状态：**Accepted**（2026-10-14）
- 决策：W4c 只允许用户显式选择当前已连接的 GUI 会话，不自动连接已保存主机、不读取或扩展凭据范围。命令通过各会话独立 `ExecAsync` 通道执行，最大并发为 3；单台失败继续其余任务；结束后按会话汇总状态和输出，每台输出最多保留 12,000 字符。
- 理由：在不改变现有交互式广播语义、会话隔离或凭据边界的前提下，提供可见、可控的批量维护能力，并防止无界并发和结果窗口膨胀。
- 依据：用户于 2026-10-14 确认 W4c；[win/MainWindow.xaml.cs](../win/MainWindow.xaml.cs)。

## D-010：W2 分阶段 SFTP 可靠性与目标保护

- 状态：**Accepted**（2026-10-14）
- 决策：W2 按风险拆分为 W2a–W2c。W2a 先建立 Windows 端进程内统一传输任务模型、直传进度、失败重试入口与下载 `.part` 临时文件后原子落盘；W2b 只为单文件直传实现取消和断点续传；W2c 单独定义打包传输的取消、覆盖与清理，不将其宣称为文件级续传。对于已存在的完整同名目标，默认保留，必须由用户明确选择覆盖、另存为或取消；上传使用远端临时文件，完成后才改名到最终路径。W2b 的续传仅限当前应用运行期间；SCP 后端可正常重新开始但不承诺续传。
- 理由：当前 SFTP/SCP/系统 SFTP 三条后端路径只有同步流传输接口，且既有直传会直接覆盖同名目标。先统一任务状态与下载安全落盘，避免为追求“续传”而在未覆盖全部后端和打包流程时损坏完整文件。
- 依据：用户于 2026-10-14 确认默认保护与续传范围；[win/SftpPanel.xaml.cs](../win/SftpPanel.xaml.cs)、[win/Sftp/RemoteFs/IRemoteFs.cs](../win/Sftp/RemoteFs/IRemoteFs.cs)、[WINDOWS_FINALSHELL_ALIGNMENT_CONTRACT.md](WINDOWS_FINALSHELL_ALIGNMENT_CONTRACT.md)。

## D-011：Windows SSH 重连前先释放 SFTP

- 状态：**Accepted**（2026-10-14）
- 决策：Windows GUI 会话执行断开、原地重连、密码重试或关闭活动标签前，必须先释放该会话关联的 SFTP 客户端，并取消、等待在途 SFTP 后端探测和编辑器下载结束；清理操作必须使在途 SFTP 建连结果失效，旧的异步结果不得回填到新会话。SFTP 连接失败路径必须立即 Dispose 新建客户端。原地重连期间串行化重复请求，并只对版本交换前关闭或 TCP reset/abort 最多进行三次短退避连接尝试。
- 理由：SFTP 使用独立 SSH 连接。对 OpenWrt Dropbear 等资源释放较敏感的服务端，先关闭终端而延后清理 SFTP 会扩大立即重连时的残留连接窗口；异步探测竞态以及失败客户端未 Dispose 都可能令短时 socket/子会话延后回收。有限重试只缓解已知瞬态握手中断，不能掩盖认证和持久配置错误。
- 约束：版本交换前被关闭只能记录为诊断线索，不能据此断言为客户端或 Dropbear 单方故障；必须以 Windows + OpenWrt 的重复手工复测和服务端日志确认。
- 依据：[win/MainWindow.xaml.cs](../win/MainWindow.xaml.cs)、[win/SftpPanel.xaml.cs](../win/SftpPanel.xaml.cs)、[win/Sftp/RemoteFs/RemoteFsFactory.cs](../win/Sftp/RemoteFs/RemoteFsFactory.cs)、[win/Sftp/SftpConnectionEpoch.cs](../win/Sftp/SftpConnectionEpoch.cs)、[win/TerminalSession.cs](../win/TerminalSession.cs)。

## D-012：W3 SSH 隧道管理不纳入本轮 Windows 改造

- 状态：**Accepted**（2026-10-14）
- 决策：取消 W3（SSH 隧道/端口转发管理）的实施；本轮 Windows FinalShell 工作流对齐不新增本地、远程或动态端口转发的管理界面、持久化或重连语义。
- 理由：用户明确决定不做该功能。既有代理与 SSH Jump 能力维持原状，不能借此决策删除或改变它们。
- 依据：用户于 2026-10-14 明确确认；[WINDOWS_FINALSHELL_ALIGNMENT_CONTRACT.md](WINDOWS_FINALSHELL_ALIGNMENT_CONTRACT.md)。

## D-013：备份包 v1 的完整、非破坏性恢复

- 状态：**Accepted**（2026-10-16）
- 决策：Windows 本地导入和 WebDAV 恢复必须共用同一条 v1 备份包应用路径：主机与快捷命令按 ID 合并（同 ID 以备份更新、缺失项新增、不删除仅存在于本机的项），刷新命令面板，并恢复备份包已声明且可识别的主题、终端配色与终端背景设置。密码仍不进入备份包。旧版纯主机数组导入保持兼容，且不虚构不存在的命令或设置。
- 理由：`BackupBundle` 已将 `Hosts`、`QuickCommands` 与 `Settings` 定义为同一备份快照；此前两个恢复入口只应用主机，导致“下载/导入成功但命令未出现”的已证实数据恢复缺口。与既有主机 `Upsert` 一致的合并语义避免恢复时静默删除本机独有命令。
- 依据：[win/Store/BackupBundle.cs](../win/Store/BackupBundle.cs)、[win/Store/QuickCommands.cs](../win/Store/QuickCommands.cs)、[win/MainWindow.xaml.cs](../win/MainWindow.xaml.cs)。

## D-014：Windows 远端新建文件的安全语义

- 状态：**Accepted**（2026-10-24）
- 决策：Windows 文件管理器新增“新建文件…”，允许任意扩展名和无扩展名文件；仅在当前远端目录创建单个空文件，禁止输入路径、`.`、`..`、NUL 与空白名称。创建不得覆盖同名文件或目录；成功后刷新目录并使用既有图形编辑器打开。SSH.NET、系统 SFTP/Proc 与 SCP 回退均须实现同一“不覆盖创建”语义，不能借用会覆盖的上传流程。
- 理由：满足 FinalShell 式高频文件维护工作流，同时保留 W2 的完整目标保护原则，避免“新建”意外破坏远端现有内容。
- 依据：用户于 2026-10-24 确认；[WINDOWS_FINALSHELL_ALIGNMENT_CONTRACT.md](WINDOWS_FINALSHELL_ALIGNMENT_CONTRACT.md)、[win/Sftp/RemoteFs/IRemoteFs.cs](../win/Sftp/RemoteFs/IRemoteFs.cs)。

## D-015：Windows 非空远端目录的递归删除确认

- 状态：**Accepted**（2026-10-24）
- 决策：删除空目录直接执行；删除前发现目录非空时，必须明确显示风险并要求第二次确认。确认后才递归删除该目录内容及目录本身；无法列出目录内容时必须取消，不得猜测为空或直接递归。文件删除与取消行为保持不变。
- 理由：SFTP 的 `RMDIR` 仅能删除空目录，而 SCP 回退此前使用 `rm -rf`，造成同一 UI 操作的后端依赖行为。二次确认使行为一致、可见并降低误删风险。
- 依据：用户于 2026-10-24 确认；[win/SftpPanel.xaml.cs](../win/SftpPanel.xaml.cs)、[win/Sftp/RemoteFs/IRemoteFs.cs](../win/Sftp/RemoteFs/IRemoteFs.cs)。

## D-016：正式发布仓库与版本基准

- 状态：**Accepted**（2026-10-29）
- 决策：正式发布仓库为 `miozen/nexshell`；Windows 端从 `0.2.0` 开始并独立维护版本。`dev` 保持手动构建，`main` 自动构建；正式发布遵循 D-007 的审批和验收要求。（macOS 端已由 D-018 移除）
- 理由：用户明确指定发布归属和版本基准，避免继续混用原仓库和过时版本号。
- 约束：此决策本身不代表 `0.2.0` 已发布；统一源码、构建、安装器和更新检查并完成验证后才可发布。
- 依据：用户于 2026-10-29 确认；[.github/workflows/build.yml](../.github/workflows/build.yml)。

## D-017：Windows 采用 .NET 10 LTS 作为长期开发基线

- 状态：**Accepted**（2026-11-26）
- 决策：Windows 端（主程序 `net10.0-windows`、测试工程 `net10.0`、构建脚本与 Windows CI 切换为 `.NET 10 SDK`）以 `.NET 10 LTS` 作为长期开发基线；由于 `net10.0-windows` Desktop 包已内置 `System.Security.Cryptography.ProtectedData` 与 `System.Drawing.Common`，移除 `NexShell.csproj` 中触发 `NU1510` 的冗余显式包引用；`SSH.NET 2025.1.0` 安全升级保留在后续独立安全切片处理。
- 理由：在开展系统性缺陷修复（R1–R5）前先将平台锁定在 LTS 版本，且将框架迁移与安全依赖升级/业务修复严格解耦，确保每步可独立验证和回滚。
- 依据：[win/NexShell.csproj](../win/NexShell.csproj)、[win/tests/NexShell.Tests.csproj](../win/tests/NexShell.Tests.csproj)、[win/build.ps1](../win/build.ps1)、[.github/workflows/build.yml](../.github/workflows/build.yml)。

## D-018：收敛为 Windows 单端，移除 AI/Agent 桥与历史遗留文件

- 状态：**Accepted**（2026-12-14，用户明确要求）
- 决策：仓库仅维护 `win/`。移除整个 macOS 端、AI/Agent 桥层（`AgentBridge`/`BridgeRoutes`/`HeadlessBridgeHost`/`AgentCLI`/`AiSshRegister`、CLI/MCP 菜单、`--headless` 无头模式、WebSSH 主机类型与桥接页、状态栏 CLI 三态），以及与当前交付无关的历史文件（mac 发布工作流、历史蓝图/发布说明/脚本/图标、AI 截图等）。CI 与版本一致性检查改为 Windows 单端。
- 理由：缩小维护面，把后续缺陷整治集中在 Windows 主链路；已确认整层删除桥会同时移除 WebSSH 功能，用户接受该代价。
- 约束：D-002（双原生单仓库）与 D-004（Agent 桥）标记为 Superseded；D-016、D-017 的表述同步为 Windows 单端。本次只做删除与文档同步，不改变剩余 Windows 架构约束，也不在切片内顺带修缺陷。
- 验收：`Release / net10.0-windows` 构建 `0` 错误 / `0` 警告、xUnit `89/89` 通过、`check-product-version.sh` 与 `git diff --check` 通过。
- 依据：用户于 2026-12-14 确认；[docs/ARCHITECTURE.md](ARCHITECTURE.md)、[AGENTS.md](../AGENTS.md)、[.github/workflows/build.yml](../.github/workflows/build.yml)。

## D-019：语义递增版本与自动发布流程

- 状态：**Accepted**（2026-12-15，用户确认参照 money-pos 发布模式）
- 决策：正式发布版本由源码基线维护稳定 SemVer（当前 `0.2.0`），`main` push / 手动触发 `build.yml` 时由 `prepare` job 计算下一 patch（`0.2.1`、`0.2.2`…），构建成功后 `release` job 把新版本写回 `NexShell.csproj`（Version/AssemblyVersion/FileVersion）、`NexShell.iss`、`package-win.ps1` 三处，以 `github-actions[bot]` 提交 `chore(release): vX` 到 main、打 tag `vX` 并创建带自动发布说明的 GitHub Release（仅上传 setup.exe）。写回提交以 `chore(release):` 开头，`prepare` 的 `if` 据此排除自我触发；`release` job 仅在 main 分支执行，PR 只构建不发布。新增 `build-test.yml`：仅手动选 ref、只读权限、不自增版本/不打 tag/不发布，上传带 ref+run number 的测试包（7 天过期）。版本号不再使用 `github.run_number`。
- 修订（2026-12-15，首次发布失败后）：初版把版本写回 `release-windows.yml` 导致 push 被 GitHub 拒绝——默认 `GITHUB_TOKEN` 无 `workflows` 权限，不允许 GitHub App 修改 `.github/workflows/` 下的文件（错误：`refusing to allow a GitHub App to create or update workflow ... without 'workflows' permission`）。fix：写回缩减为上述 3 处非 workflow 文件，`release-windows.yml`（已 `if: false` 禁用）不再写回、不参与版本一致性对齐；不申请 `workflows: write`，避免授予 CI 改动构建定义的高权限。
- 理由：用户期望 `0.2.1`、`0.2.2` 三段语义递增且 tag / Release 标题 / 文件名一致并逐版留档；money-pos 的 test/build 双 workflow 与自动 patch+1 模式符合其预期。
- 约束：写回只发生在 main，dev 不手动改版本号以避免合并冲突；`dev → main` 仍需用户明确批准（D-007），6 项人工 GUI 冒烟尚未执行；写回后必须再次通过 `check-product-version.sh` 才提交。
- 验收：`actionlint` 对两个 workflow 零错误；`check-product-version.sh` 通过；版本写回 sed 在临时副本上 3 处（csproj/iss/package-win.ps1）全部精确命中；`0.2.0 -> 0.2.1` 计算正确；`git diff --check` 通过。
- 依据：用户于 2026-12-15 确认；[.github/workflows/build.yml](../.github/workflows/build.yml)、[.github/workflows/build-test.yml](../.github/workflows/build-test.yml)、[scripts/check-product-version.sh](../scripts/check-product-version.sh)；参照 https://github.com/miozen/money-pos 的 `build-exe.yml` / `build-test-exe.yml`。

## NRP 可靠性专项决策（2026-12-17，用户确认）

以下 D-NRP-01 至 D-NRP-10 由用户于 2026-12-17 确认，作为 NRP 专项的权威决策。详细技术依据见 [reliability/](reliability/) 目录。

## D-NRP-01：有条件通过 NRP-0 并修订审计文档

- 状态：**Accepted**（2026-12-17）
- 决策：NRP-0 核心架构审计**有条件通过**；按用户对 NRP-0R 的复核要求修订审计文档（风险统计口径、A/B 故障表述、证据等级），保留历史审计证据，不覆盖、不删除。
- 理由：审计主体结论有效，但需在成熟度对照后统一口径与证据表达。

## D-NRP-02：保留现有技术栈，不整体重写

- 状态：**Accepted**（2026-12-17）
- 决策：保留 .NET 10 / WPF / WebView2 / xterm.js / SSH.NET / 系统 OpenSSH；不对 TerminalSession 或 MainWindow 整体重写，不替换技术组件作为默认方案。
- 理由：NRP-0 未发现框架/组件层是 A/B 故障根因；成熟实践对照显示问题在于使用方式而非组件选型。

## D-NRP-03：批准 NRP-1 基础诊断体系建设

- 状态：**Accepted**（2026-12-17）
- 决策：批准 NRP-1 实施，目标为建立可定位 A/B 类故障的最小诊断指标（Session ID/Epoch、输入-写入-读取-渲染时序、队列深度、丢弃计数、WebView2 健康等）；遵守最小信息原则，禁止记录命令正文与凭据。
- 约束：本轮（NRP-0R）不实施，仅批准。

## D-NRP-04：增加 NRP-1B，提前建立故障测试基线

- 状态：**Accepted**（2026-12-17）
- 决策：在 NRP-1 之后、核心整改之前增加 **NRP-1B：隔离 SSH 测试环境及整改前故障基线**，建立可重复的测试基线。
- 理由：核心整改必须具有整改前的可对照基线，否则无法证明整改有效。

## D-NRP-05：批准 NRP-2/3 局部重构方向

- 状态：**Accepted**（2026-12-17）
- 决策：批准 NRP-2（终端输入输出可靠性）与 NRP-3（连接与生命周期可靠性）的**局部重构方向**；两者共享明确的取消、资源释放与会话隔离契约；具体设计分阶段确认，不在本轮定案。
- 约束：不得整体重写 TerminalSession；具体方案须经 NRP-0R 研究与用户逐阶段确认。

## D-NRP-06：NRP-4 必须验证，按证据决定是否重构

- 状态：**Accepted**（2026-12-17）
- 决策：NRP-4（辅助功能及 SFTP）必须执行验证；是否重构由验证证据决定，不预先假定需要独立 SSH 连接或重构。
- 理由：NRP-0 已核验 SFTP 原子写回等历史整改有效；不为架构形式而重构。

## D-NRP-07：补齐隔离 SSH 测试环境

- 状态：**Accepted**（2026-12-17）
- 决策：补齐隔离 SSH 测试环境（优先 Windows + WSL Ubuntu 的隔离 sshd），消除 NRP-0 遗留的 Environment-Limited 阻塞。
- 约束：不使用生产服务器进行破坏性测试；作为 NRP-1B 的前置。

## D-NRP-08：暂缓 0.2.2 正式发布

- 状态：**Accepted**（2026-12-17）
- 决策：暂缓 `dev → main` 与 `0.2.2` 正式发布，直至 NRP 专项完成且 NRP-7 稳定版验收通过。
- 理由：可靠性优先于功能/发布节奏；避免带已知 P1 风险发布。

## D-NRP-09：保留 Codex 独立交叉审查与稳定版验收门禁

- 状态：**Accepted**（2026-12-17）
- 决策：保留 NRP-6 独立交叉审查（不得以本轮自审替代）与 NRP-7 稳定版验收门禁。
- 理由：独立验证与发布门禁是可靠性的必要保障。

## D-NRP-10：增加 NRP-0R 成熟工程实践对照审查

- 状态：**Accepted**（2026-12-17）
- 决策：在 NRP-0 与 NRP-1 之间增加 **NRP-0R：成熟开源项目工程实践对照审查**；核心底座整改优先参考经过验证的成熟实现（Tabby、SSH.NET、xterm.js 等），以真实源码/官方文档为依据，不虚构证据，不直接复制第三方源码。
- 理由：使后续整改建立在成熟工程经验、源码证据与可重复验证基础上，而非推测。

### 2026-12-17 补充决策（D-NRP-11～D-NRP-19）

用户审阅 NRP-0R 后下达以下决策，作为本轮 NRP-0R 补充修订与 NRP-1 实施的权威依据；D-NRP-01～10 及历史决策保持不变。

## D-NRP-11：有条件通过 NRP-0R

- 状态：**Accepted**（2026-12-17）
- 决策：认可成熟工程实践对照研究成果，NRP-0R **有条件通过**；仅补充修订技术契约与证据表述，不重新开展全面审计。
- 依据：用户审阅决策；[reliability/NRP_00R_REVIEW_REPORT.md](reliability/NRP_00R_REVIEW_REPORT.md)。

## D-NRP-12：采用方案 B

- 状态：**Accepted**（2026-12-17）
- 决策：保留 `TerminalSession` 作为**会话协调者**，完善已有协作组件，按实际必要性进行局部职责提取。不得以代码行数、类数量或设计模式数量作为架构质量指标；不整体重写，不预设必须拆分哪些类。
- 理由：方案 B 能支撑可靠性目标且符合 D-NRP-02 的最小必要重构原则。
- 依据：[reliability/NRP_00R_DESIGN_RECOMMENDATIONS.md](reliability/NRP_00R_DESIGN_RECOMMENDATIONS.md) 第 1 节。

## D-NRP-13：采用端到端 ACK 流控方向

- 状态：**Accepted**（2026-12-17）
- 决策：R004 的整改方向采用**端到端输出消费确认（ACK）流控**；实施前必须先验证 SSH.NET 接收窗口、内部缓冲及真实背压传播能力，不得仅将数据积压从 NexShell 转移到 SSH.NET 内部。
- 约束：ACK 协议、水位与上游背压实现留待 NRP-1B 验证后定案；本轮不实现。
- 依据：xterm.js Flow Control 官方文档、Tabby `FlowControl` 源码核查。

## D-NRP-14：采用输入状态语义

- 状态：**Accepted**（2026-12-17）
- 决策：采用 `Pending` / `Writing` / `Written` / `Failed` / `Unknown` / `Cancelled` 输入状态语义；允许实现时按实际简化，但必须严格区分入队、底层写入、远端执行及不确定状态。
- 约束：`Unknown` 禁止自动重发；本轮仅建设诊断观测，不改发送、清空与历史行为。
- 依据：[reliability/NRP_00R_DESIGN_RECOMMENDATIONS.md](reliability/NRP_00R_DESIGN_RECOMMENDATIONS.md) 第 2.4 节。

## D-NRP-15：完善取消与资源释放契约

- 状态：**Accepted**（2026-12-17）
- 决策：取消与释放必须区分**逻辑取消、资源隔离、底层 I/O 终止、物理资源释放**四个层次；生命周期至少能表达 Active / Closing / Quarantined / Released / ReleaseFailed（不要求机械实现为五个枚举）。
- 约束：不得将仍存在后台任务或未释放资源的会话标记为 `Released`；禁止 `Task.WhenAny` 表面超时、仅设 token 即宣称 I/O 终止、仅清空字段即宣称资源释放、UI 线程长阻塞 Join/Dispose、无限积累隔离任务。底层终止方案须经 NRP-1B 验证。
- 依据：[reliability/NRP_00R_DESIGN_RECOMMENDATIONS.md](reliability/NRP_00R_DESIGN_RECOMMENDATIONS.md) 第 2.1/2.2 节。

## D-NRP-16：完善 WebView2 故障恢复契约

- 状态：**Accepted**（2026-12-17）
- 决策：恢复契约必须分别表达 WebView2 进程恢复、JavaScript Bridge 恢复、xterm.js 实例恢复、SSH 会话存活、终端状态重新同步五个层次。
- 约束：无法证明终端状态完整同步时必须明确标记失同步，由用户选择后续处理；不得自动发送 `clear`、`reset` 或其他 Shell 命令；页面 Reload 成功不等于终端恢复成功。本轮仅增加故障事件观测，不实现自动恢复。
- 依据：Microsoft WebView2 `ProcessFailedKind` 官方契约与 NRP-0R 差异分析。

## D-NRP-17：确认 Windows + WSL 隔离测试环境

- 状态：**Accepted**（2026-12-17）
- 决策：NRP-1B 使用本机 Windows + WSL Ubuntu 建立独立 `sshd` 测试环境，用于验证底层 I/O 终止、接收窗口与背压、连接生命周期及资源释放能力；不使用生产服务器。
- 约束：本轮仅落实决策与测试计划，**不实际搭建环境**。

## D-NRP-18：R016 先诊断后整改

- 状态：**Accepted**（2026-12-17）
- 决策：R016（焦点、输入路由及标签切换输入目标）通过 NRP-1 诊断与 NRP-1B GUI 基线确定；不得预设为 A/B 故障根因，不得提前修改焦点行为。
- 约束：R016 保持 P2 / Suspected，先诊断、后复现、再决定是否整改。

## D-NRP-19：完善测试矩阵并进入 NRP-1

- 状态：**Accepted**（2026-12-17）
- 决策：测试矩阵新增 T19～T27 专项测试并同步修订旧章节；保留原有稳定版验收门禁。本轮合并执行 NRP-0R 补充修订与 NRP-1 基础诊断体系建设，完成后停止，不进入 NRP-1B。
- 依据：[reliability/NRP_00_TEST_MATRIX.md](reliability/NRP_00_TEST_MATRIX.md)。

### 2026-12-17 NRP-1B 审阅决策（D-NRP-20～D-NRP-25）

用户审阅 NRP-1 成果后下达以下六项决策，作为 NRP-1B 阶段的权威依据；D-NRP-01～19 及历史决策保持不变。

## D-NRP-20：连续对话与增量式开发协作规范

- 状态：**Accepted**（2026-12-17）
- 决策：默认在同一对话窗口持续推进项目。已确认决策必须持久化至权威文档。后续执行指令仅描述增量任务，不重复项目背景、既有决策和约束。禁止无必要的项目扫描、重复审计和重复研究。
- 理由：减少上下文重建成本与重复劳动，保证跨阶段执行的一致性。

## D-NRP-21：通过 NRP-0R 补充修订审阅

- 状态：**Accepted**（2026-12-17）
- 决策：认可成熟工程实践对照研究及补充修订成果，正式结束 NRP-0R 阶段。不再重复开展全面审计或扩大参考项目研究范围。
- 依据：[reliability/NRP_00R_REVIEW_REPORT.md](reliability/NRP_00R_REVIEW_REPORT.md)。

## D-NRP-22：有条件通过 NRP-1

- 状态：**Accepted**（2026-12-17）
- 决策：认可基础诊断体系的实现及自动化验证结果。将实际诊断运行验收纳入 NRP-1B 的**首个检查关口**，通过后再继续后续基线测试。
- 约束：运行验收未通过前不得进入隔离环境搭建与基线采集。
- 依据：[reliability/NRP_01_EXECUTION_REPORT.md](reliability/NRP_01_EXECUTION_REPORT.md)。

## D-NRP-23：授权执行 NRP-1B

- 状态：**Accepted**（2026-12-17）
- 决策：允许搭建 Windows + WSL Ubuntu 隔离 SSH 测试环境、编写测试脚本、执行受控故障注入及采集整改前基线。
- 约束：不得影响现有开发环境、正常网络及生产服务；不使用真实凭据。

## D-NRP-24：允许必要的诊断与文档修正

- 状态：**Accepted**（2026-12-17）
- 决策：允许修正 NRP-1B 验证过程中发现的诊断缺陷，以及权威文档中的一致性问题。
- 约束：不允许提前实施核心业务整改或扩大重构范围；修正须通过检查关口后再继续。

## D-NRP-25：NRP-1B 阶段停止与审阅门禁

- 状态：**Accepted**（2026-12-17）
- 决策：NRP-1B 完成后停止执行，提交测试证据、整改前基线及执行报告。依据真实实验结果讨论并确认 NRP-2 的具体技术方案，未经授权不得自动进入下一阶段。
- 约束：不提前实施 NRP-2/3，不执行 NRP-5 完整压力验收，不提交、不推送、不改版本号、不发布。

## D-NRP-26：在 GUI 基线缺失下授权进入 NRP-2（2026-12-18）

- 状态：**Accepted**（2026-12-18，用户明确授权）
- 背景：NRP-1B 隔离 sshd 环境已通过 `NRP1B_SMOKE_OK`，但整改前 GUI 诊断运行验收与故障基线（T19/T20/T21/T23/T25/T26/T27）因当前环境无桌面控制未能采集。用户明确表示由本人完成 GUI 测试不现实，授权继续执行下一阶段，后续构建若发现问题再处理。
- 决策：放宽 D-NRP-25 的「依据真实实验结果确认 NRP-2 方案后未经授权不得进入」门禁，授权进入 **NRP-2 终端输入输出可靠性整改**。以**源码证据 + 自动化单元测试 + Release 构建**作为本阶段主要验证手段；GUI 实机验收继续标记 `Not Executed / Pending GUI`，不得以「无 GUI 证据」为由把未执行项写成通过。构建或后续使用后暴露的问题按新切片登记处理。
- 本轮 NRP-2 实施范围（受既有决策约束，保持最小必要）：
  - **R006**：改用 SSH.NET 公开 `ShellStream.ChangeWindowSize(uint,uint,uint,uint)`，移除 `_channel` 反射与 `CacheChannelReflection`；失败时记录诊断而非静默吞掉。已核验本地 2026.0.1 程序集含该公开 API。
  - **R001**：输入队列改为**有界**（条目数 + 字节数上限），超限明确拒绝上报、不静默丢弃、不静默截断。
  - **R002**：resize 与输入写入解耦——resize 走独立优先路径，写入阻塞时不被输入 worker 饿死；不引入未经验证的并发 Channel 写入。
  - **R003**：区分「已入队 / 已写出 / 失败 / 未知」输入状态语义；**Unknown 禁止自动重发**，不擅自改变命令框清空与历史记录行为（该行为变更留待有 GUI 证据的独立切片）。
  - **R004（部分）**：保留 2 MiB 上限作内存保护，但把「静默丢最旧块」改为**明确上报终端失同步**并纳入诊断；**端到端 ACK 流控仍暂缓**——D-NRP-13 要求先验证 SSH.NET 接收窗口/内部缓冲/真实背压，该前置因 GUI 基线缺失未完成，不得借本决策绕开。
- 明确不因本决策改变：D-NRP-02/12（不整体重写、方案 B）、D-NRP-08（NRP-7 前不发布 0.2.2）、D-NRP-13（ACK 前置验证）、D-NRP-18（R016 先诊断、不改焦点行为）。A/B 故障仍未复现，本轮整改基于结构风险而非已确认根因。
- 依据：用户 2026-12-18 授权消息「GUI 测试不现实，继续执行下一阶段，后续构建发现问题再处理」。

## D-NRP-27：进入 NRP-3 的可判定释放子集（2026-12-18）

- 状态：**Accepted**（2026-12-18，用户以「进入下一步」授权推进 NRP-3）
- 决策：NRP-2 代码整改切片已提交推送（`2fd5905`、`917e018`）后，进入 NRP-3 连接与生命周期可靠性整改。鉴于 NRP-3 的多数核心项（底层 I/O 终止、连接取消中断建连、WebView2 ProcessFailed 自动恢复）按 D-NRP-15/16 明确须经 NRP-1B 实测验证，而 GUI/背压验证已放弃，本轮**只实施不依赖实测、可自动化验证的释放判定子集**（R010/R011）：
  - `TerminalSerialWriter` 暴露 worker 退出可判定状态，修复 `Dispose` 与仍在执行 `WaitAsync` 的 worker 对 `CancellationTokenSource`/`SemaphoreSlim` 的竞争，避免未观察异常；
  - 保持非阻塞释放语义，不在 UI 线程 `Join`；生命周期状态在未能证明资源释放完成前保持 `Quarantined`，**不虚报 `Released`**。
- 明确暂缓（不得宣称已解决）：底层同步 I/O 终止、连接取消中断建连（D-NRP-15，须 NRP-1B 实测）、WebView2 ProcessFailed 自动恢复（D-NRP-16，仅观测）、R016 焦点（D-NRP-18，先诊断）。
- 约束：方案 B 局部重构，不整体重写；不合并 main、不 bump 版本、不发布 0.2.2；提交推送后更新接力文档。A/B 故障仍未复现，本轮不改变 Reproduced=0 与未关闭风险统计口径。
- 依据：用户 2026-12-18「确认，请保留提交，然后进入下一步」及后续「请继续执行任务」。
