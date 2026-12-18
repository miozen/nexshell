# NRP-0 核心架构与调用链地图

> 审计基线：`dev` @ `0c62b87cc68b8c17d9ef423dc5a61c02b81f2312`（2026-12-17）。本文描述「当前代码实际实现」，非理想架构。

## 1. 核心模块架构图

```mermaid
graph TB
    subgraph UI["WPF 主程序 (MainWindow.xaml.cs, 2839 行)"]
        MW[MainWindow / 会话编排]
        CMD[命令框 CmdInput]
        MON[监控侧栏 MonitorSidebar]
        TOOL[工具面板 ToolsPanel]
        SFTPUI[SftpPanel]
        CMDP[命令板 CommandPanel]
    end

    subgraph SESSION["每标签独立会话 (TerminalSession.cs, 2103 行)"]
        TS[TerminalSession<br/>会话桥 / 连接 / 读写 / 生命周期]
        SRW[TerminalSerialWriter<br/>输入队列 + resize 合并]
        OB[TerminalOutputBatcher<br/>输出合批 + 背压丢弃]
        LC[ConnectionLifecycle<br/>代次 + 取消 + SyncRoot]
        CHREF[_channel 反射<br/>SendWindowChangeRequest]
    end

    subgraph WEB["WebView2 / xterm.js"]
        WV[WebView2 CoreWebView2]
        XT[xterm.js terminal.html<br/>scrollback 5000]
        BRIDGE[WebMessage 桥<br/>in/resize/ready/title ↔ out/status/theme/fit]
    end

    subgraph SSH["连接引擎"]
        SSHNET[SSH.NET 2026.0.1<br/>SshClient + ShellStream]
        OSS[系统 OpenSSH ssh.exe<br/>FIDO2/算法不兼容回退]
        LOCAL[本机 shell<br/>cmd.exe / powershell]
    end

    subgraph AUX["辅助功能 (共享同一 SSH 客户端的独立命令通道)"]
        EXEC[ExecAsync → _ssh.CreateCommand]
        SFTPC[SftpClient / ScpClient<br/>独立连接]
    end

    MW --> TS
    CMD -->|SendText + '\\r'| TS
    CMDS[命令板] -->|SendText| TS
    MON -->|ExecAsync| TS
    TOOL -->|ExecAsync| TS
    SFTP.ExecRunner -->|ExecAsync| TS
    TS -->|PostWebMessage| WEB
    BRIDGE -->|WebMessageReceived| TS
    TS --> SSH
    TS --> SFTP
    SR <-.输入队列.-> TS
    OB <-.输出合批.-> TS
    TS --> LC
    TS --> CHREF
```

## 2. 模块依赖关系与职责边界

| 模块 | 位置 | 依赖方向 | 职责 |
| --- | --- | --- | --- |
| MainWindow | `MainWindow*.cs` | 编排所有会话；注入 ExecRunner / SessionsProvider | 会话集合、标签生命周期、侧栏、生命周期门、命令分发、监控调度 |
| TerminalSession | `TerminalSession.cs` | 依赖 WebView2 / SSH.NET / 全部 Terminal.* | 单标签全部行为：WebView2、连接、读泵、桥、写入、输出、主题、SFTP/SCP 工厂、ExecAsync |
| TerminalSerialWriter | `Terminal/TerminalSerialWriter.cs` | 依赖注入的 `Action<byte[]>` 写入委托 | 输入 FIFO 队列 + resize 合并，后台单 worker |
| TerminalOutputBatcher | `Terminal/TerminalOutputBatcher.cs` | 依赖 notify 回调 | 输出合批、背压、丢弃策略 |
| ConnectionLifecycle | `Terminal/ConnectionLifecycle.cs` | 独立，无外部依赖 | 代次闸门（Begin/Invalidate/Dispose + SyncRoot） |
| OpenSshFallbackPolicy | `Terminal/OpenSshFallbackPolicy.cs` | 纯函数 | 回退条件判定（私钥不受支持/算法不匹配 + 无代理 + 有私钥） |
| xterm.js 页面 | `web/terminal.html` | 通过 `window.chrome.webview` 桥接 | 输入采集 `onData`、输出 `term.write`、resize、ready 握手 |

