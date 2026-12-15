# 当前开发计划

## Current Phase

NexShell 新仓库已完成干净起步：`main` 与 `dev` 同步，工作树仅含 Windows 端；P1 数据安全、UI 闭环、回退与监控修复均已包含。等待人工 GUI 冒烟反馈。

## Goal

维护自用 Windows 原生 SSH / SFTP 客户端：C# WPF + WebView2/xterm.js + SSH.NET，数据仅存本机；保持 `main` / `dev` 分支与 Windows-only CI 逻辑。

## Completed

- 全仓库对齐 NexShell：文件名、命名空间、配置目录、日志、CI 产物、安装包与 README 均为新名称
- 新仓库 `miozen/nexshell` 以单一根提交开始，无 macOS 与旧项目历史
- 语义递增发布流程（D-019）：源码维护稳定版本 `0.2.0`，发布时 CI patch+1 并写回/打 tag/发 Release；新增 build-test.yml 手动测试构建；UI 从程序集版本动态读取
- 监控口径统一：负载/CPU/内存与系统信息对齐，进程 TOP 双采样按 CPU 增量排序
- 产物 setup-only：CI 与本地打包不再生成 zip；Inno Setup 换 NexShell 独立 AppId，避免复用旧 PixShell 安装目录
- P1 修复：连接生命周期、损坏 JSON 闸门、凭据迁移、编辑器写回、传输安全、三后端对等、备份门禁、OpenSSH 回退、监控网卡保留
- 本地验证：Release 构建 0 错误 / 0 警告，xUnit 114/114，脚本 `dash -n` 通过，三段版本 publish 注入验证通过；D-019 workflow 经 `actionlint` 零错误、写回 sed 4 处命中验证

## Remaining

- 6 项人工 GUI 冒烟（见 [MANUAL_TEST_CHECKLIST.md](MANUAL_TEST_CHECKLIST.md) 第八至十节）
- 实时 `sshd` / 代理 / 旧算法回环：`Environment-Limited`
- 首次真实自动发布（首个版本 `0.2.1`，CI 写回+打 tag+Release）：`Pending`，需 `dev → main` 用户批准

## Validation

- `dotnet build win/NexShell.csproj -c Release`
- `dotnet test win/tests/NexShell.Tests.csproj -c Release`
- `bash scripts/check-product-version.sh`
- 全仓库无旧品牌字符串匹配；新仓库无 `mac/` 与 macOS CI

## Next Action

等待用户批准 `dev → main` 后触发首次自动发布（`0.2.1`）；6 项人工 GUI 冒烟仍可并行执行。后续推送仅到 `origin`（`miozen/nexshell`），旧仓库 push 保持禁用。
