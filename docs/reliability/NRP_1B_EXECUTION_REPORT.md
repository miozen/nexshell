# NRP-1B 执行报告

- 阶段：NRP-1B 隔离测试环境与整改前故障基线
- 状态：**Partial — 决策已落账、隔离测试环境已就绪并通过回环自检（NRP1B_SMOKE_OK）；GUI 诊断运行验收与整改前基线待用户人工采集**
- 授权：D-NRP-20～25（2026-12-17 用户确认）
- 基线：`dev` @ `0c62b87cc68b8c17d9ef423dc5a61c02b81f2312`（2026-12-17）
- 工作区：`DIRTY`（未提交、未推送、未合并 main、未改版本号、未发布）

## 1 执行范围与结果

| 任务 | 结果 |
| --- | --- |
| D-NRP-20～25 写入 DECISIONS.md | **完成**（原样写入，未代拟） |
| 权威文档/NRP 阶段状态同步 | **完成**（CURRENT_PLAN、HANDOFF、README、MANUAL_TEST_CHECKLIST 索引框架） |
| 修正文档一致性、不重复审计 | **完成**（仅同步阶段状态，未重做审计/研究） |
| GUI 冒烟 / 诊断运行验收 | **未执行**：会话无桌面控制能力 |
| 诊断快照/计数/代次/焦点/脱敏/性能运行验收 | **未执行**：依赖 GUI，见第 3 节 |
| WebView2 无响应时 C# 侧诊断获取 | **未执行**：依赖 GUI 与进程注入 |
| WSL Ubuntu 隔离 sshd 环境搭建 | **完成**（用户在外部 PowerShell 执行；`NRP1B_SMOKE_OK`，端口 22222 监听；见第 9 节） |
| 可复跑测试脚本 | **完成**（语法检查通过，用户已实跑 rebuild；见第 4/9 节） |
| 整改前基线采集 | **未执行**：环境已就绪，但 GUI 人工采集待用户执行，见基线报告 |
| NRP-2 方案建议 | **完成**（讨论稿，基于源码证据，未实施） |

## 2 执行前检查关口（D-NRP-22）

用户已授权进入 NRP-1B，并要求把诊断运行验收作为首个检查关口。实际核验发现两个前置条件缺失，因此**未通过该关口，未进入后续基线测试**：

1. **WSL 被安全策略拦截（不可通过权限审批解除）**：`wsl --status` 与 `wsl --list --verbose` 均返回 `PROGRAM BLOCKED BY SECURITY POLICY — wsl.exe ... Program Blacklist`。该拦截来自会话命令安全**程序黑名单**，工具明示 `This block cannot be approved or bypassed from the current command`——因此**不存在可发起的权限审批通道**，按策略不重试、不绕过。用户在外部 PowerShell 已验证 WSL 2 / Ubuntu / Linux 命令均正常，确认为会话策略问题而非环境问题。
2. **桌面控制与 UI Automation 均不可用**：当前会话工具检索未发现 computer-use / 桌面控制能力；Windows UI Automation 程序集在系统中存在（`...\Framework64\v4.0.30319\WPF\UIAutomationClient.dll` 与 `...\Microsoft.WindowsDesktop.App\10.0.16\UIAutomationClient.dll`），会话为交互式桌面（`explorer` 运行、SessionId=3、`UserInteractive=True`），但加载程序集被安全策略拦截：`Command blocked for security: Reflection.Assembly load APIs execute arbitrary .NET code (equivalent to Add-Type)`，`Add-Type` 同样被禁。故无法在此会话内启动 GUI 冒烟、触发快照菜单、制造 WebView2 无响应，也无法用 UIA 驱动窗口。

依据 D-NRP-22「运行验收通过后再继续」与执行边界「未执行或受环境限制不得标记通过」，本轮在检查关口处停止实质 GUI/WSL 工作，仅交付不依赖环境的准备物与外部 PowerShell 协助脚本。

## 3 诊断运行验收状态（D-NRP-22 关口）

| 验收项 | 自动化单元层（NRP-1） | 运行验收（本轮） |
| --- | --- | --- |
| 快照生成/写入 | 通过（125/125 含快照单测） | **Not Executed** |
| 计数准确性 | 通过（单测） | **Not Executed** |
| 代次隔离 / Epoch 关联 | 通过（单测） | **Not Executed** |
| 焦点观测（R016） | 通过（单测，仅观测） | **Not Executed** |
| 隐私脱敏 | 通过（单测） | **Not Executed** |
| 诊断性能 | 无实测 | **Not Executed** |
| WebView2 无响应时 C# 侧诊断 | 无实测 | **Not Executed** |