### 依赖与职责观察

- **TerminalSession 过度集中**：单个类同时承担 WebView2 生命周期（InitAsync/右键菜单/fit/主题）、连接引擎（SSH.NET/OpenSSH/本机 shell 三路径）、读泵（3 套）、JS/C# 双向消息、输入串行写入、输出合批、SFTP/SCP 客户端工厂、ExecAsync 辅助命令、resize 反射、连接生命周期。是典型的「上帝类」，但代码注释显示职责边界有清晰的分段与缩进组织，且已抽出 SerialWriter / OutputBatcher / Lifecycle / FallbackPolicy 四个协作类。
- **无跨层访问私有实现**：除 `_channel` 反射外，模块间通过公开方法与委托交互，无直接字段访问。
- **共享状态**：`_sharedEnv`（静态 WebView2 环境）、`HighlightEnabled`（静态高亮开关）、`_sharedEnv EnvLock`。会话间通过 `SessionId` 与 `HostEntry.Id` 隔离，`SourceHost`/`SessionId` 用于命令定向。
- **重复实现**：三套读泵（SSH.NET `ReadPump`、本机 `LocalReadPump`、OpenSSH `OpenSSHReadPump`）各自重复「UTF-8 跨块解码 + ANSI 完整性提取 + 高亮装饰 + 入输出缓冲」逻辑，行为一致性依赖人工同步。
- **难以独立测试**：输入写入链路、`_channel` resize、WebView2 ready 握手均耦合 UI 控件与真实连接，单元测试无法覆盖。

## 3. SSH 连接调用链

```mermaid
sequenceDiagram
    participant UI as MainWindow
    participant TS as TerminalSession.ConnectAsync
    participant LC as ConnectionLifecycle
    participant NET as SSH.NET / OpenSSH
    participant RP as ReadPump 线程
    participant OB as OutputBatcher

    UI->>TS: ConnectAsync(host,port,user,pass,key,proxy)
    TS->>LC: Begin() → ConnectionAttempt(epoch, token)
    TS->>TS: ClearScreen / Task.Run(Connect)
    TS->>NET: ResolveFast(DNS 500ms) → BuildConnectionInfo → SshHostKeyGuard.Connect
    NET-->>TS: SshClient 已连接
    TS->>NET: CreateShellStream(xterm-256color, cols, rows, ..., 4096)
    TS->>NET: KeepAliveInterval = 30s
    TS->>LC: ThrowIfStale(epoch) ×3
    TS->>TS: lock(SyncRoot) { 发布 _ssh/_shell; CacheChannelReflection; EnsureIoPipelines }
    TS->>RP: new Thread(ReadPump).Start()
    RP->>NET: shell.Read(4096) 阻塞
    RP->>OB: EnqueueOutputBytes(UTF-8 解码 + ANSI 提取 + 高亮)
    OB-->>UI: Dispatcher.BeginInvoke → DrainBatchOnUi → PostWebMessage(out)
    TS-->>UI: _connected=true, ConnectedChanged(true), FocusWhenReady()
```

**回退路径**：`Connect()` 内 `IsFIDO2Key` 或 `IsPrivateKeyUnsupported(keyLoadError)` → `ConnectViaOpenSSH`（`ssh.exe -tt -i key -o StrictHostKeyChecking=accept-new -o ServerAliveInterval=30`）；`ConnectAsync` 的 catch 过滤器 `CanRetryWithOpenSsh`（算法不匹配 + 无代理 + 有私钥）→ 同一回退。**代理路径由 `ProxyConnectionPolicy.EnsureOpenSshSupported` 严格拒绝，不静默直连。**

**关键防护点**：`Begin()` 递增 epoch 并使旧尝试失效；`ThrowIfStale` 在关键节点校验；发布资源与 `Disconnect()` 拆除共用 `SyncRoot` 互斥；失效/失败路径就地 Dispose 新建客户端（`Connect` 的 finally）。

