# NRP-1B 隔离测试环境脚本

本目录提供 **Windows 宿主 + WSL Ubuntu** 隔离 SSH 测试环境的可复跑脚本，用于 NRP-1B 采集整改前基线。所有脚本仅操作隔离资源：独立端口、独立测试账户、独立 `sshd_config`、独立 host key、独立日志/密钥目录，**不触碰系统 sshd（22）、不修改现有开发网络、不使用生产服务器或真实凭据**。

## 前置条件（当前未满足，见执行报告）

1. `wsl.exe` 未被安全策略拦截；WSL 已安装 Ubuntu 发行版。
2. WSL 内能安装 `openssh-server`（需要 sudo 权限）。
3. 会话具备桌面控制能力以执行 NexShell GUI 冒烟与 WebView2 故障注入。

> 当前会话中 `wsl.exe` 被安全黑名单拦截、无桌面控制工具，因此以下脚本 **已编写但未执行**。解除限制后在 WSL Ubuntu 的 bash 中运行即可。

## 设计参数（隔离资源）

| 项 | 值 | 说明 |
| --- | --- | --- |
| SSH 端口 | `22222` | 仅监听 `127.0.0.1`，独立于系统 22 |
| 测试账户 | `nrp1b_test` | 仅用于本测试，禁止复用任何真实账户 |
| 认证方式 | 专用 ed25519 密钥 | `.nrp1b/` 目录内，权限 600，不入库 |
| sshd 配置 | `/etc/ssh/sshd_config.d/nrp1b.conf` | 独立 drop-in，不修改主配置 |
| host key | `/etc/ssh/nrp1b_host_ed25519_key` | 独立密钥，删除即失效 |
| 状态/日志 | `/var/log/nrp1b/` | 独立目录 |

## 脚本清单

| 脚本 | 作用 |
| --- | --- |
| `wsl-setup.sh` | 一次性安装依赖、创建测试账户、生成密钥、写 drop-in 配置 |
| `wsl-start.sh` | 以独立 sshd 实例启动隔离端口，写入 pid |
| `wsl-stop.sh` | 按 pid 停止隔离 sshd，不影响系统 sshd |
| `wsl-status.sh` | 打印端口/进程/账户状态 |
| `wsl-cleanup.sh` | 删除测试账户、密钥、drop-in、日志，恢复干净状态 |
| `wsl-smoke.sh` | 用专用密钥回环连接，验证认证与命令执行 |
| `run-all.sh` | 顺序执行 setup → start → smoke → status，便于一键复跑 |

## 标准复跑流程

```bash
cd <repo>/scripts/nrp1b
bash run-all.sh          # 建立环境并回环自检
# ... 在 NexShell GUI 中用端口 22222、账户 nrp1b_test、专用私钥建立会话，采集诊断快照 ...
bash wsl-stop.sh         # 采集完成后停止隔离 sshd
bash wsl-cleanup.sh      # 清理所有隔离资源（可反复执行）
```

重复执行 `run-all.sh` 前需先 `wsl-cleanup.sh`，保证可重复性与干净基线。

## 安全边界

- 测试端口仅绑定回环地址，不对外暴露。
- 测试账户无 sudo 权限、无真实数据、使用弱口令之外的密钥认证。
- 所有生成物均在隔离目录，`wsl-cleanup.sh` 可完全移除。
- 脚本拒绝删除非本测试前缀的资源；`wsl-cleanup.sh` 只匹配 `nrp1b_*` 命名。

## 证据留档

基线采集的快照、命令输出、复现条件记录到 `docs/reliability/NRP_1B_BASELINE_REPORT.md`；脚本 stdout/stderr 建议重定向到 `%APPDATA%\NexShell\diagnostics` 之外的测试日志目录，避免与诊断快照混淆。