说明：自动化单测通过不等于运行验收通过；缺少真实 WebView2/GUI 会话，上述运行验收项均不标记通过。

## 4 本轮实际执行的命令与结果

| 命令 | 结果 |
| --- | --- |
| `git status --short --branch` / `git rev-parse HEAD` | `dev` @ `0c62b87cc68b8c17d9ef423dc5a61c02b81f2312`；工作区 DIRTY（本轮文档/脚本 + 既有 NRP 改动） |
| `wsl --status` / `wsl --list --verbose` | **BLOCKED**：`PROGRAM BLOCKED BY SECURITY POLICY`（wsl.exe 程序黑名单） |
| 工具检索 computer-use / 桌面控制 | 未发现相关工具；仅返回云服务/小程序类工具 |
| `bash -n scripts/nrp1b/*.sh` | 全部 OK（7 个脚本语法检查通过） |
| `dotnet build win/NexShell.csproj --configuration Release --framework net10.0-windows --runtime win-x64 --nologo` | 成功，0 警告 0 错误 |
| `dotnet test win/tests/NexShell.Tests.csproj --configuration Release --nologo` | 通过 125 / 失败 0 / 跳过 0 |

未执行：任何真实 SSH 连接、GUI 启动、故障注入、基线快照采集。

## 5 交付物

- 决策：`docs/DECISIONS.md` 追加 D-NRP-20～25。
- 脚本：`scripts/nrp1b/`（README + 6 个 bash 脚本 + `external-run.ps1` 外部 PowerShell 协助脚本；bash 语法检查通过，均未实跑）。
- 文档：`docs/reliability/NRP_1B_TEST_ENVIRONMENT.md`、`NRP_1B_BASELINE_REPORT.md`、`NRP_1B_EXECUTION_REPORT.md`。
- 同步：`CURRENT_PLAN.md`、`HANDOFF.md`、`reliability/README.md` 阶段状态更新。
- 自动化验证：Release 构建 0/0，测试 125/125。

## 6 未完成 / 环境限制

- 未启动 GUI、未做 GUI 冒烟、未触发诊断快照菜单。
- 未搭建 WSL sshd、未连接隔离 SSH、未做受控故障注入。
- 未采集整改前基线；测试矩阵 T19/T20/T21/T23/T25/T26/T27 均 `Not Executed / Environment-Limited`。
- 未验证 WebView2 无响应时 C# 侧诊断获取。
- A/B 故障未复现，根因未确认。
- 风险台账统计不变：未关闭 15（P1 7 + P2 8），Resolved 1；Code-Confirmed 12 / Suspected 3 / Reproduced 0。

## 7 最终状态与门禁

- NRP-0：有条件通过；NRP-0R：审阅通过（D-NRP-21）；NRP-1：有条件通过（D-NRP-22）。
- NRP-1B：**决策落账完成、准备物交付完成；运行验收关口未通过（环境受限），基线未采集**。
- NRP-2～7：未执行。

## 8 Next Action（两条自动化路径被会话策略封锁，改由外部 PowerShell 协助）

权限审批核查结论：WSL 拦截来自**程序黑名单**，工具明示不可审批、不可绕过，故本会话**无法发起有效的权限申请**；UIA 因禁止加载 .NET 程序集同样不可用。不修改系统安全策略。改由用户在外部 PowerShell 执行 `-Action all`（隔离环境）、`-Action gui`（启动最新构建）、`-Action uia`（只读探测窗口/帮助菜单）。

