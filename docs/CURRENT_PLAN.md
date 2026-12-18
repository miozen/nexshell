# 当前开发计划

## NRP 可靠性专项（NexShell Reliability Program）

- **当前阶段**：**NRP-3 — 可判定释放子集 + R007 半开可观测判定完成（阶段未整体关闭，本轮改动已提交推送）**。用户 2026-12-18 授权进入 NRP-3（D-NRP-27），并明确人工/GUI 测试「目前基本上做不了」，已列明于 `docs/reliability/NRP_MANUAL_TEST_PENDING.md`（全部 Not Executed / Environment-Limited），继续推进不依赖实测的整改。R010 修复 writer Dispose 竞争、worker 退出可判定；R011 后台观测释放不虚报 Released；R007 补充纯逻辑半开判定（不自动断连/重连/发命令、默认 Unknown、不预设结论）。底层 I/O 终止/连接取消/WebView2 恢复/焦点按 D-NRP-15/16/18 暂缓待 NRP-1B 实测。Release 构建 0/0、**141/141** 测试通过。NRP-2 已推送（`2fd5905`/`917e018`），NRP-3 释放子集已推送（`633ec32`/`8b12c5e`）。
- **NRP-0**：有条件通过（D-NRP-01），audit 文档已按 NRP-0R 复核修订；基线 `dev` @ `0c62b87`（HEAD 未变），审计证据保留未覆盖。
- **NRP-0R**：补充修订完成，用户已通过审阅并正式结束该阶段（D-NRP-21）；不再扩大参考项目研究。
- **NRP-1**：基础诊断体系已实现并通过自动化验证；用户有条件通过（D-NRP-22），实际诊断运行验收纳入 NRP-1B 首个检查关口。自动化：125/125 测试通过；Release 构建 0 警告 0 错误。
- **NRP-1B（本轮）**：决策 D-NRP-20～25 已落账。**隔离测试环境已由用户在外部 PowerShell 搭建并通过回环自检**（`NRP1B_SMOKE_OK`，账户 `nrp1b_test`，端口 `127.0.0.1:22222`，系统 sshd(22) 未受影响；修复了 PS5.1 编码、`/run/sshd`、sshd 绝对路径、权限/进程判据、locked 账户认证共 5 个脚本缺陷）。但**本会话仍无桌面控制能力**，GUI 冒烟、诊断运行验收（D-NRP-22 首关口）与整改前基线 T19/T20/T21/T23/T25/T26/T27 待用户在 NexShell 中人工采集，标记 `Not Executed / Pending GUI`，不标记通过。详见 `docs/reliability/NRP_1B_*`。
- **决策**：D-NRP-01～26 已落实至 DECISIONS.md；D-NRP-20 连续对话/增量协作，D-NRP-21 结束 NRP-0R，D-NRP-22 NRP-1 有条件通过+运行验收纳入 NRP-1B 首关口，D-NRP-23 授权 NRP-1B，D-NRP-24 允许必要诊断/文档修正，D-NRP-25 NRP-1B 后停止并审阅门禁，D-NRP-26 放宽该门禁、授权 GUI 基线缺失下进入 NRP-2（ACK/焦点/发布门禁不变）。
- **修订后风险统计**：未关闭 15 项 = P1 7（R001/002/003/004/005/007/012）+ P2 8（R006/008/009/010/011/013/015/**R016 新增**）；Resolved 1（R014）。证据状态：Code-Confirmed 12 / Suspected 3（R007/R013/R016）/ Reproduced 0。NRP-1B 未产生新的实测证据，统计不变。
- **R016**：终端焦点、输入路由及标签切换输入目标错误，P2/Suspected；NRP-1 已增加观测计数，未改焦点行为；NRP-1B GUI 验证受环境限制未采集，仍不预设为 A/B 根因。
- **关键新证据**：SSH.NET 2026.0.1 底层 I/O 不能靠 token 真正取消；WINDOW_ADJUST 不等应用消费，暂停 Read 不形成端到端背压；本地 xterm.js 为 6.0.0，`write(data, callback)` 仅表示解析完成；Tabby FlowControl 不传播到 SSH 后端；WebView2 SDK ≠ Runtime，`ProcessFailed` 仅做观测。NRP-1B 实测数据尚未采集，以上仍为源码/文档级证据。
- **整改路线**：NRP-0 → NRP-0R → NRP-1（诊断，已实现）→ NRP-1B（隔离环境+基线，本阶段进行中/环境受限）→ NRP-2（终端 I/O）→ NRP-3（连接与生命周期）→ NRP-4（辅助/SFTP 验证）→ NRP-5（故障注入/回归）→ NRP-6（Codex 独立审查）→ NRP-7（稳定版验收）。
- **A/B 故障**：仍未复现、未确认根因；NRP-1 只提供定位信息，不代表故障已解决。
- **下一步**：本轮 R007 半开判定 + 人工测试受限清单已提交推送（`b09e57b`，工作区 CLEAN）。NRP-3 剩余项（底层 I/O 终止、连接取消、WebView2 恢复、R016 焦点）及全部人工/GUI 测试（见 `NRP_MANUAL_TEST_PENDING.md`）受 D-NRP-15/16/18 与 NRP-1B 实测门禁约束，暂缓；不主动进入 NRP-4/5。**用户明确人工测试当前做不了，后续构建/实机发现问题按新切片登记处理**。GUI 基线与实机验收（D-NRP-22 首关口）仍 `Not Executed / Pending GUI`。NRP-7 验收通过前不发布 0.2.2、不合并 main、不 bump 版本。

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

- NRP-1 本轮实跑：`dotnet build win/NexShell.csproj --configuration Release --framework net10.0-windows --runtime win-x64 --nologo`（0 警告 / 0 错误）
- NRP-1 本轮实跑：`dotnet test win/tests/NexShell.Tests.csproj --configuration Release --nologo`（125/125 通过）
- NRP-1 本轮实跑：`git diff --check`（通过）
- NRP-2 本轮实跑：`dotnet build win/NexShell.csproj -c Release -f net10.0-windows -r win-x64 --nologo`（0 错误 / 0 警告）；`dotnet test win/tests/NexShell.Tests.csproj -c Release --nologo`（133/133，原 125 + 新增 8）；`git diff --check` 与 `check-product-version.sh` 通过
- NRP-3 本轮实跑：`dotnet build win/NexShell.csproj -c Release -f net10.0-windows -r win-x64 --nologo`（0 错误 / 0 警告）；`dotnet test win/tests/NexShell.Tests.csproj -c Release --nologo`（137/137，原 133 + 新增 4）；`git diff --check` 通过
- NRP-3 补充 R007 实跑：`dotnet build win/NexShell.csproj -c Release -f net10.0-windows -r win-x64 --nologo`（0 错误 / 0 警告）；`dotnet test win/tests/NexShell.Tests.csproj -c Release --nologo`（141/141，原 137 + 新增 4）；`git diff --check` 通过
- 历史验证命令：`dotnet build win/NexShell.csproj -c Release`、`dotnet test win/tests/NexShell.Tests.csproj -c Release`、`bash scripts/check-product-version.sh`
- 历史检查：全仓库无旧品牌字符串匹配；新仓库无 `mac/` 与 macOS CI

## Next Action

本轮 R007 半开可观测判定 + 人工测试受限清单已提交推送（`b09e57b`，工作区 CLEAN）。NRP-3 剩余项（底层 I/O 终止、连接取消、WebView2 恢复、R016 焦点）及全部人工/GUI 测试（见 `NRP_MANUAL_TEST_PENDING.md`）受 D-NRP-15/16/18 与 NRP-1B 实测门禁约束，暂缓；不主动进入 NRP-4/5。用户明确人工测试当前做不了，后续构建/使用发现问题按新切片登记处理。GUI 诊断运行验收与整改前基线仍 `Not Executed / Pending GUI`。不合并 `main`、不 bump 版本、不发布 `0.2.2`。跨机器接力以 `origin/dev` 当前 HEAD 为准（`git pull` 后 `git log -1` 核对）。
