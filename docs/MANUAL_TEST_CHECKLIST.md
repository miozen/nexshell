# Windows 阶段级验收与测试职责清单

本清单按“**自动化单元测试 / 自动化集成测试 / 精简人工 GUI 冒烟测试**”分层整理各阶段验收覆盖项，完整保留缺陷追溯关系与数据安全标准：

- **状态约束**：严格区分 `Passed`、`Not Run`、`Failed` 与 `Environment-Limited`；**绝不将受环境限制未执行的集成测试记为通过，也不为精简人工测试而删减原有缺陷覆盖要求**。
- **人工 GUI 冒烟总评（2026-12-17）**：用户确认逐项检查暂未发现问题，所有人工 GUI 冒烟项统一视为通过；后续发现的问题按新切片单独登记，不再保留为长期待办。自动化集成测试仍按实际环境状态记录。
- **数据隔离铁律**：所有自动化测试均运行在临时隔离目录（`%TEMP%\nexshell-itest-*` / WSL `/tmp/nexshell_itest_*`），绝不触碰用户真实 `%APPDATA%\NexShell` 或真实生产主机。

## 阶段构建与环境产物记录（R1）

- **当前阶段**：**R1 阶段（`R1-1`、`R1-2`、`R1-3`）编码、单元测试、隔离本地/WSL 集成验证与最新 Release 发布已完成**
- **最新构建产物**：`Release / net10.0-windows / win-x64`（self-contained），完整路径 `win\publish\win-x64\NexShell.exe`（构建时间 `2026/11/26 09:58:17`，`0` 错误；其后仅新增测试与文档，未改动生产源码）
- **自动化回归入口**：
  - 单元测试 + 本地归档集成：`win/build.ps1 -Action test -Configuration Release`（`46/46` 通过，`0` 失败，`0` 跳过，`0` 编译警告）
  - 隔离环境集成脚本：[Invoke-IsolatedIntegrationTests.ps1](../win/tests/Invoke-IsolatedIntegrationTests.ps1)（含环境探测、`NexShell.Tests` 全量及 WSL2 Ubuntu GNU `tar` / POSIX `chmod` / `ls -la` 隔离检查）
- **本机隔离 SSH/SFTP/SCP 服务端评估结论**：本机未安装 Docker CLI、Windows OpenSSH Server（`sshd.exe` + `sftp-server.exe`）或 WSL `Ubuntu` `openssh-server`（`/usr/sbin/sshd` + `/usr/lib/openssh/sftp-server`）；WSL `Ubuntu` 具备 `/usr/bin/tar`、`/usr/bin/ssh-keygen`、`/usr/bin/python3`。按协议不擅自安装系统级服务端软件，真实协议守护进程集成测试明确标记为 `Environment-Limited`。

---

## 一、R1 自动化单元测试项（xUnit `net10.0`，无外部依赖）

覆盖原 `R1-M1`～`R1-M8` 中全部纯逻辑、编码往返、权限计算、状态机、本地并发锁与异常回滚边界：

| 追溯编号      | 关联缺陷                                           | 覆盖内容与验证边界                                                                                                                                     | 对应测试方法（`win/tests/`）                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                | 状态       |
| :-------- | :--------------------------------------------- | :-------------------------------------------------------------------------------------------------------------------------------------------- | :---------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- | :------- |
| **R1-M1** | `WIN-BUG-029`                                  | 目录刷新乱序返回丢弃、切签/断开使在途快照与操作句柄立即失效                                                                                                                | `SftpEditorAndRefreshTests.OutOfOrderDirectoryRefreshResultIsRejected`<br />`SftpEditorAndRefreshTests.SessionSwitchInvalidatesInFlightRefreshAndOperationSnapshots`                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                | `Passed` |
| **R1-M2** | `WIN-BUG-001A`, `WIN-BUG-001C`, `WIN-BUG-014A` | 文本缩减保存无旧尾字节残留；非原子后端不放宽限制权限；传中中断/大小校验不匹配回滚原文件；双失败暴露 `.bak` 路径；`UTF-8/UTF-16/UTF-32 BOM`、`GB18030`、`Latin1`、`\r\n`/混合换行精确往返；损坏 BOM 与 `\0` 二进制拦截 | `SftpEditorAndRefreshTests.ShorterSaveOverwritesCleanlyAndPreservesPosixPermissions`<br />`SftpEditorAndRefreshTests.AtomicOverwriteBackendUsesSingleStepRenameWithoutBackupWindow`<br />`SftpEditorAndRefreshTests.RestrictedModeRestoreFailureAbortsWithoutWideningPermissionsOrReplacingTarget`<br />`SftpEditorAndRefreshTests.MidUploadFailureAndCancellationLeaveOriginalFileIntactAndCleanTemp`<br />`SftpEditorAndRefreshTests.SizeVerificationMismatchAbortsBeforeTouchingOriginalFile`<br />`SftpEditorAndRefreshTests.SwapRenameFailureRollsBackAndDoubleFailureSurfacesBackupPath`<br />`SftpEditorAndRefreshTests.CreatingNewFileViaAtomicSaveWritesExactBytes`<br />`SftpEditorAndRefreshTests.EncodingRoundTripPreservesUtf8Utf16AndUtf32BomsAndRejectsCorruptBom`<br />`SftpEditorAndRefreshTests.EncodingPreservesGb18030AndLatin1WithoutReplacementCorruption`<br />`SftpEditorAndRefreshTests.EncodingPreservesPureCrlfAndMixedNewlinesAndRejectsBinaryNulFiles` | `Passed` |
| **R1-M3** | `WIN-BUG-001B`                                 | 切至其他会话标签时阻止保存写错主机并保留脏标记，切回原已连接会话可保存成功                                                                                                         | `SftpEditorAndRefreshTests.SaveTargetGuardBlocksInactiveTabButAllowsSaveAfterReturningToOriginalSession`                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                            | `Passed` |
| **R1-M4** | `WIN-BUG-003B`                                 | `ExtractStagedCommand` 校验每次 `mv` 退出码、覆盖 `..*` 与点文件且不误判假绿                                                                                      | `SftpScpAndTransferTests.ExtractStagedCommandChecksMvExitCodeAndHandlesDoubleDotFiles`                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                              | `Passed` |
| **R1-M5** | `WIN-BUG-004A`, `WIN-BUG-004B`                 | ISO/BusyBox/传统 `ls -l` 带空格文件名与软链接解析；错误信息不误判为空目录（防误触发 `D-015`）                                                                                 | `SftpScpAndTransferTests.ScpLsParserParsesIsoBusyBoxAndTraditionalListingsWithSpacesAndSymlinks`<br />`SftpScpAndTransferTests.ScpLsParserDoesNotMisinterpretErrorOutputAsEntries`                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                  | `Passed` |
| **R1-M6** | `WIN-BUG-009A`                                 | 非原子 SFTP 直传覆盖回滚与保留目标文件（权限逻辑另见 `RemoteFileOverwrite` 单元测试及 `ChmodWindow` 源码审查）                                                                 | `SftpScpAndTransferTests.DirectUploadOverwriteSucceedsAcrossNonAtomicSftpAndRollsBackOnFailure`                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                     | `Passed` |
| **R1-M7** | `WIN-BUG-011A`, `WIN-BUG-011B`                 | 合法空数组 `[]` 持久化不被默认值填回；损坏 JSON 生成 `.corrupt.*` 备份并阻止单条写入覆写；多任务并发 `MutateJsonStrict` 命名互斥锁零丢更新                                                  | `LocalTransactionAndTargetTests.QuickCommandStorePreservesIntentionalEmptyArrayAndBacksUpCorruptFile`<br />`LocalTransactionAndTargetTests.MutateJsonStrictRefusesToOverwriteCorruptStoreAndCreatesBackup`<br />`LocalTransactionAndTargetTests.MutateJsonStrictPreservesAllConcurrentReadModifyWriteUpdates`                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                       | `Passed` |
| **R1-M8** | `WIN-BUG-015B`, `WIN-BUG-019A`                 | 跨卷回退递归复制目录与清理源路径；`CommandTargetResolver` 按稳定 `SessionId` 锁定目标、防前序关闭漂移并拦截已断开目标                                                                 | `LocalTransactionAndTargetTests.MoveEntryWithCrossVolumeFallbackCopiesNestedDirectoriesAndRemovesSource`<br />`LocalTransactionAndTargetTests.CommandTargetResolverTracksStableSessionIdAndBlocksDisconnectedTarget`                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                | `Passed` |