1. 管理员 PowerShell，仓库根目录：`powershell -ExecutionPolicy Bypass -File .\scripts\nrp1b\external-run.ps1 -Action all` 建立 WSL 隔离环境并自检（期望 `wsl-smoke.sh` 输出 `NRP1B_SMOKE_OK`）。
2. `-Action gui` 启动 `win\bin\Release\net10.0-windows\win-x64\NexShell.exe`；`-Action uia` 只读确认 NexShell 窗口与「帮助」菜单存在（不点击、不输入）。
3. 用户在 GUI 中先完成诊断运行验收（D-NRP-22 关口）：生成快照、观察计数/代次/焦点/脱敏、WebView2 无响应时确认 C# 侧诊断仍可获取。关口未过不得进入基线采集。
4. 通过后按测试矩阵在端口 `22222`/账户 `nrp1b_test` 上采集 T19/T20/T21/T23/T25/T26/T27 基线与故障前/中/后快照；三后端用例 T27 分别跑 SSH.NET / OpenSSH / 本地 Shell。
5. 将实测证据（快照路径、计数表、时序、`NRP1B_SMOKE_OK`）回填 `NRP_1B_BASELINE_REPORT.md`，据实更新风险台账与 NRP-2 方案；完成后 `-Action cleanup` 清理隔离资源。
6. NRP-1B 全部完成后停止，等待用户审阅与 NRP-2 授权（D-NRP-25）。在此之前不进入 NRP-2/3、不执行 NRP-5、不提交/推送、不合并 main、不改版本号、不发布。

> 本会话可直接继续的工作：用户提供外部执行结果/快照后，我负责核验证据、回填报告、更新风险台账与 NRP-2 方案，并做文档一致性检查——这些不依赖被拦截的命令。

## 9 外部协助执行证据（2026-12-17，用户提供）

用户在外部 PowerShell（Windows PowerShell 5.1 解释执行）实际运行结果，逐项如实记录：

| 步骤 | 实际结果 | 判定 |
| --- | --- | --- |
| WSL 前置 | `默认分发: Ubuntu`，版本 2，`Ubuntu Running`，`uname -a` 返回 `6.18.58.1-microsoft-standard-WSL2` | **通过**：WSL2/Ubuntu 正常 |
| `external-run.ps1` 首版 | 解析错误（中文 UTF-8 无 BOM 被 PS5.1 按 ANSI 解码 + `$args` 自动变量冲突） | **脚本缺陷**，已修复为纯 ASCII + `$wslArgs`；`Parser::ParseFile` 0 错误、0 非 ASCII 字符 |
| `-Action all` → `wsl-setup.sh` | `openssh-server 1:9.6p1-3ubuntu13.20` 安装成功；`/etc/nrp1b` 密钥目录、测试账户 `nrp1b_test`、隔离 host key、`nrp1b.conf` drop-in 均创建完成 | **通过**：隔离环境前置就绪 |
| `-Action all` → `wsl-start.sh` | 失败：`Missing privilege separation directory: /run/sshd`（exit 255） | **脚本缺陷**：WSL 无 systemd 自动建该目录；已修复为启动前 `mkdir -p /run/sshd && chmod 755`。修复后脚本 `bash -n` 通过，待用户重跑 |
| `-Action gui` | `launching NexShell: D:\...\win-x64\NexShell.exe`，无报错 | **通过**：最新构建 GUI 已启动 |
| `-Action uia` | `UIA_OK`，`WindowCount=12`；初版按窗口名匹配误命中 `dopus.lister`（Directory Opus），`HELP_MENU_FOUND=0` | **部分通过**：UIA 在外部可用；匹配逻辑有缺陷，已改为按 `ProcessId` 精确匹配 + 遍历 MenuItem，待重跑 |

证据等级：以上为**用户提供的人工执行输出（外部 PowerShell）**，非本会话直接执行；`wsl-setup` 与 `gui`/`uia` 可用性的结论等级为 `Observed（用户执行）`，环境未涉及任何生产服务器或真实凭据。

**第二轮外部执行（2026-12-17 16:18）**：
- `wsl-setup.sh` 幂等重跑成功（openssh-server 已最新，资源已存在）。
- `wsl-start.sh` 报 `sshd re-exec requires execution with an absolute path`（exit 255）→ **脚本缺陷**：Ubuntu sshd 特权分离要求绝对路径 re-exec。已修复为 `SSHD_BIN=/usr/sbin/sshd`（回退 `command -v sshd`），`sshd -t` 与实际启动均用绝对路径；`wsl-cleanup.sh` 的 `sshd -t` 同步修正。全部 `bash -n` 通过。
- UIA 修复生效：`NEXSHELL_PROCESS_IDS=19952`，`NEXSHELL_WINDOW Name=[NexShell — native (Windows)] Class=[Window] Pid=[19952]` 精确命中；`HELP_MENU_FOUND=0` 为 WPF 菜单未展开时不在 UIA 树中的探测局限，不影响窗口定位结论（GUI 操作由用户手动执行）。

