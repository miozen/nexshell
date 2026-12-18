# NRP-1B 隔离测试环境说明

- 状态：**DESIGNED / SCRIPTS READY / NOT EXECUTED（环境受限）**
- 关联决策：D-NRP-17（Windows + WSL 隔离环境）、D-NRP-23（授权执行 NRP-1B）
- 基线：`dev` @ `0c62b87cc68b8c17d9ef423dc5a61c02b81f2312`（2026-12-17）

## 1 目标与边界

在 Windows 宿主 + WSL Ubuntu 中建立**完全隔离**的 SSH 测试环境，用于采集 NRP-1B 整改前基线。约束：

- 独立端口 `22222`，仅绑定 `127.0.0.1`，不触碰系统 sshd（22）。
- 独立测试账户 `nrp1b_test`，仅密钥认证、锁定口令、无 sudo。
- 独立 `sshd_config` drop-in、独立 host key、独立日志目录。
- 不使用生产服务器、不使用真实凭据；所有资源可由脚本一键清理。

## 2 环境前置条件（当前未满足）

| 前置条件 | 当前状态 | 依据 |
| --- | --- | --- |
| `wsl.exe` 可启动 | **未满足**：被安全策略程序黑名单拦截 | 本轮实跑 `wsl --status` 返回 `PROGRAM BLOCKED BY SECURITY POLICY` |
| WSL Ubuntu 发行版已安装 | 未知（因 wsl.exe 被拦截，无法查询） | `wsl --list --verbose` 同样被拦截 |
| 会话桌面控制能力 | **未满足**：当前会话无 computer-use 工具 | 工具检索仅返回云服务/小程序类工具 |
| 内置 sshd（`openssh-server`） | 待 WSL 可用后在 `wsl-setup.sh` 内安装 | 未验证 |

> 因上述前置条件未满足，本轮**未搭建环境、未连接任何 SSH 服务、未执行故障注入**。以下为已交付的可复跑方案，待解除限制后执行。

## 3 隔离资源清单

| 项 | 值 | 生命周期 |
| --- | --- | --- |
| SSH 端口 | `22222`（回环） | 隔离，独立于 22 |
| 测试账户 | `nrp1b_test` | `wsl-setup.sh` 创建，`wsl-cleanup.sh` 删除 |
| 认证密钥 | `/etc/nrp1b/nrp1b_test_ed25519`（600） | 同上 |
| host key | `/etc/ssh/nrp1b_host_ed25519_key` | 同上 |
| sshd 配置 | `/etc/ssh/sshd_config.d/nrp1b.conf` | 同上 |
| pid 文件 | `/run/nrp1b-sshd.pid` | `wsl-start/stop` 管理 |
| 日志 | `/var/log/nrp1b/sshd.log` | `wsl-cleanup.sh` 删除 |

## 4 可复跑脚本

目录：`scripts/nrp1b/`（均已通过 `bash -n` 语法检查，本轮未执行）。

| 脚本 | 作用 | 幂等/安全 |
| --- | --- | --- |
| `wsl-setup.sh` | 安装依赖、建账户、生成密钥、写 drop-in | 重复执行不重复生成密钥 |
| `wsl-start.sh` | 启动隔离 sshd（独立 pid/config） | 已运行则直接返回 |
| `wsl-stop.sh` | 按 pid 停止隔离 sshd | 仅终止 nrp1b pid，不影响系统 sshd |
| `wsl-status.sh` | 只读打印账户/进程/端口状态 | 纯只读 |
| `wsl-cleanup.sh` | 删除账户、密钥、配置、日志 | 仅匹配 `nrp1b_*` 命名 |
| `wsl-smoke.sh` | 专用密钥回环连接自检 | 不等同于 GUI 基线 |
| `run-all.sh` | setup → start → smoke → status 一键复跑 | 前置清理后使用 |
| `external-run.ps1` | **外部 PowerShell** 一键驱动上述脚本 + 启动 GUI + UIA 只读探测 | 见第 8 节；不在受限会话内运行 |

复跑流程：

```bash
cd scripts/nrp1b
bash wsl-cleanup.sh   # 保证干净基线（首次可跳过）
bash run-all.sh
# ... GUI 采集诊断快照与基线（需桌面控制）...
bash wsl-stop.sh
bash wsl-cleanup.sh
```

## 5 三种终端后端接入方式

| 后端 | 接入隔离 sshd 的方式 | 基线关注点 |
| --- | --- | --- |
| SSH.NET（内置） | 主机 `127.0.0.1`、端口 `22222`、账户 `nrp1b_test`、专用私钥 | 接收窗口、`_readBuffer` 增长、背压、读写终止 |
| 系统 OpenSSH 回退 | 同上；需有 `ssh.exe` 且私钥路径可访问 | 与 SSH.NET 的指标语义一致性 |
| 本机 Shell | 不经过隔离 sshd，直接本地 shell | 队列/写入/丢弃/生命周期基线对照 |

## 6 安全与隐私