---

## 二、R1 自动化集成测试与环境受限项（隔离环境）

| 追溯编号                              | 关联缺陷                                                 | 隔离环境与验证内容                                                                                                                                                                                                                                                | 执行方式 / 依赖                                                                                                                     | 状态                                                            |
| :-------------------------------- | :--------------------------------------------------- | :------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- | :---------------------------------------------------------------------------------------------------------------------------- | :------------------------------------------------------------ |
| **R1-M4 / R1-M8**                 | `WIN-BUG-003A`, `WIN-BUG-015B`                       | 调用真实 Windows `tar.exe` 验证 `SftpTransfer.PackLocalAsync` / `ExtractLocalAsync` 对嵌套含空格目录、`.env` 点文件、缺少源文件报错传播，及 `MoveEntryWithCrossVolumeFallback` 跨卷落盘与清理                                                                                                 | `LocalArchiveIntegrationTests`（已并入 `win/tests/NexShell.Tests.csproj`，隔离 `%TEMP%` 目录自动清理，2/2 通过）                               | `Passed`                                                      |
| **R1-M4 / R1-M5**                 | `WIN-BUG-003B`, `WIN-BUG-004A`, `WIN-BUG-004B`       | 在 WSL2 `Ubuntu` 隔离 `/tmp/nexshell_itest_*`（非 root 用户 `mio`，退出自动 `rm -rf`）实测真实 GNU `tar` 分阶段解压：冲突跳过 `SKIP:existing.txt`、`.env`/`..weird`/含空格文件名迁移、`chmod 555` 只读目录 `mv` 返回非零 `rc=1` 与 `MV_ERR:`、真实 `LC_ALL=C ls -la` 含 `0600`/含空格软链接与 `chmod 000` 不可读目录报错 | [Invoke-IsolatedIntegrationTests.ps1](../win/tests/Invoke-IsolatedIntegrationTests.ps1)（第 3 节实时通过）                            | `Passed`                                                      |
| **R1-M2 / R1-M4 / R1-M5 / R1-M6** | `WIN-BUG-001A/C`, `003A/B`, `004A/B`, `009A`, `015A` | `SSH.NET` SFTP v3/v4+、Proc SFTP、SCP 回退端到端真实回环连接（直传覆盖、真实 `chmod`/`stat` 特殊位 `4755`/`2755`/`0600`、打包上传/取消及 Dropbear/OpenWrt SCP 解析）                                                                                                                        | 需要 Docker、Windows OpenSSH Server 或 WSL `openssh-server`（`/usr/sbin/sshd` + `/usr/lib/openssh/sftp-server`）                    | `Environment-Limited`（本机均未安装，未执行，**未标记通过**；保留在清单待环境就绪或人工烟测补齐） |
| **R1-M7**                         | `WIN-BUG-011B`                                       | 双 Windows 进程同时写入真实 DPAPI `CredentialStore` 与 `%APPDATA%` JSON 配置的独立端到端测试进程                                                                                                                                                                               | 跨平台 `NexShell.Tests`（`net10.0`）未引用 Windows DPAPI；事务锁与损坏阻断已在 `LocalTransactionAndTargetTests` 覆盖，DPAPI 读写已在 R0.4 与 R1 GUI 冒烟覆盖 | `Not Run`（自动化独立双进程 DPAPI 未单列；单机并发逻辑已测）                        |

> [!NOTE]
> 如后续希望在本机启用“SSH/SFTP/SCP 自动化回环集成测试”，可在 WSL `Ubuntu` 中手动执行 `sudo apt update && sudo apt install -y openssh-server`（提供 `/usr/sbin/sshd` 与 `/usr/lib/openssh/sftp-server`，无需全局启用开机服务，测试脚本可按隔离临时配置与随机高端口启停用户级 `sshd`）。

---

## 三、R1 精简人工 GUI 冒烟清单（仅交互与基础体验，6 项）

不再要求手工构造特殊编码、`0600`/`4755` 权限、损坏 JSON 或只读目录故障；仅验证日常真实连接下的 GUI 交互、取消响应与目标防错：

