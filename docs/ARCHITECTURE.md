# NexShell 当前架构

## 定位与边界

NexShell 是 Windows 原生 SSH、SFTP 与本机终端客户端。无独立服务端、数据库或远程业务 API；业务状态存于用户本机，远程交互经 SSH/SFTP/SCP 或可选 WebDAV 备份完成。仓库仅维护 `win/`；macOS 端与 AI / Agent 桥层（含 CLI、MCP、WebSSH 及无头模式）已于 2026-12-14 移除，见 [DECISIONS.md](DECISIONS.md) 的 D-018。

## 技术栈

| 层次 | 技术 |
| --- | --- |
| 应用与终端 | C#、.NET 10 WPF、WebView2、xterm.js |
| SSH / SFTP | SSH.NET 2026.0.1；兼容性与 FIDO2 路径使用系统 OpenSSH |
| 构建 | `dotnet` / Inno Setup |

版本与依赖以 [win/NexShell.csproj](../win/NexShell.csproj) 为准。

## 模块与职责

| 模块 | 位置 | 职责 |
| --- | --- | --- |
| 应用编排 | `MainWindow*.cs`、`App.xaml.cs` | 五区 UI、会话选择、功能入口、生命周期与渲染回落 |
| 会话与终端 | `TerminalSession.cs`、`Terminal/`、`Highlight/`、`web/` | 每标签终端、SSH/本机 shell、输入输出、合批与背压、语义高亮 |
| SFTP | `SftpPanel.xaml.cs`、`Sftp/` | 远端文件系统、三后端、传输、编辑、权限与目标保护 |
| 本地数据 | `Storage.cs`、`Store/`、`Proxy/` | 主机、凭据、配置、命令、密钥、备份与主题 |
| 辅助 UI | `UI/`、`Monitor/`、`LSP/`、`Theme/` | 监控、编辑器、主题、工具与管理窗口 |
| 测试 | `tests/` | xUnit 纯逻辑回归与隔离集成脚本 |

## 关键流程

### SSH 与终端

`连接管理/快速连接 → MainWindow → TerminalSession → SSH.NET 或系统 OpenSSH → PTY shell → WebView2/xterm.js 渲染`。

每个标签持有独立会话与输出缓冲。内置引擎遇到算法协商不兼容、私钥格式不受 SSH.NET 支持或 FIDO2 硬件密钥时，按 `Terminal/OpenSshFallbackPolicy.cs` 判定后回退系统 OpenSSH；SFTP 复用主机/凭据，但建立独立连接，不与交互 shell 共用通道。代理路径由 `ProxyConnectionPolicy` 严格拒绝回退直连；回退进程沿用同一份标准 `known_hosts` 与 `StrictHostKeyChecking=accept-new`，绝不关闭主机密钥校验。

### 持久化

主机清单为 JSON（不含密码）；密码由 DPAPI 保护。应用设置和辅助数据保存在 `%APPDATA%\NexShell`；WebDAV 备份为可选远程 JSON 备份。不存在数据库或模式迁移；旧版 `proxies.json` / `webdav.json` 中的明文密码按条目独立迁移到 DPAPI（`ProxyCredentialMigration`），失败条目保留明文供下次重试，成功条目立即脱敏。损坏文件的 `.corrupt.*` 备份在含凭据时先经 `ConfigCredentialRedaction` 脱敏。

## 架构约束

- 本地优先、无服务端；密码与私钥内容不得写入日志或主机 JSON。
- 兼容旧 SSH 服务器是既有要求；回退实现必须保持认证、代理和错误语义。
- 已存在的完整同名目标默认保留；上传使用远端临时文件，完成后才改名到最终路径。
- SFTP 与终端会话独立；重连前先释放 SFTP 并取消在途探测。
- 后台建连与断开/释放可能并发：结果须凭 `Terminal/ConnectionLifecycle.cs` 的代次校验，并在其 `SyncRoot` 内发布资源；失效尝试就地释放新建的客户端/子进程，不得回填字段或启动读泵。
- 三后端通过 `IRemoteFs.TryGetPosixMode` / `TrySetPosixMode` 与统一字节数校验保持写回安全对等；不可响应取消的后端不得暴露取消入口。
- 备份 provider 的启用状态由 `Store/BackupSettingsStore.cs` 持久化；未接入真实 API 的 provider 在 UI 中不可勾选，WebDAV 上传/恢复必须先启用并保存才执行；主机编辑通过 `Store/HostEntryFields.cs` 一次性回填全部可编辑字段（Id 保持不变）。
- 切换会话标签只重置监控基线与图表，不清空用户已选网卡：`Monitor/NetworkInterfaceSelection.cs` 在网卡仍可用时保留选择，真正消失时才回落「自动」。

## 构建、运行与交付

- 版本：源码保留基线 `0.2.0`（取 `major.minor=0.2`）；CI 每次构建用 `github.run_number` 作 patch 生成三段版本 `0.2.<n>`（0.2.1、0.2.2…），注入程序集版本、安装包与产物名，不改源码。UI 通过 `MainWindow.ReadAppVersion()` 从程序集版本动态读取前三段显示，不再硬编码 `0.2.0`。本地构建可用 `-BuildVersion` 覆盖。
- 构建：`dotnet build win/NexShell.csproj -c Release`
- 测试：`dotnet test win/tests/NexShell.Tests.csproj -c Release`
- 发布：`dotnet publish win/NexShell.csproj -c Release -r win-x64 --self-contained true -o publish/win-x64`；打包见 [win/installer/package-win.ps1](../win/installer/package-win.ps1)。产物只保留一个 `NexShell-<版本>-win-x64-setup.exe`，不再生成 zip。
- 安装身份：Inno Setup `MyAppId` 为 NexShell 独立 GUID，不同于旧 PixShell，避免升级安装复用旧产品目录/开始菜单项。
- CI：[.github/workflows/build.yml](../.github/workflows/build.yml) 在 `main` push、PR(main)、tag 和手动触发时构建 Windows x64（Test、self-contained publish、Inno Setup，上传 setup.exe）；`dev` 不自动构建，需要时通过 `workflow_dispatch` 手动选择 ref。
- 监控口径：实时侧栏与「系统信息」统一为 `/proc/stat` 固定 1 秒差分 CPU（`cpu_busy`）、`/proc/loadavg` 的 awk 三值负载、`/proc/meminfo` 的 `MemAvailable` 内存；进程 TOP 用两次 `ps -eo pid,etimes,time,rss,comm` 采样按 CPU 增量排序。
