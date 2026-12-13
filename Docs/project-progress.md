# BGI 与 Lumine 融合项目进度表

> 更新日期：2026-12-13
> 当前代码快照：`7fdedbf6`（P2 生命周期与纯规则技能已提交）
> 源码基线：BetterGI `0.67.0`，上游 commit `6c222e1f1d0b8a6c7a1321cebee6fc626920c932`
> 当前定位：P2 生命周期、租约、`wait_observe` 与 `auto_dialogue` 已提交并通过真机验收；剩余技能与 P3 决策服务未开始。

## 状态说明

- **已完成**：代码和自动化验证已交付，但仍需按表中所列项目进行真实环境验收。
- **部分完成**：已有可复用基础，仍有本阶段必要能力或验收缺口。
- **未开始**：尚未进入实现。
- 不使用主观百分比代替验收结果，也不把构建或单元测试通过写成真机验收通过。

## 1. 总体路线进度

| 阶段 | 目标 | 状态 | 已有证据 | 主要缺口 |
|---|---|---|---|---|
| 阶段 0：固定源码基线与回归 | 固定 BGI 版本，建立对照和回归 | 部分完成 | 旧仓库已清理；BGI `0.67.0` 精确基线已导入并核验 tree；远端映射已隔离 | 真实剧情、战斗、路径、传送、前后台输入和停止热键回归未做；Lumine 对照评测未建立 |
| 阶段 1：只读 UI 与 Episode 数据 | 只读页面、结构化观测、结果数据与回放 | 部分完成 | 智能任务页面、ObservationBuilder、EpisodeRecorder、SkillResult/TaskResult/人工事件协议、只读 Episode 回放已交付；当前定向测试共 60 项 | 真实 WPF 回放和 OCR 验收、人工纠正的真实使用未完成；真实技能数据目前仅覆盖新接入的有限路径 |
| 阶段 2：租约与纯规则技能 | TaskRunner 生命周期、IntelligentTaskLease、第一批 C# 技能 | 部分完成 | 已提交 `7fdedbf6`：`RunCurrentWithResultAsync`、24h lease、同 lease 串行与停止收尾；`wait_observe`、`auto_dialogue` 及“执行一次自动对话”人工入口；x64 Debug 构建和 60/60 定向测试通过，真机验收通过 | `teleport`、`follow_path`、`auto_combat`、`interact` 未实现；自动剧情无模型调度入口 |
| 阶段 3：技能决策服务与观察模式 | DecisionClient、SkillDecision、独立 decoder/session | 未开始 | 当前无模型网络请求 | 决策客户端、协议校验、会话隔离和只记录建议模式待实现 |
| 阶段 4：受控闭环 | 校验并执行低风险模型建议 | 未开始 | 当前无模型建议执行入口；`auto_dialogue` 仅能由代码显式调用 | 代次、过期、参数、UI、租约校验及固定任务集对比待实现 |
| 阶段 5：小模型与硬件优化 | UI 分类器、技能路由器、紧凑 VLM 和量化 | 未开始 | 当前仅保留数据协议基础 | 数据集、训练工程、离线评测、影子运行、导出和硬件基准均待新建 |
| 开源与社区 | 自有仓库、许可证、文档和社区门禁 | 部分完成 | GPL-3.0 保留；README、设计文档、仓库 Skill、四次普通推送已完成；P2 已提交并通过真机验收 | 第三方资产清单、文档人工校对、可复现安装验证和社区 Issue/PR 未完成 |

## 2. 已交付能力明细