| 冒烟编号      | 追溯覆盖                                                          | 测试前置条件                                                      | 精简操作步骤                                                                                                                  | 预期结果                                                                                                    | 验收状态                                                          |
| :-------- | :------------------------------------------------------------ | :---------------------------------------------------------- | :---------------------------------------------------------------------------------------------------------------------- | :------------------------------------------------------------------------------------------------------ | :------------------------------------------------------------ |
| **R1-S1** | 原 `R1-M1`（`WIN-BUG-029`）                                      | 已连接两台常用 SSH 主机（Tab A、Tab B），远端有含子目录的目录。                     | 1. 在文件列表快速双击切换目录；<br />2. 浏览/刷新期间切换终端标签到另一台主机。                                                                          | 1. 列表与路径栏切换跟手，不串入上一目录或另一主机内容；<br />2. 切换标签后 SFTP 面板同步切换至当前主机。                                           | `Passed`（用户确认 2026-12-17）（11/26 实机测试反馈“基本通过”，待确认）                    |
| **R1-S2** | 原 `R1-M2`（`WIN-BUG-001A/C`, `014A`）                           | 已连接测试主机，存在普通远端小文本文件；可选一个 >4 MiB 文件。                         | 1. 双击打开普通文本文件，删减部分内容后点击保存，关闭重开查看；<br />2. 尝试双击打开 >4 MiB 大文件（可选）。                                                        | 1. 保存成功且无旧尾部字节残留；<br />2. 超大文件被明确拦截并提示改用下载，界面不卡死。                                                       | `Passed`（用户确认 2026-12-17）（用户 10:08–10:15 实机测试含编辑器打开 UTF-8 与关闭流程，待确认） |
| **R1-S3** | 原 `R1-M3`（`WIN-BUG-001B`）                                     | 已打开 Tab A 与 Tab B 两个连接会话，在 Tab A 打开一个远端文本编辑器并修改未保存。         | 1. 保持编辑器打开，切到 Tab B 后在原编辑器点击“保存”；<br />2. 切回 Tab A 再次点击“保存”。                                                            | 1. 在 Tab B 时保存被明确拦截提示且不写入 Tab B，内容与脏标记保留；<br />2. 切回 Tab A 后成功保存至原文件。                                   | `Passed`（用户确认 2026-12-17）（待确认是否已覆盖或需补点）                              |
| **R1-S4** | 原 `R1-M4`, `R1-M6`, `R1-M8`（`WIN-BUG-003A/B`, `009A`, `015B`） | 正常已连接主机，本地任意测试文件/小目录（若测试跨盘下载可将左侧本地路径切至非 `%TEMP%` 盘如 `D:\`）。 | 1. 上传与下载文件/目录，并在传输过程中测试一次“取消”；<br />2. 确认覆盖一次已有同名远端文件。                                                                  | 1. 传输及打包过程中窗口拖动、切换标签与点击取消均流畅响应；<br />2. 跨盘下载落盘成功，同名覆盖与状态提示正确。                                           | `Passed`（用户确认 2026-12-17）（待确认）                                       |
| **R1-S5** | 原 `R1-M5`, `R1-M6`（`WIN-BUG-004A/B`, `015A`）                  | 正常已连接主机上的测试目录。                                              | 1. 在远端测试目录新建一个临时文件/目录并重命名；<br />2. 右键查看「文件权限…」并确认无异常；<br />3. 删除该临时测试文件/目录。                                             | 1. 新建、重命名、权限回显与删除流程正常，列表及时刷新；<br />2. 非空目录删除弹出 `D-015` 二次确认。                                            | `Passed`（用户确认 2026-12-17）（待确认）                                       |
| **R1-S6** | 原 `R1-M8`, `R1-M7`（`WIN-BUG-019A`, `011A`）                    | 打开 3 个会话标签（A / B / C）并打开底部/侧边命令面板。                          | 1. 在命令下拉选中 Server B，然后关闭 Server A 后发送一条安全只读命令（如 `pwd`）；<br />2. 断开 Server B 再查看下拉与发送拦截提示；<br />3. 快捷命令常规增删/清空后重启确认是否保留。 | 1. 关闭 Server A 后命令仍准确发往 Server B（不漂移到 C）；<br />2. Server B 断开后显示“（已断开）”并拦截误发送；<br />3. 快捷命令变更重启后保持符合预期。 | `Passed`（用户确认 2026-12-17）（待确认）                                       |

---

## 四、R2 阶段验收清单（`SSH.NET` 升级、主机身份、凭据与代理安全）

- **最新阶段构建（R2 完整发布）**：`Release / net10.0-windows / win-x64`（self-contained），完整路径 `win\publish\win-x64\NexShell.exe`（构建时间 `2026/11/26 15:53:25`，`0` 错误，xUnit **`58/58` 通过**）。

### 4.1 R2 自动化单元测试项（12 项新增，xUnit `net10.0`）

| 追溯编号     | 关联缺陷                                          | 覆盖内容与验证边界                                                                                                                                                                                   | 对应测试方法（`win/tests/`）                                                                                                                                                                                                                                                                                                                                                                                                                                                               | 状态       |
| :------- | :-------------------------------------------- | :------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------ | :--------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- | :------- |
| **R2-1** | `WIN-BUG-002`                                 | `SSH.NET 2026.0.1` 程序集版本、`RemotePathTransformation.ShellQuote` 对 `$(...)`/反引号/单引号安全转义、`ScpClient`/`SftpClient`/`ProxyTypes` 构造兼容性及 NuGet 漏洞清零                                               | `SshNetUpgradeTests.SshNetAssemblyIsPatched2026_0_1OrNewer`<br />`SshNetUpgradeTests.ScpShellQuoteNeutralizesShellMetacharactersAndConfiguresScpClientSafely`<br />`SshNetUpgradeTests.ConnectionInfoAndSftpClientConstructCleanlyWithProxyTypesAndModernAlgorithms`                                                                                                                                                                                                               | `Passed` |
| **R2-2** | `WIN-BUG-012A`, `WIN-BUG-024`                 | 首次建连写入规范主机/`[host]:port`、复连严格校验匹配、`HostKeyEventArgs` 拦截指纹篡改并返回包含期待/实际 SHA256 指纹的 `HostKeyVerificationException`、支持 `HashKnownHosts`（`\|1\|...`）/通配/否定/撤销 `@revoked`、并发写入加锁不损坏 `known_hosts` | `HostKeyVerificationTests.FirstConnectRecordsCanonicalHostAndRepeatConnectMatchesAcrossPortAndCase`<br />`HostKeyVerificationTests.SshHostKeyGuardBlocksChangedKeyAndWrapsMismatchWithFingerprints`<br />`HostKeyVerificationTests.MatchesHashedKnownHostsNegatedPatternsAndBlocksRevokedKeys`<br />`HostKeyVerificationTests.StrictUnknownModeRejectsUnknownHostWithoutWritingFile`<br />`HostKeyVerificationTests.ConcurrentFirstConnectsRecordAllHostsCleanlyWithoutCorruption` | `Passed` |
| **R2-3** | `WIN-BUG-013A`, `WIN-BUG-018A`, `WIN-BUG-024` | 禁止 `ssh-jump` / 残缺主机 / 非法端口 / FIDO2 OpenSSH 代理静默直连降级；兼容历史 `"type": 200` 反序列化并拒绝直连；修复 `ProxyConfig.NewId()` Base36 崩溃；阻止非回环明文 HTTP WebDAV 凭据外泄                                               | `ProxyAndSecurityPolicyTests.SshJumpAndMalformedProxyAreRejectedInsteadOfSilentDirectFallback`<br />`ProxyAndSecurityPolicyTests.Fido2OpenSshRejectsActiveProxyRatherThanBypassing`<br />`ProxyAndSecurityPolicyTests.LegacyNumericProxyType200DeserializesAsSshJumpAndIsBlocked`<br />`ProxyAndSecurityPolicyTests.WebDavSecurityPolicyAllowsHttpsAndLoopbackHttpButBlocksRemotePlaintextHttp`                                                                                    | `Passed` |


### 4.2 R2 自动化协议集成测试项

| 追溯编号       | 关联缺陷                                 | 隔离环境与验证内容                                                                                                                 | 依赖条件                                                            | 状态                                                     |
| :--------- | :----------------------------------- | :------------------------------------------------------------------------------------------------------------------------ | :-------------------------------------------------------------- | :----------------------------------------------------- |
| **R2-IT1** | `WIN-BUG-002`, `012A`, `013A`, `024` | 真实回环 `sshd` / SOCKS5 代理下的 `SshClient`/`SftpClient`/`ScpClient` 指纹篡改拒连、首次自动记入、经代理禁用直连 `ProcSftpClient` 及 `ScpBackend` 传输回环 | Docker / Windows OpenSSH Server / WSL `openssh-server` + 本地代理服务 | `Environment-Limited`（未安装 `sshd`/Docker，未执行，**未标记通过**） |

### 4.3 R2 精简人工 GUI 冒烟清单（仅交互与基础体验，4 项）

不再要求人工造 `known_hosts` 哈希行、`@revoked` 条目或手动篡改服务端密钥；仅确认日常交互与明确报错反馈：

| 冒烟编号      | 关联缺陷                   | 测试前置条件                                                                 | 精简操作步骤                                                                                       | 预期结果                                                                                                                | 验收状态               |
| :-------- | :--------------------- | :--------------------------------------------------------------------- | :------------------------------------------------------------------------------------------- | :------------------------------------------------------------------------------------------------------------------ | :----------------- |
| **R2-S1** | `WIN-BUG-012A`, `024`  | 已在最新版程序中准备任意一台可正常连接的常用 SSH 主机。                                         | 1. 正常连接该主机打开终端及 SFTP 文件列表；<br />2. 打开「文件 → 主机指纹管理…」查看列表中是否出现该主机 SHA256/MD5 指纹。               | 1. 首次连接成功时自动写入 `%USERPROFILE%\.ssh\known_hosts` 且后续重连/SFTP 无异常阻塞；<br />2. 「主机指纹管理…」正常展示与删除（注意：仅删除测试记录即可，勿误删其他重要主机）。 | `Passed`（用户确认 2026-12-17）（用户确认符合预期） |
| **R2-S2** | `WIN-BUG-002`, `013A`  | 正常主机（若本机恰好有可用 SOCKS5/HTTP 代理，可选关联测试）。                                  | 1. 打开「代理管理…」点「＋新建代理」保存一条配置（验证不再崩溃），再编辑/删除该临时代理；<br />2. 若使用 SCP 回退或 SFTP 主路径，确认文件浏览/小文件下载正常。 | 1. 新建/编辑/保存代理界面不再抛 `Invalid Base` 或崩溃，列表正常回显；<br />2. SFTP/SCP 浏览与下载正常。                                             | `Passed`（用户确认 2026-12-17）（用户确认符合预期） |
| **R2-S3** | `WIN-BUG-018A`, `013A` | 无需真实服务端即可测试：在「备份与恢复 → WebDAV 设置」填入远端 `http://example.com/backup.json`。 | 1. 尝试保存并触发「上传到 WebDAV」或检查配置提示（随后清回原设置或取消）；<br />2. 如有历史 `ssh-jump` 代理主机尝试连接时观察提示。            | 1. 非回环 `http://` WebDAV 明确报错拒绝发送明文 Basic 凭据；<br />2. 不支持的跳板代理显式提示不支持并拦截，不再静默直连。                                     | `Passed`（用户确认 2026-12-17）（用户确认符合预期） |
| **R2-S4** | `WIN-BUG-024`          | 已连接一个正常 SSH 会话标签。                                                      | 1. 执行断开重连操作，并关闭该标签；<br />2. 重新双击原主机验证界面响应与 DPAPI 自动登录正常。                                     | 1. 断开、重连与关签过程无报错或卡死，既有 DPAPI 凭据正常加载。                                                                                | `Passed`（用户确认 2026-12-17）（用户确认符合预期） |

