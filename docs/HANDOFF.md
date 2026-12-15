# 开发接力状态

- **Last Updated**: 2026-12-15（NexShell 新仓库干净起步；初始根提交 `990caf6`）
- **Current Branch**: `dev` 与 `main` 同步指向同一 NexShell 状态（当前提交以 `git log -1` 为准）
- **Working Tree**: **CLEAN**（构建产物与 `.workbuddy-ai/` 不进 Git）
- **Repository**: `origin = ssh://git@ssh.github.com:443/miozen/nexshell.git`；旧仓库 `pixshell` 仅 fetch，push 已禁用
- **Project**: Windows-only 自用 SSH / SFTP 客户端；macOS、AI/Agent/CLI/MCP/WebSSH 与旧 PixShell 品牌历史均不在当前树中
- **Version**: 源码基线 `0.2.0`；CI 每次构建生成 `0.2.0.<github.run_number>`，注入程序集、安装包与产物名；本地 `win/build.ps1 -BuildVersion` 可覆盖
- **Validation Performed**:
  - `dotnet build win/NexShell.csproj -c Release`：0 错误 / 0 警告
  - `dotnet test win/tests/NexShell.Tests.csproj -c Release`：114/114 通过
  - `bash scripts/check-product-version.sh` 通过；`git grep -i pixshell` 在 tracked 文件中无匹配；新仓库无 `mac/` 与 macOS CI
  - MSBuild 版本注入已验证：`0.2.0.991` 写入程序集版本
- **Validation Pending / Environment-Limited**:
  - 6 项人工 GUI 冒烟（见 [MANUAL_TEST_CHECKLIST.md](MANUAL_TEST_CHECKLIST.md) 第八至十节）
  - 实时 `sshd` / 代理 / 旧算法协议回环：`Environment-Limited`（本机与 WSL 无 Docker / `openssh-server`）
  - Inno Setup `.exe`、`dev → main` 发布门禁：`Pending`，需用户批准
- **Behavior Notes**: WebDAV 上传/恢复需先在备份选项中启用保存；非 FIDO2 OpenSSH 回退要求有私钥、无代理且系统装有 `ssh.exe`；旧 `%APPDATA%\PixShell` 数据不会被读取
- **Exact Next Action**: 等待用户完成 6 项人工 GUI 冒烟并反馈；通过后再决定是否手动触发新仓库 CI 或发布门禁。后续所有推送仅到 `origin`（`miozen/nexshell`）
- **Cross-machine Ready**: **YES**（新仓库 `main` 与 `dev` 已同步）