证据等级：均为用户提供的外部 PowerShell 输出，`Observed（用户执行）`。

**第三轮外部执行（2026-12-17 16:42）**：
- `wsl-start.sh` 绝对路径修复生效：`校验配置语法（/usr/sbin/sshd）`、`已启动 pid=9842`；`wsl-status.sh` 确认端口 `127.0.0.1:22222 LISTEN`。**隔离 sshd 启动成功**。
- `wsl-status.sh` 以普通用户运行，误报 `pid 文件存在但进程已退出 pid=9842`（sshd daemon 化后主进程退出属正常）；`wsl-smoke.sh` 以普通用户运行，报 `缺少专用密钥`（私钥 `/etc/nrp1b/` 为 700/root，普通用户不可读）。**均为脚本权限缺陷，非 sshd 故障**。
- 修复：`external-run.ps1` 的 `smoke`/`status`/`start`/`all` 中的 status、smoke 均改为 `-AsRoot`（root 可读私钥、可查 root 进程）；`wsl-status.sh` 改为以端口监听为存活判据、pid 仅参考；`wsl-stop.sh` 改为按 `127.0.0.1:22222` 精确定位监听进程终止（不动系统 sshd 22），避免 daemon 化残留。全部 `bash -n` 通过，ps1 `Parser::ParseFile` 0 错误、0 非 ASCII。

证据等级：用户提供的外部 PowerShell 输出，`Observed（用户执行）`；端口监听为直接证据。

**第四轮外部执行（2026-12-17 16:47）**：
- 权限修复生效：status 正确显示 `隔离 sshd 监听中 ... users:(("sshd",pid=9842,fd=4))`、`pid=9842 存活`；smoke 以 root 运行，读到私钥并完成 SSH 版本交换，主机密钥已加入 known_hosts。
- 认证失败：`nrp1b_test@127.0.0.1: Permission denied (publickey,keyboard-interactive)`。**这是真实认证拒绝，非脚本权限/进程问题**。
- 根因分析（高置信，待日志确认）：`wsl-setup.sh` 用 `useradd -m` + `passwd -l` 建立账户，密码字段以 `!` 开头；sshd 在 `UsePAM no` 下会把此类账户判为 locked 并拒绝**所有**认证（含公钥）。这是 OpenSSH `allowed_user()` 的既定行为。
- 修复：`wsl-setup.sh` 移除 `passwd -l`，改用随机密码 `chpasswd` 解除 locked（密码认证仍由 `PasswordAuthentication no` 禁用，不降低安全性）；drop-in 显式加 `AuthorizedKeysFile .ssh/authorized_keys`。新增 `-Action rebuild`（setup→stop→start→smoke→status 一条命令）；smoke 失败时自动打印 `/var/log/nrp1b/sshd.log` 尾部以便一轮定位。全部校验通过。

证据等级：用户提供的外部 PowerShell 输出，`Observed（用户执行）`；根因为源码行为推断（`Suspected`），待 rebuild 或日志确认。

**第五轮外部执行（2026-12-17 16:51）—— 隔离环境关口闭合**：
- `-Action rebuild` 一次跑通：setup（随机密码解除 locked）→ stop（终止旧 pid 9842）→ start（新 pid 10733）→ smoke → status。
- smoke 输出 **`NRP1B_SMOKE_OK`**、`nrp1b_test`、`16:51:02 up 1:29 ...`：公钥认证成功、远端命令执行正常。
- status：账户 `nrp1b_test`（uid/gid 1001）、端口 `127.0.0.1:22222 LISTEN users:(("sshd",pid=10733,fd=4))`、系统 sshd inactive（未受影响）。
- 根因确认：locked 账户 + `UsePAM no` 导致认证拒绝的判断成立；随机密码修复有效。证据等级由 `Suspected` 升为 `Observed（用户执行，NRP1B_SMOKE_OK 直接证据）`。
- **结论：NRP-1B 隔离测试环境已就绪并通过回环自检。** 此关口闭合。

**仍未执行（非环境阻塞，需 GUI 人工操作）**：GUI 冒烟、诊断运行验收（D-NRP-22 首关口）、快照采集、T19/T20/T21/T23/T25/T26/T27 基线、三后端 T27 对照、WebView2 进程故障注入。这些需要用户在 NexShell GUI 中操作并按 `NRP_1B_BASELINE_REPORT.md` 第 4 节回填证据；本会话无桌面控制能力，不标记通过。