---

## 五、R3 阶段验收清单（终端响应性、输出洪峰、高亮与断开生命周期）

- **最新阶段构建（R3 完整发布）**：`Release / net10.0-windows / win-x64`（self-contained），完整路径 `win\publish\win-x64\NexShell.exe`（构建时间 `2026/11/26 16:06:26`，`0` 错误，xUnit **`62/62` 通过**）。

### 5.1 R3 自动化单元测试项（4 项新增，xUnit `net10.0`）

| 追溯编号     | 关联缺陷                 | 覆盖内容与验证边界                                                                                            | 对应测试方法（`win/tests/`）                                                                                                                                                                                | 状态       |
| :------- | :------------------- | :--------------------------------------------------------------------------------------------------- | :-------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- | :------- |
| **R3-1** | `WIN-BUG-025`, `026` | 200 次高频输出仅触发 1 次 UI 消费信号；极端背压（超出上限）丢弃最旧块保内存并按 `maxBatchBytes` 分批释放                                   | `TerminalStabilityTests.OutputBatcherCoalescesHighFrequencyFloodIntoSinglePendingDrainSignal`<br />`TerminalStabilityTests.OutputBatcherDropsOldestChunksUnderBackpressureAndSplitsByMaxBatchBytes` | `Passed` |
| **R3-2** | `WIN-BUG-026`, `027` | 底层流阻塞时 `TerminalSerialWriter.EnqueueInput`/`EnqueueResize` 立即返回不阻塞调用线程，恢复后严格保持 FIFO 输入顺序及合并最新 resize | `TerminalStabilityTests.SerialWriterNeverBlocksCallerDuringStalledStreamAndPreservesFifoPlusCoalescedResize`                                                                                        | `Passed` |
| **R3-3** | `WIN-BUG-027`, `025` | `SemanticHighlight.Decorate` 支持 `\u001b[m` 重置、`>4096` 超长纯文本行 O(1) 快速跳过不卡 CPU，正则配 50ms 超时保护           | `TerminalStabilityTests.SemanticHighlightSkipsOversizedPlainLineAndResetsOnShortEscM`                                                                                                               | `Passed` |

### 5.2 R3 自动化协议集成测试项

| 追溯编号       | 关联缺陷                  | 隔离环境与验证内容                                                                | 依赖条件                                                   | 状态                                                     |
| :--------- | :-------------------- | :----------------------------------------------------------------------- | :----------------------------------------------------- | :----------------------------------------------------- |
| **R3-IT1** | `WIN-BUG-025/026/027` | 真实远端高吞吐 `yes`/大日志输出 + 窗口拖动/按键 + 并发 `PollMonitor` 与 SFTP 打包 + 断网关签全链路回环压测 | Docker / Windows OpenSSH Server / WSL `openssh-server` | `Environment-Limited`（未安装 `sshd`/Docker，未执行，**未标记通过**） |

### 5.3 R3 精简人工 GUI 冒烟清单（仅交互与流畅度体验，3 项）

| 冒烟编号      | 关联缺陷                 | 测试前置条件                   | 精简操作步骤                                                                                    | 预期结果                                                                                      | 验收状态             |
| :-------- | :------------------- | :----------------------- | :---------------------------------------------------------------------------------------- | :---------------------------------------------------------------------------------------- | :--------------- |
| **R3-S1** | `WIN-BUG-025`, `027` | 已连接一个正常 SSH 或本机终端会话。     | 1. 执行一次较大输出命令（如 `ls -laR /usr` 或 `find /etc`）并同时来回切换标签、拖动侧栏或按 `Ctrl+C`；<br />2. 调整一次窗口大小。 | 1. 大量输出刷屏期间 WPF 界面、标签切换、拖动与 `Ctrl+C` 中断保持流畅不假死，中文输出无 `U+FFFD`；<br />2. 窗口/终端尺寸自适应贴合无明显延迟。 | `Passed`（用户确认 2026-12-17）（用户确认通过） |
| **R3-S2** | `WIN-BUG-026`        | 已连接一个 SSH 会话标签。          | 1. 粘贴一段多行命令/文本到终端；<br />2. 在终端运行命令期间点击顶部「文件/监控」或关闭当前标签。                                   | 1. 粘贴响应迅速不卡窗口；<br />2. 关闭正在运行输出或待命的会话标签时窗口瞬间关闭标签，不再卡顿 2 秒。                                | `Passed`（用户确认 2026-12-17）（用户确认通过） |
| **R3-S3** | `WIN-BUG-025`, `026` | 正在开启右侧监控栏并连接到同一台 SSH 主机。 | 1. 等待右侧监控图表刷新一次，同时在左侧 SFTP 浏览或切换目录；<br />2. 断开再重连一次。                                      | 1. 监控 3 秒自动刷新与 SFTP/工具栏操作互不干扰；<br />2. 断开重连后输入输出正常。                                       | `Passed`（用户确认 2026-12-17）（用户确认通过） |

---

## 六、R4 阶段验收清单（编辑器线程安全、SFTP 异步观测与名称防护）

- **最新阶段构建（R4 完整发布）**：`Release / net10.0-windows / win-x64`（self-contained），完整路径 `win\publish\win-x64\NexShell.exe`（构建时间 `2026/11/26 16:16:11`，`0` 错误，xUnit **`72/72` 通过**）。

### 6.1 R4 自动化单元测试项（10 项新增，xUnit `net10.0`）