| 模块 | 状态 | 已完成内容 | 验证或边界 |
|---|---|---|---|
| 仓库基线 | 已完成 | `873670ee` 清理旧文件、`c26cda8c` 导入基线、`aee9d2e4` 添加只读功能、`7fdedbf6` 接入 P2 生命周期与技能 | 当前代码快照 `7fdedbf6`；LICENSE 未变 |
| 智能任务 UI | 已完成（真机验收通过） | 开始/停止观察、OCR 摘要、剧情状态、内存预览、Episode 路径、Episode 只读回放、`auto_dialogue` 人工执行与停止 | 不含模型控制；自动对话按钮会发送键鼠输入 |
| TaskRunner 生命周期 | 已完成（真机验收通过） | `RunCurrentWithResultAsync` 后台运行；复用任务锁、停止按钮、全局热键、`RuntimeStopped`；停止等待完整收尾 | 停止延迟受在途同步调用影响；协作式取消不等同即时强停 |
| IntelligentTaskLease | 代码完成（待真机验收） | 每次观察创建 24h lease；owner/generation/有效期校验；Active/Revoking/Completed；同 lease 信号量串行；先 `CancelInFlight` 再取消 TaskRunner | 到期不打断在途操作；协作式取消不等同即时强停 |
| Observation | 已完成（待真实 OCR 验收） | 1Hz 顺序截图、限定 ROI OCR、QuestWatch 任务语义、主界面和剧情证据、UTC/代次/序号 | 证据不足时剧情状态为 `null`；每轮释放图像资源 |
| EpisodeRecorder | 已完成 | 独立 `events.jsonl`、snake_case、串行追加、Flush、完整行写入、释放后拒绝；支持 observation、skill_result、task_result、human_event | 默认循环实际写入 Observation 与 `wait_observe` SkillResult；Recorder 在 TaskRunner 收尾后最后释放 |
| SkillResult / TaskResult / HumanEvent | 协议已完成，技能数据已接入 | SkillResult 新增 `skill_result_id`、`skill_name`，保留结构化 reason、UTC 起止、前后观测、证据相对路径和人工纠正 | `wait_observe` 每轮产生结果；`auto_dialogue` 人工触发时产生 skill_result 与 task_result；人工纠正仍无真实样本 |
| `wait_observe` | 已完成（真机验收通过） | 每轮 Observation + SkillResult、10 秒超时、取消/异常结构化结果、同 lease 串行 | 不发送输入 |
| `auto_dialogue` | 已完成（真机验收通过） | 显式传入 GameRuntime 与 lease；200ms 复用 AutoSkipTrigger；取消/超时/对话结束/异常结构化结果；finally OnDisabled + ReleaseAll；同实例拒绝重入；页面提供人工执行/停止按钮并记录独立 Episode | 会发送自动剧情输入；无模型自动调用；内部同步 Sleep 只能协作式收尾 |
| 只读 Episode 回放 | 已完成 | 页面列出 Episode、读取 JSONL 时间线、跳过损坏行、未知事件类型不崩溃 | 不回放输入、不请求模型、不执行历史建议 |
| 测试与评审 | P2 自动化验证通过 | 主程序 x64 Debug 构建通过；IntelligentTask 定向测试 60/60 通过；评审 blocker/major 已修复；P2 真机验收通过 | 不代表其余技能已验证，不覆盖真实 OCR 全量场景 |
| 输入安全边界 | 已落实（真机验收通过） | 默认观察无输入；自动剧情只在显式调用时输入；停止先取消 lease，再等待 TaskRunner 和技能清理 | AutoSkipTrigger 内部同步 Sleep 无法被令牌即时打断；其余四个技能未实现 |

详细协议见 [智能任务基础与 P2 技能](design/intelligent-task-foundation.md)。

## 3. 接下来的实施顺序

### P0：人工验收当前只读切片

先验证已经推送的功能，再扩大数据协议，避免把真实 OCR 或页面问题带入后续阶段。

- 从 BetterGI“启动”页正常启动游戏截图，进入“智能任务”页开始观察。
- 检查画面预览是否更新，页面操作是否流畅，OCR 是否读取正确任务栏区域。
- 分别检查主界面、剧情中和证据不足界面，确认剧情状态不会被误判。
- 连续执行开始、停止、再次开始，确认每次生成独立 Episode，序号连续且没有重叠轮次。
- 检查停止观察不会停止游戏截图，也不会改变现有 BGI 自动化行为。
- 解析真实 `events.jsonl` 的每一行，检查 UTC、事件类型、字段命名以及无 Base64、无本机绝对路径。
- 记录 OCR 漏字、误分类、ROI 偏移和模板误判样本；真实日志与截图只作本地验收，不直接提交仓库。

**通过门槛**：页面可用、停止可靠、JSONL 完整，默认观察无额外输入，真实观测问题已有可复现样本。

### P1：补齐阶段 1 数据闭环与只读回放

1. 扩展数据协议：
   - 完整 `SkillResult`：结构化 reason、开始/结束时间、前后 Observation、证据引用和人工纠正。
   - 增加 `TaskResult` 与人工事件，保留失败、取消和接管原因。
   - 按后续决策需要补充地图状态、可用技能和最近 SkillResult；截图仍默认不落盘。
