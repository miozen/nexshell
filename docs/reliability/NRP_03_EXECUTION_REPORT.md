# NRP-3 执行报告：连接与生命周期可靠性整改（可判定释放子集）

> 阶段：NRP-3（连接与生命周期可靠性整改）
> 授权：D-NRP-27（2026-12-18，用户「进入下一步」授权推进 NRP-3）
> 审计基线：`dev` / HEAD `2fd5905`（NRP-2 已提交推送）
> 方案：方案 B 局部重构，不整体重写。

## 1. 范围与边界

NRP-3 的多数核心项按 D-NRP-15/16 明确须经 NRP-1B 实测验证（底层 I/O 终止、连接取消中断建连、WebView2 ProcessFailed 自动恢复），而 GUI/背压验证已放弃（D-NRP-26）。本轮**只实施不依赖实测、可自动化验证的释放判定子集**：R010、R011。其余项明确暂缓，不宣称已解决。

| 项 | 本轮处理 | 依据 |
| --- | --- | --- |
| R010 writer dispose 不等待 worker、取消无法中断同步写 | 部分整改：worker 退出可判定 + 消除 CTS/Semaphore 竞争 + 非阻塞 Dispose | 可自动化验证 |
| R011 关闭/退出无 Join、释放无判定依据 | 部分整改：后台异步观测 worker 退出并记诊断，不虚报 Released | 可自动化验证 |
| R007 半开检测 / R008 连接取消中断建连 | **暂缓**——底层 I/O 终止须 NRP-1B 实测（D-NRP-15） | 前置未完成 |
| R005 WebView2 ProcessFailed 自动恢复 | **暂缓**——NRP-1 已加观测，自动恢复须五层契约验证（D-NRP-16） | 前置未完成 |
| R016 焦点/输入路由 | **暂缓**——先诊断后复现（D-NRP-18） | 前置未完成 |

## 2. 实现细节

### 2.1 `win/Terminal/TerminalSerialWriter.cs`

- 新增 `WorkerExited`（worker 退出可判定状态）与 `WaitForWorkerExitAsync(timeout)`（供后台/测试等待收敛，**禁止在 UI 线程同步阻塞**）。
- 修复 R010 竞争：原先 `Dispose` 立即 `_cts.Dispose()`，与仍在执行 `_signal.WaitAsync(token)` 的 worker 竞争，可能触发未观察的 `ObjectDisposedException`。现改为：
  - `Dispose` 只做逻辑取消（`_cts.Cancel()`）+ 唤醒（`_signal.Release()`），**不 Dispose 资源、不 Join worker**；
  - CTS/Semaphore 由 worker 在 `finally` 中独占释放，此时 worker 已停止使用它们，消除竞争；
  - `workerExited` `TaskCompletionSource` 在 finally 置位，供可判定释放；worker 意外异常也进入 finally 并标记退出，避免永久等待。
- 保持公共 API 向后兼容（`EnqueueInput`/`EnqueueResize`/`Dispose`）。

### 2.2 `win/TerminalSession.cs`

- `Disconnect` 中先捕获 writer 引用再 Dispose，调用 `ObserveWriterRelease` 在后台异步等待 worker 收敛（5 秒上限）并记录 `writer_released` / `writer_release_pending` 诊断。
- **不虚报 Released**：仅在确认 worker 退出时记录释放；卡在不可取消底层写时记录 `quarantined` 并保持隔离状态，写日志说明（符合 D-NRP-15"不得仅清空字段即宣称释放"）。
- 全程不在 UI 线程阻塞等待。

## 3. 验证结果（本轮实跑）

| 验证项 | 结果 |
| --- | --- |
| Release 构建（net10.0-windows/win-x64） | **0 错误 / 0 警告** |
| 全部自动化测试 | **137/137 通过**（133 + 新增 4 项 `Nrp3LifecycleTests`，失败 0，跳过 0） |
| `git diff --check` | 通过 |
| 产物 | `D:\20_Projects\pixshell\win\bin\Release\net10.0-windows\win-x64\NexShell.exe` |

新增测试（`win/tests/Nrp3LifecycleTests.cs`，4 项）：Dispose 后 worker 收敛并报告退出、Dispose 在写阻塞时不阻塞调用方、阻塞写 gates 打开后收敛、重复 Dispose 幂等。

## 4. 证据边界与未决项

- worker 退出可判定 **不等于** 底层同步 I/O 已终止：SSH.NET 的 `ShellStream.Write`/`Flush` 不可取消，仅在本次写返回后 worker 才能收敛；写阻塞期间状态保持 Quarantined。这一点已写入代码注释与测试（`R010_BlockedWriteEventuallyConvergesAfterGateOpens`）。
- A/B 故障仍未复现，Reproduced=0，未关闭风险统计不变（15 未关闭 / 1 Resolved）。本轮不改变任何风险等级，不标 Resolved。
- 暂缓项的关闭仍依赖 NRP-1B 实测基线（未采集）、GUI 实机验收与 NRP-5 故障注入、NRP-6 独立审查、NRP-7 稳定版验收。

## 5. 结论

NRP-3 可判定释放子集完成并通过自动化验证；NRP-3 阶段**未整体关闭**，暂缓项按各自前置门禁推进。