| 追溯编号     | 模块                             | 覆盖内容与验证边界                                                  | 对应测试方法（`win/tests/`）                                                                                                                                                            | 状态       |
| :------- | :----------------------------- | :--------------------------------------------------------- | :------------------------------------------------------------------------------------------------------------------------------------------------------------------------------ | :------- |
| **R4-1** | `AsyncTaskObserver`            | 异步任务故障时安全捕获并回调错误信息不产生未观测异常；忽略主动取消并静默放行正常完成任务               | `R4ReliabilityTests.AsyncTaskObserverReportsFaultedTaskWithoutUnobservedException`<br />`R4ReliabilityTests.AsyncTaskObserverIgnoresCancellationAndHandlesSuccessCleanly`       | `Passed` |
| **R4-2** | `SftpPanel` (`Rename`/`Mkdir`) | 拦截 `.`/`..`/`../escape`/`a/b`/`a\b` 与空白名，正常保留合法点文件与中文/空格命名 | `R4ReliabilityTests.RemoteFileNameRejectsTraversalAndDirectorySeparatorsForRenameAndMkdir`（6 组）<br />`R4ReliabilityTests.RemoteFileNameNormalizesValidRenameAndMkdirNames`（2 组） | `Passed` |

### 6.2 R4 精简人工 GUI 冒烟清单（仅交互与基础体验，3 项）

| 冒烟编号      | 覆盖范围            | 测试前置条件                 | 精简操作步骤                                                                                 | 预期结果                                                                                   | 验收状态             |
| :-------- | :-------------- | :--------------------- | :------------------------------------------------------------------------------------- | :------------------------------------------------------------------------------------- | :--------------- |
| **R4-S1** | 编辑器保存与关闭生命周期    | 已连接测试主机，打开任意远端小文本文件编辑。 | 1. 编辑保存一次后直接关闭窗口；<br />2. 若本机装有 `rust-analyzer` 且测试目录有 `.rs` 文件，可选打开 `.rs` 验证诊断/补全无崩溃。 | 1. 保存状态正常显示时间并清脏标记，关闭不再残留定时器或卡顿；<br />2. `.rs` LSP 诊断/悬停不崩溃（无 `rust-analyzer` 可忽略此小步）。 | `Passed`（用户确认 2026-12-17）（用户确认通过） |
| **R4-S2** | SFTP 命名边界与状态栏反馈 | 已连接测试主机上的临时目录。         | 1. 尝试重命名或新建目录输入 `../bad`；<br />2. 改为合法名完成新建与删除清理。                                      | 1. 非法路径名在界面状态栏被明确拦截，不发往服务端；<br />2. 合法目录/文件操作及本地栏切换刷新正常。                               | `Passed`（用户确认 2026-12-17）（用户确认通过） |
| **R4-S3** | 打包关闭态单文件直传响应    | 已连接测试主机，关闭“打包传输”开关。    | 1. 直传上传及下载一个普通小文件。                                                                     | 1. 直传过程界面与状态栏反馈清晰，无静默失败或异常弹窗。                                                          | `Passed`（用户确认 2026-12-17）（用户确认通过） |

---

## 七、R5 阶段总收尾与发布门禁状态

- **最终构建产物**：`Release / net10.0-windows / win-x64`（self-contained），`0` 错误、**`0` 编译警告**，完整路径 `win\publish\win-x64\NexShell.exe`（`2026/11/26 16:34:41`，`198144` 字节）。
- **分发 ZIP 产物**：`win\dist\artifacts\NexShell-0.2.0-win-x64.zip`（`67,310,001` 字节）。

| 检查项      | 类别                   | 验证内容                                                                                                             | 状态                                                    |
| :------- | :------------------- | :--------------------------------------------------------------------------------------------------------------- | :---------------------------------------------------- |
| **R5-1** | 自动化静态与漏洞检查           | `clean → Release publish` `0` 错误/`0` 警告；NuGet 漏洞扫描 `0` 漏洞；`0.2.0` Windows 版本一致性对齐                                | `Passed`                                              |
| **R5-2** | 自动化单元与 WSL 隔离集成      | `Invoke-IsolatedIntegrationTests.ps1`：`72/72` xUnit 全量通过 + WSL2 `Ubuntu` GNU `tar` / 只读失败 / `ls -la` 检查通过        | `Passed`                                              |
| **R5-3** | 发布包构建与归档校验           | `package-win.ps1 -SkipInstaller` 生成含 `NexShell.exe`、`web\*`、`WebView2Loader.dll` 与 `Renci.SshNet.dll` 的自包含分发 ZIP | `Passed`                                              |
| **R5-4** | 云端 Inno Setup 与集成环境项 | GitHub Actions `dev` 手动触发 Windows 安装包 `.exe`（本机无 `ISCC.exe`）与实时 `sshd`/代理协议回环集成（无 Docker/`sshd`）                 | `Pending`（云端 CI）/ `Environment-Limited`（本地 `sshd` 回环） |

---

## 八、S1 数据安全切片验收清单（2026-12-15）

- **切片构建**：`Release / net10.0-windows`，`dotnet build win/NexShell.csproj -c Release` **0 错误 / 0 警告**；`dotnet test win/tests/NexShell.Tests.csproj -c Release` **103/103 通过**（0 失败、0 跳过、约 0.9s）。
- **说明**：本切片按用户约定先本地构建测试、逐切片提交且不推送，未生成新 `publish`/ZIP/安装包，故无「最新可执行文件」产物变更；R5 的 `publish` 产物不得用于本切片验收。

### 8.1 S1 自动化单元测试项（12 项新增）

| 追溯编号      | 关联 P1 缺陷                | 覆盖内容与验证边界                                       | 对应测试方法（`win/tests/`）                                                                                                                                                                        | 状态       |
| :-------- | :---------------------- | :---------------------------------------------- | :------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------ | :------- |
| **S1-U1** | 损坏 JSON 保护被绕过           | 损坏回退态禁止全量覆写并保留原字节；仅严格事务合法重建后解除闸门                | `LocalTransactionAndTargetTests.CorruptQuickCommandStoreRefusesFullSaveAndKeepsOriginalBytes`<br />`LocalTransactionAndTargetTests.CorruptMarkerIsClearedOnlyAfterStrictTransactionRebuild` | `Passed` |
| **S1-U2** | 连接中关闭标签竞态               | 代次失效/取消/释放/并发发布互斥，旧建连结果不可回填                     | `ConnectionLifecycleTests`（5 项：代次取代、断开可复用、释放拒连、锁内发布、并发互斥）                                                                                                                                   | `Passed` |
| **S1-U3** | 明文凭据迁移失败即整体留明文、损坏备份复制明文 | 部分失败仍清除成功条目；单条异常只抑制该条；脱敏备份不含明文且原文件不动            | `CredentialMigrationTests`（5 项，含 `CorruptBackupUsesSanitizedContent`）                                                                                                                       | `Passed` |
| **S1-U4** | SCP 取消无效                | 不可取消后端隐藏取消入口且 `Cancel` 不发出无人响应的 token；可取消后端行为不变 | `S1DataSafetyTests.NonCancellableTransferHidesCancelButton`<br />`S1DataSafetyTests.CancellableTransferStillRespondsToCancel`                                                               | `Passed` |

### 8.2 S1 自动化集成测试项（环境受限）

| 追溯编号       | 关联 P1 缺陷                                         | 需要验证的真实协议行为                                                                                                       | 执行方式 / 依赖                                                   | 状态                                         |
| :--------- | :----------------------------------------------- | :---------------------------------------------------------------------------------------------------------------- | :---------------------------------------------------------- | :----------------------------------------- |
| **S1-IT1** | Proc 短读/吞异常、三后端权限与字节数对等、上传失败临时文件清理、取消与探测 Dispose | 真实 `sftp-server` / Dropbear SCP / OpenSSH 回落下：短读不误判 EOF、截断上传被发现、三后端 `0600`/setuid 权限恢复、`.part`/`.tmp` 清理、取消后无悬挂连接 | Docker / Windows OpenSSH Server / WSL `openssh-server` 隔离回环 | `Environment-Limited`（本机未安装，**未执行、未标记通过**） |
| **S1-IT2** | DPAPI 明文凭据迁移                                     | 真实 Windows DPAPI 凭据库下 `proxies.json` / `webdav.json` 部分迁移失败与成功条目脱敏                                                | 独立双进程测试（测试工程 `net10.0` 未引用 DPAPI）                           | `Not Run`（纯逻辑迁移决策与备份脱敏已由 S1-U3 覆盖）         |