- 测试端口仅回环绑定，不对局域网/公网暴露。
- 测试密钥与账户不进入 Git；`wsl-cleanup.sh` 完全移除。
- 诊断快照沿用 NRP-1 脱敏规则，不记录命令正文、键盘输入、终端输出正文、凭据。
- 基线图表中记录速率/计数/时序，不记录内容正文。

## 7 验收判据与结果

- ✅ `-Action rebuild` 全绿（用户 2026-12-17 16:51 外部执行），`wsl-smoke.sh` 输出 `NRP1B_SMOKE_OK` + `nrp1b_test` + `uptime`。
- ✅ `wsl-status.sh` 显示账户存在（uid/gid 1001）、隔离 sshd 监听 `127.0.0.1:22222`（pid 10733）、系统 sshd(22) inactive 未受影响。
- ⏳ `wsl-cleanup.sh` 清理验证尚未执行（将在基线采集完成后执行，避免过早拆除环境）。
- 结论：**隔离测试环境验收通过**。账户锁定（locked + UsePAM no）导致的认证失败已通过随机密码修复确认。
- 注意：环境就绪 ≠ 基线采集完成；GUI 冒烟与 T19/T20/T21/T23/T25/T26/T27 仍待用户在 NexShell 中操作。

## 8 外部 PowerShell 协助（当前会话两条自动化路径均被拦截）

当前 WorkBuddy 会话的安全策略同时封锁了两条自动化路径，实测错误如下：

| 路径 | 拦截点 | 实测错误 |
| --- | --- | --- |
| WSL 命令 | `wsl.exe` 程序黑名单 | `PROGRAM BLOCKED BY SECURITY POLICY ... wsl.exe ... Program Blacklist`（`wsl --status` / `wsl --list --verbose` 均被拦截） |
| Windows UI Automation | .NET 程序集加载 | `Command blocked for security: Reflection.Assembly load APIs execute arbitrary .NET code (equivalent to Add-Type)`；`Add-Type` 同样被禁 |

UIA 程序集在系统中**确实存在**（`C:\Windows\Microsoft.NET\Framework64\v4.0.30319\WPF\UIAutomationClient.dll`、`C:\Program Files\dotnet\shared\Microsoft.WindowsDesktop.App\10.0.16\UIAutomationClient.dll`），当前会话为交互式桌面（`explorer` 运行、SessionId=3、`UserInteractive=True`），但会话安全策略禁止加载程序集，故无法在此会话内驱动 UIA。

因此提供 `external-run.ps1`，由用户在**外部 PowerShell**（不受本会话策略限制）运行。该脚本不修改任何系统安全策略、不改 NexShell 架构、不重复扫描项目：

```powershell
# 管理员 PowerShell，仓库根目录下：
powershell -ExecutionPolicy Bypass -File .\scripts\nrp1b\external-run.ps1 -Action all      # WSL 隔离环境
powershell -ExecutionPolicy Bypass -File .\scripts\nrp1b\external-run.ps1 -Action gui      # 启动最新构建 NexShell
powershell -ExecutionPolicy Bypass -File .\scripts\nrp1b\external-run.ps1 -Action uia      # UIA 只读探测窗口/帮助菜单
powershell -ExecutionPolicy Bypass -File .\scripts\nrp1b\external-run.ps1 -Action cleanup  # 清理隔离资源
```

- `-Action all` 会自动把 WSL 脚本换行符归一化为 LF（防止 CRLF 导致 bash 报错），再依次 setup → start → smoke → status。
- `-Action uia` 按 `NexShell` 进程 ID 精确匹配顶层窗口、遍历 MenuItem 统计「帮助」菜单，**不点击、不输入、不改焦点**，用于验证 UIA 可用性与 GUI 启动状态。
- **编码修复（2026-12-17）**：初版 `external-run.ps1` 含中文且为 UTF-8 无 BOM，Windows PowerShell 5.1 按 ANSI 解码导致引号错乱、解析失败。已重写为**纯 ASCII**（零非 ASCII 字符），并通过 `Parser::ParseFile` 语法校验（0 错误）；`$args` 自动变量冲突改为 `$wslArgs`；UIA 匹配由窗口名字符串改为进程 ID。
- **privsep 修复（2026-12-17）**：`wsl-start.sh` 初次运行报 `Missing privilege separation directory: /run/sshd`（WSL 无 systemd 自动创建）。已在 `sshd -t` 前加 `mkdir -p /run/sshd && chmod 755`。
- 外部执行进度（用户提供，详见执行报告第 9 节）：WSL2/Ubuntu 正常、`wsl-setup.sh` 成功、GUI 启动成功、UIA 在外部可用；`wsl-start.sh` 修复后待重跑，期望 `wsl-smoke.sh` 输出 `NRP1B_SMOKE_OK`。
- GUI 具体操作（生成诊断快照、WebProcess 故障注入、标签切换、基线用例）需用户按 `NRP_1B_BASELINE_REPORT.md` 第 4 节手动执行并回填证据。
