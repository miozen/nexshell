# NexShell Reliability Program（NRP）

NexShell 是面向 Windows 的长期自用 SSH / SFTP / 终端客户端。本专项以「基础功能稳定、可靠、安全、可维护」为唯一目标，取代此前以增加功能和优化界面为主的阶段目标。

## 触发背景

实际使用中出现两类偶发故障，均未形成稳定复现条件，未被认定为任何单一组件问题：

- **A 类**：终端无法正常输入，键盘输入后没有字符回显。
- **B 类**：终端能够显示输入内容，但按下 Enter 后没有正常响应。

## 总体路线

| 阶段 | 主题 | 状态 |
| --- | --- | --- |
| NRP-0 | 核心架构可靠性审计 | **有条件通过**（D-NRP-01），审计证据保留 |
| NRP-0R | 成熟工程实践对照审查 | **已完成 / 审阅通过**（D-NRP-21），不再扩大研究 |
| NRP-1 | 基础诊断体系 | **有条件通过**（D-NRP-22），运行验收纳入 NRP-1B 首关口 |
| NRP-1B | 隔离 SSH 环境与整改前基线 | **环境就绪 / GUI 基线采集待用户执行**（D-NRP-23；`NRP1B_SMOKE_OK`，基线待 GUI 采集） |
| NRP-2 | SSH 与终端管线整治 | **本轮代码整改完成 / 自动化通过**（D-NRP-26；R001/R002/R003/R004/R006，133/133 测试 + 构建 0/0；ACK 暂缓、阶段未整体关闭） |
| NRP-3 | 生命周期与并发整治 | **可判定释放子集完成 / 自动化通过**（D-NRP-27；R010/R011，137/137 测试 + 构建 0/0；底层 I/O 终止/连接取消/WebView2 恢复/焦点暂缓待 NRP-1B 实测） |
| NRP-4 | SFTP 与辅助模块整治 | 按证据决定，未执行 |
| NRP-5 | 故障注入与压力测试 | 未执行 |
| NRP-6 | 独立交叉审查 | 未执行 |
| NRP-7 | 稳定版验收 | 未执行；通过前不发布 0.2.2 |

后续阶段的实际范围、顺序和整改方案应以 NRP-0 审计结论重新确定，不得自动推进。

## 当前阶段：NRP-3 可判定释放子集（本轮完成 / 自动化通过）

- 审计基线：`dev` 分支，NRP-2 提交 `2fd5905` + 接力同步 `917e018`（2026-12-18）
- 审计类型：定向审计（入口定位 → 调用链追踪 → 风险识别 → 证据核验）
- 状态标记：**NRP-0 有条件通过 / NRP-0R 审阅通过 / NRP-1 有条件通过 / NRP-1B 环境就绪、基线待 GUI 采集 / NRP-2 代码整改完成 / NRP-3 可判定释放子集完成，阶段未整体关闭**
- 已授权：D-NRP-20～27 已写入 `DECISIONS.md`；D-NRP-26 在 GUI 基线缺失下授权进入 NRP-2，D-NRP-27 授权进入 NRP-3 可判定释放子集。均以源码证据 + 自动化测试 + Release 构建为主验证，后续构建发现问题再处理。
- NRP-2 成果：R001 有界输入队列（4096 条 / 1 MiB）、R002 resize 交错调度、R003 输入状态语义、R004 消除静默丢弃 + 失同步上报、R006 公开 `ChangeWindowSize` 移除反射。133/133 测试，详见 `NRP_02_EXECUTION_REPORT.md`。
- NRP-3 本轮成果：R010 修复 Dispose 与 CTS/Semaphore 竞争、worker 退出可判定；R011 后台异步观测释放、未收敛保持 Quarantined 不虚报 Released。137/137 测试、构建 0/0，详见 `NRP_03_EXECUTION_REPORT.md`。
- NRP-1B 隔离环境：外部 PowerShell `external-run.ps1 -Action rebuild` 成功，`NRP1B_SMOKE_OK`；账户 `nrp1b_test`、端口 `127.0.0.1:22222`、专用密钥认证正常，系统 sshd(22) 未受影响。
- 仍待采集：GUI 冒烟、诊断运行验收（D-NRP-22 首关口）与 T19/T20/T21/T23/T25/T26/T27 基线标记 `Not Executed / Pending GUI`。
- 重要说明：代码整改通过 **不代表** A/B 故障已解决或达到稳定版标准。A/B 仍未复现、Reproduced=0、未关闭风险 15 项。R004 端到端 ACK 流控因 D-NRP-13 前置背压验证未完成而暂缓；大量输出屏幕一致性、真实 resize 生效、重连无积压写出待实机与 NRP-5/6/7 关闭。NRP-7 前不发布 0.2.2。

## 文档索引