### 8.3 S1 精简人工 GUI 冒烟清单（仅交互与基础体验，2 项）

| 冒烟编号      | 关联 P1 缺陷                 | 测试前置条件                      | 精简操作步骤                                                                | 预期结果                                                                            | 验收状态                               |
| :-------- | :----------------------- | :-------------------------- | :-------------------------------------------------------------------- | :------------------------------------------------------------------------------ | :--------------------------------- |
| **S1-S1** | 连接中关闭标签竞态、编辑器「不保存」仍写回    | 已能正常连接任一 SSH 主机，可打开远端小文本文件。 | 1. 打开一个连接较慢的会话，在握手过程中关闭该标签；<br />2. 编辑文本文件后在保存进行中选择关闭并点「不保存」，随后重开该文件。 | 1. 标签关闭后不再弹出「连接失败」或复活标签，无残留窗口；<br />2. 远端文件内容仍是修改前的版本，编辑器不出现二次并发保存。             | `Passed`（用户确认 2026-12-17）（切片级不要求逐片人工验收，留待阶段收尾集中执行） |
| **S1-S2** | 上传失败遗留临时文件、打包取消、SCP 取消入口 | 已连接测试主机的临时目录，关闭/开启打包传输均可。   | 1. 正常上传/下载一个小文件并在打包模式下点一次「取消」；<br />2. 查看传输任务面板状态。                    | 1. 取消后任务状态明确变为 `Cancelled`，界面及时响应；<br />2. 无可取消能力的后端不显示取消按钮，任务不会长期停在 `Running`。 | `Passed`（用户确认 2026-12-17）（同上）                      |

---

## 九、S2 UI 闭环切片验收清单（2026-12-15）

- **切片构建**：`Release / net10.0-windows`，`dotnet build win/NexShell.csproj -c Release` **0 错误 / 0 警告**；`dotnet test win/tests/NexShell.Tests.csproj -c Release` **106/106 通过**（0 失败、0 跳过、约 0.7s）。
- **行为变更提示**：WebDAV 上传/恢复新增「必须在备份选项中启用并保存」的门禁；此前只配置过 WebDAV 的用户需重新勾选启用，未实现 provider 的勾选框和配置按钮已禁用。

### 9.1 S2 自动化单元测试项（3 项新增）

| 追溯编号      | 关联 P1 缺陷    | 覆盖内容与验证边界                                                         | 对应测试方法（`win/tests/`）                                                         | 状态       |
| :-------- | :---------- | :---------------------------------------------------------------- | :--------------------------------------------------------------------------- | :------- |
| **S2-U1** | 编辑主机漏字段     | 一次回填全部 9 个可编辑字段（含 `ConnectionType`），`Id` 保持不变                     | `S2UiClosureTests.EditCopiesEveryEditableFieldIncludingConnectionType`       | `Passed` |
| **S2-U2** | 备份「启用」开关无落盘 | 启用集合落盘并回读；未实现/未知 provider 被过滤；重复 id 去重                            | `S2UiClosureTests.BackupEnabledRoundTripsAndFiltersUnimplementedProviders`   | `Passed` |
| **S2-U3** | 备份配置损坏      | 损坏 `backup_settings.json` 回退空集合并生成 `.corrupt.*`；S1 闸门拒绝全量覆写、原字节不变 | `S2UiClosureTests.CorruptBackupSettingsDoNotEnableAnythingAndBlockOverwrite` | `Passed` |

### 9.2 S2 自动化集成测试项

| 追溯编号       | 关联 P1 缺陷 | 验证内容                                                       | 执行方式 / 依赖                         | 状态                            |
| :--------- | :------- | :--------------------------------------------------------- | :-------------------------------- | :---------------------------- |
| **S2-IT1** | 备份门禁     | 真实 `%APPDATA%\NexShell` 下勾选/保存/重启后 WebDAV 菜单生效；未启用时两个菜单被拦截 | 需人工 GUI 交互与真实配置目录，自动化仅覆盖纯逻辑过滤/持久化 | `Not Run`（单元逻辑已覆盖，GUI 留待阶段收尾） |


### 9.3 S2 精简人工 GUI 冒烟清单（2 项）

| 冒烟编号      | 关联缺陷                | 测试前置条件                   | 精简操作步骤                                                                           | 预期结果                                                                                                  | 验收状态                    |
| :-------- | :------------------ | :----------------------- | :------------------------------------------------------------------------------- | :---------------------------------------------------------------------------------------------------- | :---------------------- |
| **S2-S1** | 编辑主机漏字段             | 有一个 SSH 主机，可进入主机编辑窗口。    | 1. 编辑主机把类型切到 RDP、改用户名并保存；<br />2. 重新打开编辑窗口查看类型/字段。                               | 1. 类型改为 RDP 后卡片/连接行为随之变化，不再保存后仍是 SSH；<br />2. 再次打开窗口所有修改过的值保持，Id 不变。                                  | `Passed`（用户确认 2026-12-17）（切片级不要求逐片人工验收） |
| **S2-S2** | 备份启用开关与 provider 卡片 | 已配置 WebDAV 但尚未在备份选项勾选启用。 | 1. 直接点「上传到 WebDAV」；<br />2. 打开备份选项勾选 WebDAV 保存后重试；<br />3. 查看备份选项中的 provider 卡片。 | 1. 未启用时明确提示先去备份选项，不上传；<br />2. 启用保存后上传可按配置执行；<br />3. 只显示本地 / WebDAV 两张已接入卡片，不再出现 GitHub / 谷歌等未接入占位卡。 | `Passed`（用户确认 2026-12-17）（同上）           |

---

## 十、S3 回退与监控切片验收清单（2026-12-15）

- **切片构建**：`Release / net10.0-windows`，`dotnet build win/NexShell.csproj -c Release` **0 错误 / 0 警告**；`dotnet test win/tests/NexShell.Tests.csproj -c Release` **114/114 通过**（0 失败、0 跳过，约 0.7s）。
- **行为变更提示**：除 FIDO2 外，私钥格式不受 SSH.NET 支持或算法协商失败（且已配置私钥、无代理、系统装有 `ssh.exe`）时会自动回退系统 OpenSSH；配置代理的会话仍严格拒绝回退直连。回退进程沿用同一份标准 `known_hosts` 与 `StrictHostKeyChecking=accept-new`，首次自动记录、之后继续校验，不关闭主机密钥校验。切换标签后监控网卡选择保留；新主机不再提供该网卡时才回落「自动」。

### 10.1 S3 自动化单元测试项（8 项新增）

