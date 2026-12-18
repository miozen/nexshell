# NRP 人工 / 实机测试受限清单

> 状态基线：2026-12-18，NRP-3 可判定释放子集已提交推送（`633ec32` / `8b12c5e`）。
> 用户明确：涉及人工/GUI/实机的测试「目前基本上做不了」，本清单按期列明并保持 `Not Executed / Pending GUI`，**不标记通过**。
> 这些项的关闭依赖 GUI 实机、真实 SSH 故障注入或长时运行，当前会话不具备桌面控制能力；自动化单元测试无法替代。

## 1. 状态约定

- `Not Executed / Pending GUI`：未执行，需要人工或实机环境；不因代码整改完成而自动转为通过。
- `Environment-Limited`：环境/工具缺失无法验证（如无桌面控制、GUI 自动化不可用）。
- 本清单只登记**验证行为**，不宣称故障已解决；A/B 故障仍未复现（Reproduced=0）。

## 2. 需人工/GUI/实机的测试项

| 用例 | 风险 | 验证内容 | 为何做不了 / 前置 | 状态 |
| --- | --- | --- | --- | --- |
| T01 | R008/R009 | 正常连接及认证（密码/私钥/kbd-interactive）真实协议集成 | 需 GUI 连接对话框 + 隔离 sshd；当前无桌面控制 | Not Executed / Environment-Limited |
| T02 | R007 | 网络中断（断线检测与 UI 同步）故障注入 | 需防火墙/网络注入 + GUI 观察状态栏 | Not Executed / Environment-Limited |
| T03 | R007 | 网络半开连接（长时间无输出但 TCP 未断） | 需半开故障注入 + 诊断快照；阈值依赖基线 | Not Executed / Environment-Limited |
| T04 | R007/R011 | SSH 服务端主动断开 | 需真实 sshd 主动断开 + GUI 状态同步 | Not Executed / Environment-Limited |
| T05 | R007 | 休眠及唤醒后半开恢复 | 需实机休眠唤醒 | Not Executed / Environment-Limited |
| T07 | R002/R003/R010 | SSH 写入阻塞（超时/取消/无残留）故障注入 | 需对远端 stdin 背压注入 + GUI；底层写不可取消 | Not Executed / Environment-Limited |
| T08 | R004 | 大量终端输出：屏幕状态一致性、内存边界、失同步判定 | 需 GUI 观察 xterm 最终屏幕；纯单测只能验证计数 | Not Executed / Environment-Limited |
| T09 | R005 | WebView2 异常（ProcessFailed/重载） | 需 Windows GUI 终止渲染进程 | Not Executed / Environment-Limited |
| T10 | R013/R011 | 多会话并发隔离（无串扰）集成 + 压力 | 需 GUI 多标签 + 真实 SSH | Not Executed / Environment-Limited |
| T11 | R010/R011 | 快速连接/断开（代次竞态）集成 | 需 GUI 快速操作 + 诊断 | Not Executed / Environment-Limited |
| T12 | R016 | 标签切换及焦点恢复（输入目标正确性） | 需 GUI 焦点观察；R016 先诊断后复现，未复现不改行为 | Not Executed / Environment-Limited |
| T13 | R014/R015 | 文件传输中断（原子写回/回滚）真实协议 | 需真实 sshd + 传输中断注入 | Not Executed / Environment-Limited |
| T14 | R013 | 辅助功能与终端并发（通道隔离）压力 | 需 GUI 多辅助功能并发 | Not Executed / Environment-Limited |
| T15 | 全部 | 长时间运行（72h 建议）稳定性 | 需长期实机运行 | Not Executed / Environment-Limited |
| T16 | R010/R011 | 程序退出及资源释放 | 需 Windows GUI + 诊断快照 | Not Executed / Environment-Limited |
| T17 | R006 | resize 生效性：公开 `ChangeWindowSize()` 真实 SSH 验证 | 需真实 sshd + GUI 观察窗口尺寸；源码/API 已有静态证据，不等于运行期成功 | Not Executed / Environment-Limited |
| T18 | R005 | WebView2 ProcessFailed 分级恢复（Reload vs 重建） | 需 GUI + 故障注入；D-NRP-16 要求仅观测、不自动恢复 | Not Executed / Environment-Limited（且恢复动作按决策暂缓） |
| T19 | R008/R007 等 | 输入往返、连接/断开循环整改前基线 | 需 NRP-1B GUI 诊断运行验收；隔离 sshd 已就绪但无桌面控制 | Not Executed / Environment-Limited |
| T20 | R001/R003 | 焦点切换/输入目标基线 | 需 GUI | Not Executed / Environment-Limited |
| T21 | R010/R011/R013 | 重复异常重连资源趋势（内存/线程/句柄） | 需 Windows + WSL sshd 进程级观测 | Not Executed / Environment-Limited |
| T22 | R004 | ACK 异常注入（重复/过期/丢失/页面重载） | 需 ACK 协议实现（D-NRP-13 暂缓）+ GUI | Not Executed / Environment-Limited（ACK 本身未实现） |
| T23 | R007/R008 | 半开/网络中断下输入反馈基线 | 需故障注入 + GUI | Not Executed / Environment-Limited |
| T24 | R002/R004 | 洪峰输出下输入延迟基线 | 需 GUI 时序观测 | Not Executed / Environment-Limited |
| T25 | R004/R002 | 洪峰输出期间 Ctrl+C 传送与响应 | 需真实 sshd + GUI 时序 | Not Executed / Environment-Limited |
| T26 | R005 | 多标签共享 WebView2 environment，进程故障影响范围 | 需 Windows GUI 多标签 + 进程终止 | Not Executed / Environment-Limited |
| T27 | R016 | 整改前焦点/输入目标基线 | 需 GUI | Not Executed / Environment-Limited |

## 3. NRP-1B GUI 诊断运行验收（D-NRP-22 首关口）

- 在 NexShell GUI 中按 `NRP_1B_BASELINE_REPORT.md` 生成诊断快照，确认关键指标（Session Epoch、输入队列深度、丢弃计数、WebView2 健康）可观测且不含敏感数据。
- 当前：`Not Executed / Environment-Limited`（无桌面控制）。D-NRP-26 后该项不再阻塞进入 NRP-2/3，但仍未关闭。

## 4. 处理原则

- 上述项**不因本轮代码整改而标记通过**；仅在用户于具备 GUI/实机条件的环境执行并回填证据后，才更新为 `Passed`。
- 后续构建或实机使用中若发现新问题，按 D-NRP-26 授权以新切片登记处理。
- 任何 tentative 的"疑似半开"指标仅用于诊断定位，不自动断连、不自动发命令、不自动重发输入（D-NRP-14/15/16）。
