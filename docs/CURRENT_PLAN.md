# 当前开发计划

## Current Phase

NexShell 新仓库已完成干净起步，工作树仅含 Windows 端；P1 数据安全、UI 闭环、回退与监控修复均已包含，首次发布 `v0.2.1` 已完成。`dev` 已包含连接管理器 UX 改造、S4 会话健康修复、S5 重复关闭按钮清理、S6 布局/占位清理与 S7 分组显示/内存单位修复；人工 GUI 冒烟用户已确认通过，暂不合并 `main` 以免触发 `0.2.2`。

## Goal

维护自用 Windows 原生 SSH / SFTP 客户端：C# WPF + WebView2/xterm.js + SSH.NET，数据仅存本机；保持 `main` / `dev` 分支与 Windows-only CI 逻辑。

## Completed

- 全仓库对齐 NexShell：文件名、命名空间、配置目录、日志、CI 产物、安装包与 README 均为新名称
- 新仓库 `miozen/nexshell` 以单一根提交开始，无 macOS 与旧项目历史
- 首次正式发布成功：tag `v0.2.1`，Release `NexShell 0.2.1` 含 `NexShell-0.2.1-win-x64-setup.exe`；防重入生效，无二次发布
- 语义递增发布流程（D-019）：源码维护稳定版本由 CI 写回为 `0.2.1`，后续发布时 CI patch+1 并写回/打 tag/发 Release；新增 build-test.yml 手动测试构建；UI 从程序集版本动态读取
- 连接管理器 UX：分组改为可编辑下拉（选现有分组 / 输入新分组，空值归「默认」），移除「＋分组」按钮；新增/编辑主机保持连接管理器打开并在保存后 Reload；清空最近连接历史增加二次确认
- S4 会话健康与静默失败：SSH/OpenSSH 失联主动同步 UI 断开状态；`ExecAsync` 失败/空结果写日志并返回明确错误；命令框失败不再清空/记历史；`TerminalSerialWriter` 上报写失败；进程管理 fallback 修正
- S5 重复关闭按钮清理：连接管理器/系统信息/代理管理/密钥管理/指纹管理移除内容区「关闭」，保留原生 `✕` + `Esc`；主窗口/编辑器/工具浮窗保留必要内部关闭
- S6 布局/占位清理：设置/主机编辑/代理编辑窗口改为自适应高度；删除禁用补全项、未接入云端 provider 卡片、汉堡菜单重复入口与无调用方的渲染偏好写 API；`.gitignore` 排除 `.workbuddy-ai/`
- 人工 GUI 冒烟：用户确认逐项检查暂未发现问题，全部视为通过；后续问题按新切片单独登记，不再保留长期待办
- S7 分组显示与内存单位修复：可编辑分组框补齐 `PART_EditableTextBox` 暗色模板并显示当前分组；监控内存/交换按 MB 阈值自适应显示 M 或 G
- 监控口径统一：负载/CPU/内存与系统信息对齐，进程 TOP 双采样按 CPU 增量排序
- 产物 setup-only：CI 与本地打包不再生成 zip；Inno Setup 换 NexShell 独立 AppId，避免复用旧 PixShell 安装目录
- P1 修复：连接生命周期、损坏 JSON 闸门、凭据迁移、编辑器写回、传输安全、三后端对等、备份门禁、OpenSSH 回退、监控网卡保留
- 本地验证：Release 构建 0 错误 / 0 警告，xUnit 115/115，脚本 `dash -n` 通过，三段版本 publish 注入验证通过；D-019 workflow 经 `actionlint` 零错误、写回 sed 3 处命中验证

## Remaining

- 6 项人工 GUI 冒烟（见 [MANUAL_TEST_CHECKLIST.md](MANUAL_TEST_CHECKLIST.md) 第八至十节）
- 新增 3 项连接管理器 UX 人工冒烟（见 [MANUAL_TEST_CHECKLIST.md](MANUAL_TEST_CHECKLIST.md) 第十一节）
- 实时 `sshd` / 代理 / 旧算法回环：`Environment-Limited`
- 下次发版（`0.2.2`）：S4-S6 人工冒烟验收后由用户确认把 `dev` 合并到 `main`，CI 自动发布

## Validation

- `dotnet build win/NexShell.csproj -c Release`
- `dotnet test win/tests/NexShell.Tests.csproj -c Release`
- `bash scripts/check-product-version.sh`
- 全仓库无旧品牌字符串匹配；新仓库无 `mac/` 与 macOS CI

## Next Action

S0-S7 均已实施并完成本地自动化验证，人工 GUI 冒烟用户已确认通过；下一步等待用户确认把 `dev` 合并到 `main` 触发 `0.2.2` 发布。后续推送仅到 `origin`（`miozen/nexshell`），旧仓库 push 保持禁用。