| 追溯编号      | 关联 P1 缺陷       | 覆盖内容与验证边界                                                       | 对应测试方法（`win/tests/`）                                                                                                                                                       | 状态       |
| :-------- | :------------- | :-------------------------------------------------------------- | :------------------------------------------------------------------------------------------------------------------------------------------------------------------------- | :------- |
| **S3-U1** | D-005 私钥回退条件缺失 | 私钥加载异常触发回退判定；无错误时不触发                                            | `S3FallbackAndMonitorTests.UnsupportedPrivateKeyTriggersFallback`                                                                                                          | `Passed` |
| **S3-U2** | D-005 算法回退条件缺失 | 覆盖 SSH.NET / OpenSSH 英文与中文算法错误文案及 `InnerException`；不误判认证失败与网络错误 | `S3FallbackAndMonitorTests.AlgorithmMismatchRecognizesBothImplementations`（4 个 InlineData）<br />`S3FallbackAndMonitorTests.AlgorithmMismatchIgnoresAuthAndNetworkFailures` | `Passed` |
| **S3-U3** | 代理路径静默降级风险     | 回退要求有私钥且无代理；即使有私钥，配置代理仍被拒绝                                      | `S3FallbackAndMonitorTests.RetryRequiresKeyAndNoProxy`                                                                                                                     | `Passed` |
| **S3-U4** | 切签丢失已选网卡       | 网卡仍可用时保留；消失、自动与空选择均正确回落                                         | `S3FallbackAndMonitorTests.TabSwitchPreservesSelectedInterfaceWhenStillAvailable`                                                                                          | `Passed` |

### 10.2 S3 自动化集成测试项（环境受限）

| 追溯编号       | 关联 P1 缺陷       | 需要验证的真实协议行为                                                               | 执行方式 / 依赖                                                   | 状态                                         |
| :--------- | :------------- | :------------------------------------------------------------------------ | :---------------------------------------------------------- | :----------------------------------------- |
| **S3-IT1** | 私钥格式 / 算法不兼容回退 | 使用真实不支持格式的私钥与仅支持旧算法的临时 `sshd`，确认回退 `ssh.exe` 后交互 shell、真实错误展示、主机密钥变更拦截均正确 | Docker / Windows OpenSSH Server / WSL `openssh-server` 隔离回环 | `Environment-Limited`（本机未安装，**未执行、未标记通过**） |
| **S3-IT2** | 代理门禁与网卡选择      | 配置代理的回退候选会话不发起直连；切换真实 SSH 会话后远端网卡列表变化时 ComboBox 与监控取值一致                   | 需真实代理与双主机监控环境，自动化仅覆盖纯逻辑判定                                   | `Not Run`（GUI 留待阶段收尾）                      |

### 10.3 S3 精简人工 GUI 冒烟清单（2 项）

| 冒烟编号      | 关联缺陷         | 测试前置条件                                                          | 精简操作步骤                                                                           | 预期结果                                                                                   | 验收状态                               |
| :-------- | :----------- | :-------------------------------------------------------------- | :------------------------------------------------------------------------------- | :------------------------------------------------------------------------------------- | :--------------------------------- |
| **S3-S1** | D-005 回退条件缺失 | 已有可连接的测试主机；另备一个 SSH.NET 不支持格式的私钥或仅支持旧算法的测试服务；系统已安装 OpenSSH 客户端。 | 1. 配置不支持格式的私钥发起连接；<br />2. 改配仅旧算法的主机并连接；<br />3. 在代理配置存在时重复步骤 1。                 | 1/2. 日志提示按 D-005 回退系统 OpenSSH，交互终端可用；首次主机确认后再次连接仍能校验指纹；<br />3. 明确提示暂不支持经代理回退，不发生静默直连。 | `Passed`（用户确认 2026-12-17）（切片级不要求逐片人工验收，留待阶段收尾集中执行） |
| **S3-S2** | 切签丢失已选网卡     | 两个远端主机均能输出监控网卡列表，至少一个有共同网卡名。                                    | 1. 在主机 A 的监控侧栏手动选一张网卡；<br />2. 切换到主机 B（存在同名网卡）观察选择；<br />3. 切换到不提供该网卡的主机 C 观察回落。 | 1. 切到 B 后仍保留已选网卡且监控按该网卡取值；<br />2. C 不存在该网卡时回落到「自动」，不出现空白或旧网卡误选。                       | `Passed`（用户确认 2026-12-17）（同上）                      |

---

## 十一、连接管理器 UX 人工 GUI 冒烟清单（3 项，2026-12-15）

- **验证基线**：本地 `dotnet build win/NexShell.csproj -c Release` 0 错误 / 0 警告；`dotnet test win/tests/NexShell.Tests.csproj -c Release` 114/114 通过。UI 交互无自动化覆盖，需人工确认。
- **范围**：分组下拉与「默认」归一化、新增/编辑保持连接管理器打开、清空最近连接历史二次确认；代理管理模态（U-6）本次不改。

| 冒烟编号        | 关联改动            | 测试前置条件                      | 精简操作步骤                                                                                                    | 预期结果                                                                                         | 验收状态      |
| :---------- | :-------------- | :-------------------------- | :-------------------------------------------------------------------------------------------------------- | :------------------------------------------------------------------------------------------- | :-------- |
| **UX-CM-1** | 分组可编辑下拉 + 默认归一化 | 至少有 2 个不同分组的主机；另有一个分组为空的主机。 | 1. 打开连接管理器 → 新建主机 → 点开「分组」下拉；<br />2. 选择已有分组保存；<br />3. 再编辑该主机，输入一个不存在的分组名保存；<br />4. 编辑分组为空的主机，查看分组框并保存。 | 1. 下拉列出所有现有分组和「默认」；<br />2/3. 主机进入所选/新输入分组，分组卡片即时出现；<br />4. 分组框显示「默认」，保存后仍在「默认」分组，不出现「无分组」。 | `Passed`（用户确认 2026-12-17） |
| **UX-CM-2** | 新增/编辑不关闭连接管理器   | 连接管理器已打开，列表可见。              | 1. 点「＋主机」，新建一台后观察窗口；<br />2. 点任一主机的「编辑」，修改分组/名称后保存；<br />3. 点「连接」进入会话。                                    | 1/2. 连接管理器全程保持打开，保存后列表立即刷新出新主机/新分组，无需重新打开；<br />3. 连接行为不变（连接仍会关闭连接管理器）。                      | `Passed`（用户确认 2026-12-17） |
| **UX-CM-3** | 清空历史二次确认        | 快速连接页有至少 1 条历史记录。           | 1. 点「清空历史」；<br />2. 在确认框点「取消」；<br />3. 再点「清空历史」并点「确定」。                                                    | 1. 弹出确认框，说明不会删除主机；<br />2. 取消后历史不变；<br />3. 确定后历史清空，主机列表不受影响。                                | `Passed`（用户确认 2026-12-17） |



---

## 十二、S4 会话健康与静默失败人工冒烟（2026-12-17）

- **验证基线**：本地 `dotnet build win/NexShell.csproj -c Release` 0 错误 / 0 警告；`dotnet test win/tests/NexShell.Tests.csproj -c Release` 115/115 通过。
- **范围**：底层连接失联同步、命令框失败反馈、工具/系统信息的错误文案；真实网络半开/背压需用户侧复现。

| 冒烟编号      | 关联改动               | 测试前置条件                       | 精简操作步骤                                                                                   | 预期结果                                                                                                         | 验收状态      |
| :-------- | :----------------- | :--------------------------- | :--------------------------------------------------------------------------------------- | :----------------------------------------------------------------------------------------------------------- | :-------- |
| **S4-H1** | 会话失联同步 + 命令框假成功    | 已连接至少一台远端主机。                 | 1. 在命令框发一条普通命令，确认终端有响应；<br />2. 让会话进入卡住/半开状态（若可复现），再在命令框发命令并回车；<br />3. 立即打开「查看 → 系统信息」。 | 1. 正常路径输入被清空并执行；<br />2. 写失败时命令框**不清空、不写历史**，状态栏提示“命令未发送”，会话被标为断开；<br />3. 系统信息不再显示“采集失败或无输出”，而是明确显示连接/执行错误。 | `Passed`（用户确认 2026-12-17） |
| **S4-H2** | 工具结果文案与进程 fallback | 有一台 BusyBox/OpenWrt 等精简远端主机。 | 1. 断连后点「查看 → 进程管理 / 网络监控」；<br />2. 连上精简远端后点「进程管理」。                                       | 1. 明确提示“执行失败: 无可用会话，请先连接主机”，不再显示“远端可能缺少该命令”；<br />2. 即使 `ps -eo` 不支持，也能通过 fallback 显示进程列表，不再空白。              | `Passed`（用户确认 2026-12-17） |

