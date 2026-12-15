# 当前开发计划

## Current Phase

NexShell 新仓库已完成干净起步：`main` 与 `dev` 同步，工作树仅含 Windows 端；P1 数据安全、UI 闭环、回退与监控修复均已包含。等待人工 GUI 冒烟反馈。

## Goal

维护自用 Windows 原生 SSH / SFTP 客户端：C# WPF + WebView2/xterm.js + SSH.NET，数据仅存本机；保持 `main` / `dev` 分支与 Windows-only CI 逻辑。

## Completed

- 全仓库对齐 NexShell：文件名、命名空间、配置目录、日志、CI 产物、安装包与 README 均为新名称
- 新仓库 `miozen/nexshell` 以单一根提交开始，无 macOS 与旧 PixShell 历史
- 逐构建版本号：源码基线 `0.2.0`，CI 按 `github.run_number` 生成 `0.2.0.<n>`
- P1 修复：连接生命周期、损坏 JSON 闸门、凭据迁移、编辑器写回、传输安全、三后端对等、备份门禁、OpenSSH 回退、监控网卡保留
- 本地验证：Release 构建 0 错误 / 0 警告，xUnit 114/114

## Remaining

- 6 项人工 GUI 冒烟（见 [MANUAL_TEST_CHECKLIST.md](MANUAL_TEST_CHECKLIST.md) 第八至十节）
- 实时 `sshd` / 代理 / 旧算法回环：`Environment-Limited`
- Inno Setup 安装包与 `dev → main` 发布门禁：`Pending`，需用户批准

## Validation

- `dotnet build win/NexShell.csproj -c Release`
- `dotnet test win/tests/NexShell.Tests.csproj -c Release`
- `bash scripts/check-product-version.sh`
- `git grep -i pixshell` 无匹配；新仓库无 `mac/` 与 macOS CI

## Next Action

等待用户完成 6 项人工 GUI 冒烟并反馈；通过后再决定是否触发新仓库 CI 或发布门禁。后续推送仅到 `origin`（`miozen/nexshell`）。