## 4. 终端输入输出调用链（本轮最高优先级）

```mermaid
sequenceDiagram
    participant K as 键盘/命令框
    participant XT as xterm.js
    participant WV as WebView2 桥
    participant TS as TerminalSession (UI线程)
    participant SRW as SerialWriter worker
    participant NET as SSH Channel
    participant RP as ReadPump
    participant OB as OutputBatcher
    participant UI as WPF Dispatcher

    K->>XT: 键盘 / onData(data)
    XT->>WV: post({t:'in', d})
    WV->>TS: OnWebMessageReceived → WriteInput(data)
    TS->>SRW: EnqueueInput(UTF8 bytes) → 返回 true(仅入队)
    SRW->>NET: WorkerLoop: _writeBytes = WriteRawInputBytes → shell.Write+Flush (同步)
    NET->>RP: 远端 PTY/shell 输出
    RP->>OB: Enqueue(UTF-8 解码, ANSI 提取, 高亮)
    OB->>UI: notifyDrainReady → Dispatcher.BeginInvoke(Background)
    UI->>OB: DrainBatchOnUi → PostWebMessage(out, base64)
    UI->>XT: term.write(b64ToStr(d)) → 字符回显/命令输出

    Note over K,XT: 命令框路径另有 SendCurrentCommand → SendText(text+"\r")
    Note over SRW: resize 与输入共用同一 worker；写入同步阻塞会同时阻塞 resize
    Note over OB: 积压 > 2MiB 时丢弃最旧 chunk (DroppedChunkCount++)
```

**关键语义**：`EnqueueInput` 返回 `true` 仅代表入队成功，不代表底层写入完成；写失败通过 `_onWriteError` 回调 → `MarkSessionUnavailable` 异步反馈。命令框「只有真正入队/写入成功才清空并记历史」（MainWindow 1612-1621），但入队成功即会清空输入框。

## 5. 会话状态机（以实际实现为准）

```mermaid
stateDiagram-v2
    [*] --> 未连接
    未连接 --> 连接中: ConnectAsync/ConnectLocalAsync → Begin()
    连接中 --> 已连接: _connected=true + ConnectedChanged(true)
    连接中 --> 连接失败: 异常(非 Superseded)
    连接中 --> 已释放: Dispose/Disconnect → Invalidate → ThrowIfStale 中止
    已连接 --> 断开中: Disconnect (SyncRoot 内 Invalidate + 拆除)
    断开中 --> 已断开: 资源释放完成, ConnectedChanged(false)
    已连接 --> 已断开: ReadPump/Exited finally 检测失联 → MarkSessionUnavailable
    已断开 --> 连接中: ReconnectInPlaceAsync → Begin() (原地重连)
    已断开 --> 已释放: Dispose
    连接失败 --> 连接中: 重试/原地重连
    已断开 --> [*]: Dispose
```

**说明**：代码中没有显式的枚举状态机，状态由 `_connected`（volatile bool）+ `ConnectionLifecycle` 的 epoch/token + 各资源字段是否为 null 共同表达。无显式「重连中」状态，通过 `MainWindow._sessionLifecycleGate`（SemaphoreSlim(1,1)）+ `_reconnectQueued`/`_disconnectQueued` 串行化。「已释放」由 `_lifecycle.Dispose()` 后 `Begin()` 抛 `ObjectDisposedException` 表达。

## 6. 线程与任务模型