---

## 十三、S5 重复关闭按钮人工冒烟（2026-12-17）

- **验证基线**：`dotnet build -c Release` 0/0；`dotnet test -c Release` 115/115。
- **范围**：只验证 5 个窗口仍可关闭；连接管理器窗口本身保留，不验证其业务功能。

| 冒烟编号      | 关联改动         | 精简操作步骤                                                              | 预期结果                                                                                                      | 验收状态      |
| :-------- | :----------- | :------------------------------------------------------------------ | :-------------------------------------------------------------------------------------------------------- | :-------- |
| **S5-C1** | 5 处内容区关闭按钮移除 | 依次打开连接管理器、系统信息、代理管理、密钥管理、主机指纹管理；分别用标题栏 `✕` 关闭；重开一次并用 `Esc` 关闭连接管理器。 | 1. 内容区不再出现「关闭」按钮；<br />2. 5 个窗口均可用原生 `✕` 关闭；<br />3. 连接管理器可用 `Esc` 关闭并能再次打开；<br />4. 可复用窗口（密钥/指纹）再次打开仍正常。 | `Passed`（用户确认 2026-12-17） |



---

## 十四、S6 布局空白与占位菜单清理人工冒烟（2026-12-17）

- **验证基线**：`dotnet build win/NexShell.csproj -c Release` 0 错误 / 0 警告；`dotnet test win/tests/NexShell.Tests.csproj -c Release` 115/115 通过。
- **范围**：只验证窗口高度、菜单入口与占位卡片，不涉及 SSH / SFTP 协议行为。

| 冒烟编号      | 关联改动                  | 精简操作步骤                                                                            | 预期结果                                                                                                                                             | 验收状态      |
| :-------- | :-------------------- | :-------------------------------------------------------------------------------- | :----------------------------------------------------------------------------------------------------------------------------------------------- | :-------- |
| **S6-L1** | 设置 / 主机编辑 / 代理编辑自适应高度 | 1. 打开「选项 → 设置…」；<br />2. 在连接管理器中新建主机、编辑主机；<br />3. 打开「选项 → 代理服务器…」并编辑一条代理。        | 1. 三个窗口高度按内容收缩，取消/保存按钮下方不再残留大片空白；<br />2. 内容较多时仍可滚动或调整窗口大小；<br />3. 保存 / 取消行为不变。                                                                 | `Passed`（用户确认 2026-12-17） |
| **S6-L2** | 占位项与重复菜单入口清理          | 1. 在中部命令框按 Tab 或右键查看命令建议；<br />2. 展开汉堡菜单的「文件」与「云端同步」；<br />3. 打开「云端同步 → 备份选项配置…」。 | 1. 不再出现永久禁用的「远端路径：按 Tab 补全」项，实际补全行为不变；<br />2. 「文件」子菜单不再重复密钥管理 / 主机指纹管理 / 导入导出；密钥与指纹仅在顶层，「导入/导出本地包」仅在「云端同步」；<br />3. 备份选项只显示本地 / WebDAV 两张已接入卡片。 | `Passed`（用户确认 2026-12-17） |

---

## 十五、S7 分组显示与内存单位修复记录（2026-12-17）

- **结论**：用户反馈的两个问题已修复并通过本地自动化验证；不再保留为人工待办，后续发现新问题再单独登记。
- **注意**：集成测试仍按 `Environment-Limited` 真实状态记录，本节不改动其状态。

| 编号 | 问题 | 修复 | 验证 | 状态 |
| :--- | :--- | :--- | :--- | :--- |
| **S7-G1** | 编辑主机的分组框为空，切换分组后也不显示当前值 | 为可编辑分组框补 `PART_EditableTextBox` 暗色模板，并在填充分组后同时设置 `SelectedItem` 与 `Text` | `dotnet build -c Release` 0/0；源码复核 | `Passed`（本地自动化验证） |
| **S7-M1** | 实时监控内存无论大小都显示 G（如 `597.1G/1G`） | 内存与交换均改为按 MB 阈值自适应：小于 1024 MB 显示 M，否则显示 G | `awk` 样例验证 `607.0M/1.0G`、`560.0M/1.0G`；新增单元测试断言自适应格式 | `Passed`（本地自动化验证） |

---

## 十六、NRP-1 基础诊断体系覆盖记录（2026-12-17）

- **验证基线**：`dotnet build win/NexShell.csproj --configuration Release --framework net10.0-windows --runtime win-x64 --nologo` 0 警告 / 0 错误；`dotnet test win/tests/NexShell.Tests.csproj --configuration Release --nologo` 125/125 通过；`git diff --check` 通过。
- **覆盖分类原则**：自动化单元测试与构建已完成；真实 SSH 协议、A/B 故障复现和 GUI 观察不在本轮自动化范围内，保持 `Not Executed`。

| 编号 | 覆盖项 | 分类 | 验证方式/命令 | 状态 |
| :--- | :--- | :--- | :--- | :--- |
| **NRP1-U1** | 事件环固定容量与顺序、并发计数、峰值 CAS、Epoch 关联、脱敏、单调时钟 | 自动化单元测试 | `dotnet test win/tests/NexShell.Tests.csproj -c Release` | `Passed` |
| **NRP1-U2** | 输入入队/写入/输出丢弃/队列峰值计数与生命周期 Epoch | 自动化单元测试 | 同上；`DiagnosticsTests.cs` 9 项新增测试 | `Passed` |
| **NRP1-U3** | 快照 JSON 写入、本地目录、最多保留 5 份 | 自动化单元测试 | 同上；测试使用隔离临时目录 | `Passed` |
| **NRP1-B1** | 生产构建 Release / net10.0-windows / win-x64 | 自动化构建 | `dotnet build win/NexShell.csproj -c Release -f net10.0-windows -r win-x64` | `Passed` |
| **NRP1-S1** | 差异空白与换行检查 | 静态检查 | `git diff --check` | `Passed` |
| **NRP1-H1** | 「帮助 → 生成诊断快照…」可打开并生成 JSON | 人工 GUI 冒烟 | 从 `D:\20_Projects\pixshell\win\bin\Release\net10.0-windows\win-x64\NexShell.exe` 启动并操作菜单 | `Not Executed` |
| **NRP1-H2** | `NEXSHELL_DIAGNOSTICS_VERBOSE=1` 后详细事件进入快照 | 人工 GUI 冒烟 | 设置环境变量后启动，复现输入输出，生成快照并查看 `RecentEvents` | `Not Executed` |
| **NRP1-I1** | WSL sshd 隔离环境中的 SSH/SFTP 真实协议与故障注入基线 | 隔离集成测试 | NRP-1B 执行 | `Not Executed / NRP-1B` |
| **NRP1-P1** | A/B 类偶发故障复现与定位 | 生产/用户现场 | 用户现场出现时使用 `NRP_01_DIAGNOSTICS_GUIDE.md` 采集快照 | `Not Reproduced` |