| 文档 | 用途 |
| --- | --- |
| [NRP_00_AUDIT_REPORT.md](NRP_00_AUDIT_REPORT.md) | 审计基线、范围、方法、各模块结论、风险分布、总体评价 |
| [NRP_00_ARCHITECTURE_MAP.md](NRP_00_ARCHITECTURE_MAP.md) | 核心架构图、SSH/终端调用链、状态机、线程模型、资源所有权 |
| [NRP_00_RISK_REGISTER.md](NRP_00_RISK_REGISTER.md) | 完整风险台账、等级、证据状态、整改归属 |
| [NRP_00_TERMINAL_FAILURE_ANALYSIS.md](NRP_00_TERMINAL_FAILURE_ANALYSIS.md) | A/B 类故障树、候选根因、诊断缺口、验证计划 |
| [NRP_00_TEST_MATRIX.md](NRP_00_TEST_MATRIX.md) | 现有测试覆盖、本轮实跑测试、环境限制、后续测试矩阵 |
| [NRP_00_REMEDIATION_PLAN.md](NRP_00_REMEDIATION_PLAN.md) | NRP-1 至 NRP-7 建议路线与组件架构决策 |
| [NRP_00R_REFERENCE_INDEX.md](NRP_00R_REFERENCE_INDEX.md) | 参考项目 Commit / 永久链接 / 源码路径 / 证据等级 / 补充核查 |
| [NRP_00R_ENGINEERING_PRACTICES.md](NRP_00R_ENGINEERING_PRACTICES.md) | 成熟实践汇编与底层 I/O、背压、WebView2 边界 |
| [NRP_00R_GAP_ANALYSIS.md](NRP_00R_GAP_ANALYSIS.md) | 风险—成熟实践映射与第二轮措辞修正 |
| [NRP_00R_DESIGN_RECOMMENDATIONS.md](NRP_00R_DESIGN_RECOMMENDATIONS.md) | 方案 B、取消/释放/ACK/恢复/健康等关键契约 |
| [NRP_00R_REVIEW_REPORT.md](NRP_00R_REVIEW_REPORT.md) | NRP-0R 审查总报告与补充修订结论 |
| [NRP_01_DIAGNOSTICS_DESIGN.md](NRP_01_DIAGNOSTICS_DESIGN.md) | NRP-1 诊断模型、关联标识、链路覆盖与隐私边界 |
| [NRP_01_DIAGNOSTICS_GUIDE.md](NRP_01_DIAGNOSTICS_GUIDE.md) | 快照生成、字段解释与 A/B 故障定位使用方法 |
| [NRP_01_EXECUTION_REPORT.md](NRP_01_EXECUTION_REPORT.md) | NRP-1 实现范围、验证结果、限制与 Next Action |
| [NRP_1B_TEST_ENVIRONMENT.md](NRP_1B_TEST_ENVIRONMENT.md) | WSL 隔离 sshd 环境设计、测试账户/端口、脚本说明与安全边界 |
| [NRP_1B_BASELINE_REPORT.md](NRP_1B_BASELINE_REPORT.md) | 整改前基线采集项、执行状态、证据等级与 NRP-2 方案建议 |
| [NRP_1B_EXECUTION_REPORT.md](NRP_1B_EXECUTION_REPORT.md) | NRP-1B 执行范围、环境搭建证据、交付物与 Next Action |
| [NRP_02_EXECUTION_REPORT.md](NRP_02_EXECUTION_REPORT.md) | NRP-2 终端管线整改实现、验证（133/133 + 构建 0/0）、证据边界与退出条件 |
| [NRP_03_EXECUTION_REPORT.md](NRP_03_EXECUTION_REPORT.md) | NRP-3 可判定释放子集实现、验证（137/137 + 构建 0/0）、暂缓项与证据边界 |
| [NRP_3B_HALF_OPEN_REPORT.md](NRP_3B_HALF_OPEN_REPORT.md) | R007 半开可观测判定补充（纯逻辑、无副作用）、验证（141/141）与阈值边界 |
| [NRP_MANUAL_TEST_PENDING.md](NRP_MANUAL_TEST_PENDING.md) | 需人工/GUI/实机/故障注入、当前做不了的测试项清单（全部 Not Executed） |

## 执行约束（本专项通用）

- 采用「入口定位 → 调用链追踪 → 风险识别 → 证据核验」定向审计，禁止无目的全仓扫描与全量源码读取。
- NRP-0/NRP-0R 审计阶段不修改生产/测试代码；NRP-1 仅按明确授权增加轻量诊断，不改变业务行为，不升级/替换/安装依赖。
- 风险等级与证据状态独立记录；可能原因不得写成已确认根因。
- 不得将历史测试通过记录当作本轮测试结果。
- 不得连接真实生产服务器、不得读取或输出真实凭据。
- 不得执行破坏性 Git 操作、不得提交或推送、不得合并 main、不得发布安装包。
- 使用「可靠 / 基本可靠 / 存在明确风险 / 证据不足」评价架构，不使用无依据的百分比评分。
- 若测试环境不满足要求，标记 Environment-Limited，不擅自搭建复杂环境。

## 核心审计原则（摘要）

正确性优先于性能；稳定性优先于功能丰富度；数据完整性优先于操作便利性；故障可感知优先于静默失败；会话隔离优先于资源复用；明确生命周期优先于隐式后台任务；可验证实现优先于理论正确；局部重构优先于无依据重写；安全恢复优先于盲目自动恢复；不得通过掩盖异常、吞掉错误或无限重试制造表面稳定。

特别强调：SSH 命令不得因重连自动重复执行；已入队 ≠ 已发送；已写入通道 ≠ 远端已执行；代理失败不得静默降级直连；不得静默丢弃终端数据维持表面流畅；辅助功能故障不得拖垮核心终端会话。
