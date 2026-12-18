# NRP-3 补充：R007 半开可观测判定（2026-12-18）

> 授权：延续 D-NRP-27（用户「继续推进整改即可」，并明确人工/GUI 测试当前做不了）。
> 边界：只做**纯逻辑、无副作用**的半开诊断判定；不自动断连/重连、不发任何 Shell 命令、不参与连接状态机。真实"半开"阈值依赖 NRP-1B 实测基线（当前未采集），因此默认不预设结论。
> 人工测试项已列明于 `NRP_MANUAL_TEST_PENDING.md`（T02/T03/T04/T05/T23 等，均 `Not Executed / Environment-Limited`）。

## 1. 实现

- `win/Diagnostics/DiagnosticModel.cs`：新增 `HalfOpenStatus`（Unknown/Active/SuspectedHalfOpen）与纯静态 `HalfOpenDetector.Evaluate(lastActivity, now, thresholdMs, connected)`。仅根据单调时钟与注入阈值判定，无副作用；阈值 <= 0 或未连接返回 Unknown。
- `win/Diagnostics/SessionDiagnostics.cs`：新增 `ObserveNetworkActivity()`（更新 `_lastNetworkActivity` 单调时间戳 + `NetworkActivityObservations` 计数）、`LastNetworkActivityTimestamp`；`CreateSnapshot(bool, double halfOpenIdleThresholdMs = 0)` 接受可选阈值，默认 0 → 快照 `HalfOpenStatus=Unknown`，绝不预设"多久算半开"的结论。
- `win/Diagnostics/DiagnosticSnapshot.cs`：快照新增 `NetworkIdleMilliseconds`、`HalfOpenStatus` 两个只读字段。
- `win/TerminalSession.cs`：在两个网络活动汇聚点埋点——`EnqueueOutputBytes`（读泵收到远端数据）、`CompleteRawWrite`（写成功）；`CreateDiagnosticSnapshot` 传入 `HalfOpenDiagnosticIdleMs=90_000` 作为**诊断参考阈值**（注明非结论、待 NRP-1B 校准）。

## 2. 语义边界（关键）

- 该判定**不是**"半开故障已检测/已解决"：它只在用户主动生成诊断快照时，给出"距最近网络活动的空闲时间"与"疑似半开"的参考状态，帮助定位 A/B 故障。
- 不自动断连、不自动重连、不自动发送 `clear`/`reset`/心跳命令（D-NRP-15/16）。
- 默认阈值仅在快照中作参考；真实阈值与复现率须 NRP-1B/T03/T23 实测确定，当前未采集。

## 3. 验证（本轮实跑）

| 项 | 结果 |
| --- | --- |
| Release 构建（net10.0-windows/win-x64） | 0 错误 / 0 警告 |
| 全部自动化测试 | **141/141 通过**（原 137 + 新增 4 项 `Nrp3HalfOpenTests`，失败 0，跳过 0） |
| `git diff --check` | 通过 |

新增测试（`win/tests/Nrp3HalfOpenTests.cs`，4 项）：未连接/阈值无效返回 Unknown、Active 与 SuspectedHalfOpen 区分（按真实 `Stopwatch.Frequency` 换算）、网络活动更新时间戳与计数、快照默认 Unknown 与注入阈值后的 Suspected。

## 4. 未决项

- 真实半开场景（T02/T03/T04/T05/T23）需故障注入 + GUI，当前做不了，保持 `Not Executed / Environment-Limited`。
- 阈值 90 秒为诊断参考，不作验收结论；A/B 故障仍未复现，Reproduced=0，未关闭风险统计不变。
- 未标任何项 Resolved；R007 仍为 Suspected，证据状态不变。