2. 增加只读 Episode 时间线/回放：读取已有 JSONL，展示 Observation、SkillResult 和人工事件，不执行历史建议。
3. 为新旧协议增加版本兼容、临时目录和合成数据测试。
4. 更新 README 和设计文档，明确真实数据隐私及导出边界。

**通过门槛**：一次技能结果可以被完整表达和回放，人工纠正可追踪，旧 Observation 记录仍可读取。

### P2：实现 IntelligentTask 生命周期和输入租约

当前代码已完成部分（已提交 `7fdedbf6`）：

- 智能任务通过 `TaskRunner.RunCurrentWithResultAsync` 接入任务锁、停止按钮、全局热键和 `RuntimeStopped`。
- 每次观察创建带 owner、generation、24 小时有效期和 Active/Revoking/Completed 状态的 lease，同 lease 技能串行。
- 停止先 `CancelInFlight`，再取消 TaskRunner 并等待在途收尾；Recorder 最后释放，`ReleaseAll` 不被租约阻断。
- `wait_observe` 每轮记录 Observation 和 SkillResult，10 秒超时且不输入。
- `auto_dialogue` 仅在显式传入 GameRuntime 与 lease 时运行，200ms 复用 AutoSkipTrigger，覆盖取消、超时、对话结束、异常、重入拒绝和 finally 清理。
- 未全局修改 InputHub；`auto_dialogue` 仅由页面按钮或代码显式调用，没有模型自动调度。

仍需完成：

1. **优先真机验收当前 P2**：分别验证页面停止、全局停止按钮/热键、RuntimeStopped、任务拒绝、连续启停、同 lease 不并发、超时和异常后的松键与完整 JSONL。
2. 显式验收 `auto_dialogue` 的真实输入、对话结束、取消和超时；覆盖 AutoSkipTrigger 内部同步 Sleep 的在途收尾，确认停止会等待而不是遗留输入。
3. 验证非智能 BGI 自动化行为不回归，再依次适配 `teleport`、`follow_path`、`auto_combat`、`interact`。
4. 每个新增技能分别验证顺序执行、取消、超时、结构化结果和松键，不让模型参与此阶段。

**通过门槛**：无模型情况下技能不并发，停止和异常不遗留输入，非智能 BGI 自动化行为不回归，并完成真实环境验收。当前尚未达到该门槛。

### P3：增加观察模式决策服务

- 实现仅连接回环地址的 DecisionClient、健康检查、超时和取消。
- 建立版本化 `SkillDecision`，绑定 observation、generation 和过期时间。
- 新增独立技能 decoder/session，不复用 Lumine 六帧动作 grammar 或连续动作历史。
- 只记录建议，与规则或人工选择比较，不执行模型输入。

### P4：受控执行与固定任务集评测

- 从 `wait_observe`、`auto_dialogue`、`teleport` 等低风险技能开始。
- 强制执行代次、画面时效、参数、UI 状态和租约校验。
- 与当前 BGI+Lumine 对照基线比较成功率、人工接管率和失败恢复。
- 达标后再考虑迁移 QuestWatch 文件桥和降级旧 Lumine 实时控制。

### P5：最后开展小模型与硬件优化

只有在 Episode 数据质量、固定回放集和影子模式门禁满足后，才新建训练工程并训练 UI 分类器、技能路由器或紧凑 VLM。不得把现有 Lumine 动作日志直接视为技能监督数据，也不预设 FP8 Server 可直接量化到普通 Windows 显卡。

## 4. 当前不建议直接进行的工作

- 不直接训练或蒸馏小模型。
- 不让 Lumine Client 与 BGI 形成第二个并行键鼠控制循环。
- 不只修改 Prompt 就宣称完成技能协议迁移。
- 不在租约和技能结果未验收前执行模型建议。
- 不为了推进社区接入而提前提交上游 PR、Release、模型权重、真实日志或隐私截图。

## 5. 下一次开发建议

P2 生命周期、租约、`wait_observe` 与 `auto_dialogue` 已提交并通过真机验收。下一次在保持现有生命周期不变的前提下，逐个适配 `teleport`、`follow_path`、`auto_combat`、`interact`，每加入一个技能都重新跑定向测试并做真机取消/超时/松键验收；四个技能稳定后再进入 P3 只读决策服务。不要直接进入模型执行或训练阶段。