| 执行体 | 类型 | 职责 | 取消/退出 |
| --- | --- | --- | --- |
| WPF UI 线程 / Dispatcher | 主线程 | 消息桥 `OnWebMessageReceived`、输出 `DrainBatchOnUi`、`PostWebMessage`、状态同步 | 窗口关闭 |
| `Task.Run(Connect)` | 线程池 | SSH/OSSH/本地 shell 建连 | `attempt.Token` + `ThrowIfStale` |
| `TerminalSerialWriter._worker` | `Task.Run` 长驻 | 串行写输入 + resize | `_cts.Token`（无法中断进行中的同步写） |
| `ReadPump` / `LocalReadPump` / `OpenSSHReadPump` | 后台 Thread | 阻塞读取远端输出 | 流关闭/进程退出；`IsBackground=true` |
| `TerminalOutputBatcher._timer` | `System.Threading.Timer` | 16ms 合批窗口信号 | `Dispose()` |
| `Log._worker` | 后台 Thread | 日志落盘消费 | 进程退出 |
| `PollMonitor`（3s DispatcherTimer） | async Task + 单飞锁 | 监控脚本 ExecAsync | `_pollMonitorBusy` 单飞 + 5s 超时 |
| `ExecAsync` | `Task.Run` + WaitAsync | 辅助命令（独立通道） | LinkedCTS + CommandTimeout |

## 7. 资源所有权与生命周期

| 资源 | 创建者 | 所有者 | 使用线程 | 取消责任 | 释放责任 | 释放完成判断 |
| --- | --- | --- | --- | --- | --- | --- |
| `SshClient _ssh` | `Connect()` | TerminalSession（`SyncRoot` 内发布） | 后台建连 + ExecAsync 线程池 | `attempt.Token` | `Disconnect()` / 失败路径 finally | `_ssh = null` + Dispose 调用返回 |
| `ShellStream _shell` | `ssh.CreateShellStream` | TerminalSession | ReadPump + SerialWriter worker | 随 `_ssh` | `Disconnect()` | `_shell = null` |
| `TerminalSerialWriter` | `EnsureIoPipelines()` | TerminalSession | 自身 worker Task | `_cts.Cancel()` | `EnsureIoPipelines()` 重建前 / `Disconnect()` | `_serialWriter = null`（**不等待 worker 退出**） |
| `TerminalOutputBatcher` | `EnsureIoPipelines()` | TerminalSession | Timer + UI Dispatcher | `Dispose()` | 重建前 / `Disconnect()` | `_outputBatcher = null` |
| `WebView2 View` | 字段初始化器 + 构造函数 | TerminalSession | UI 线程 | 无 | `Dispose()` | `View.Dispose()` |
| `_sharedEnv` | `GetSharedEnvironmentAsync` | 静态，全会话共享 | EnvLock 保护 | 无 | 进程退出 | 无显式释放（静态生命周期） |
| `OpenSSH _ossProc` | `ConnectViaOpenSSH` | TerminalSession | 读泵线程 | 无显式 token | `Disconnect()` Kill+Dispose | `_ossProc = null` |
| `SftpClient/ScpClient` | `CreateSftpClient/CreateScpClient` | SftpPanel 侧 | Sftp 线程 | SftpConnectionEpoch | `Sftp.CleanupAsync()` | epoch 校验 + Dispose |

## 8. 辅助功能与核心会话的依赖关系

- **共享点**：监控、系统信息、工具面板、路径补全、SFTP 打包、W4c 批量执行、OS 探测全部通过 `TerminalSession.ExecAsync` → `_ssh.CreateCommand()` 在**同一 SshClient 上新建独立命令通道**。本机/OpenSSH 会话则另起 `cmd /c` 或一次性 `ssh.exe -T`。
- **隔离措施**：独立 `SshCommand` 通道（不占用交互式 PTY）；每次调用 `CreateLinkedTokenSource(sessionDisconnectCts)` + `CancelAfter(timeout)`；监控默认 5s、其他 20s；`PollMonitor` 用 `_pollMonitorBusy` 单飞、`KickPollMonitorDebounced` 1.2s 防抖；W4c 并发上限 3、输出上限 12000 字符；`ExecAsync` 失败/空结果写日志并返回明确错误前缀。
- **未隔离风险**：辅助功能与主终端共享同一 SshClient 的生命周期与 KeepAlive；若 SshClient 因辅助通道异常进入故障态，主终端读泵与输入写入同时受影响（详见 RISK_REGISTER NRP-R0xx）。
