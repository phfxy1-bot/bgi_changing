# 智能任务基础与 P2 技能

## 基线与目标

- BetterGI tag：`0.67.0`
- BetterGI commit：`6c222e1f1d0b8a6c7a1321cebee6fc626920c932`
- 构建目标：`net10.0-windows10.0.22621.0`，x64，.NET 10 SDK
- 当前交付：只读 UI、Observation、Episode JSONL、只读回放，以及尚未提交的 P2 部分实现：TaskRunner 生命周期、IntelligentTaskLease、`wait_observe` 和 `auto_dialogue`。

当前实现不包含模型请求或模型自动调度，不实现训练、Lumine Client/Server 迁移，也尚未适配 `teleport`、`follow_path`、`auto_combat`、`interact`。不修改全局 `InputHub` 的既有仲裁行为。P2 代码与自动化测试已完成当前切片，但真实游戏验收尚未完成。

## 模块与文件所有权

| 模块 | 所有权 |
|---|---|
| `IntelligentTaskPage` / ViewModel | 开始/停止观察、状态、OCR 摘要、内存预览和 Episode 路径显示；当前没有自动剧情技能按钮 |
| `IntelligentTaskService` | Episode 与 lease 生命周期、TaskRunner 后台任务、顺序观察循环、取消和事件发布 |
| `TaskRunner` | 复用独立任务锁、任务模式、停止按钮、全局热键和 `RuntimeStopped` 取消来源 |
| `IntelligentTaskLease` | owner、generation、有效期、状态、同 lease 技能互斥及在途取消 |
| `WaitObserveSkill` | 单轮只读观测、10 秒超时和结构化 SkillResult，不发送输入 |
| `AutoDialogueSkill` | 显式调用的自动剧情技能、200ms 轮询、结果映射、重入拒绝和输入清理 |
| `ObservationBuilder` | 单帧截图内容、限定 ROI OCR、QuestWatch 语义解析、剧情状态与 PNG 编码 |
| `EpisodeRecorder` | 单个 `events.jsonl` 的串行追加、序号、Flush 和最后释放 |
| Model DTO | 可序列化托管数据，不持有 `Mat`、`ImageRegion` 或 WPF 对象 |

`IntelligentTaskService` 开始时要求 `GameRuntimeService.Current` 已存在，随后只使用 TaskRunner 本轮提供的 `GameRuntime`。服务不得自行启动、停止或释放游戏运行环境。

## 任务生命周期与停止顺序

1. 每次开始观察创建独立 EpisodeRecorder、生命周期 CTS 和 `IntelligentTaskLease`。lease 的 owner 为 episode id，generation 随启动递增，有效期为 24 小时。
2. 服务通过后台 `Task.Run` 调用 `TaskRunner.RunCurrentWithResultAsync`，以 `waitForMainUi: false` 运行“智能任务观察”；启动拒绝和异常结果不会被静默忽略。
3. TaskRunner 将停止按钮、全局停止热键、`RuntimeStopped` 和调用方 request token 汇入本轮取消。默认循环由 1Hz `PeriodicTimer` 驱动，每轮等待 `wait_observe` 完成后再进入下一轮。
4. 页面停止或 TaskRunner 取消时，先执行 `lease.CancelInFlight()`：状态进入 `Revoking`，阻止新执行并取消在途技能；随后取消本轮 TaskRunner，并等待整个后台任务结束。
5. 在途技能返回结构化终态后，默认观察循环仍使用非取消令牌写入最后可用的 Observation 和 SkillResult。TaskRunner 完成任务模式及输入清理后，EpisodeRecorder 最后释放，再清理 lease 与生命周期 CTS。

lease 到期只阻止新执行，不会主动打断已经取得执行权的操作；停止依赖协作式取消和在途收尾，而不是强杀线程。

## Lease 状态与互斥

状态机为：

```text
Active → Revoking → Completed
```

- `IsUsable` 仅在 owner、generation 完全匹配，状态为 `Active` 且当前 UTC 时间早于 `ExpiresAtUtc` 时通过。
- `RevokeNewDecisions` 只吊销新决策；`CancelInFlight` 还会取消 lease token，且重复调用不会恢复状态。
- `AcquireExecutionAsync` 使用容量为 1 的 `SemaphoreSlim`，保证同一 lease 的技能串行执行。等待前和取得执行权后都会检查外部取消、lease 取消、状态和有效期，异常路径不会遗留信号量占用。
- 执行作用域释放幂等；lease 完成不会提前释放信号量，迟到的技能收尾仍可安全释放执行权。
- `AutoDialogueSkill` 另有同实例非重入门；已经运行时再次调用返回 `failed / skill-already-running`，不等待进入第二次输入循环。

## Observation 协议

JSON 字段使用 snake_case。顶层包含：

- `schema_version`、`observation_id`、`episode_id`、`generation`、`sequence`、`observed_at_utc`；
- `status` 与 `reason`，用于区分正常、空 OCR、主界面证据不足和识别异常；
- `quest`：可空，包含 `raw`、`core`、`normalized`、`full_normalized`、`type`、`target`、`distance_m`、`vertical_relation`、`stale`；
- `dialogue`：`active` 为 `true`、`false` 或 `null`，并以 `reason` 解释证据；证据不足不得当成剧情结束；
- `in_main_ui`：主界面模板证据；
- `error`：可空的识别错误摘要。

主界面证据使用上游 `Bv.IsInMainUi`（`PaimonMenu` 模板，排除复苏弹窗）；对话界面证据使用上游 `Bv.IsInTalkUi`（`DisabledUiButton` 模板），并以 `StopAutoButton` 作为补充信号，`dialogue.active=true` 时 `reason` 为 `talk-ui`。

任务栏只存在于主世界和对话界面。两者都不是时（背包、地图、菜单等）不执行任务栏 OCR，直接输出 `status=insufficient_evidence`、`reason=non-main-ui`，避免把物品等级、地图标签等界面文字误当成任务目标。

剧情中游戏会隐藏任务栏，因此：本帧 OCR 为空且判定在剧情中时，`quest` 沿用上一次同代次成功观测并置 `stale=true`，`status=fallback`、`reason=dialogue-carried-over`；没有可沿用的任务时为 `status=empty`、`reason=dialogue-hidden`，不得虚构任务。代次变化后沿用缓存失效。

任务类型沿用 QuestWatch 的封闭集合：`navigate`、`talk`、`follow`、`combat`、`collect`、`interact`、`escort`、`unknown`。高低方向只能是 `higher`、`lower` 或 `null`，不能从距离数值猜测。

PNG 预览仅作为 `[JsonIgnore]` 的内存字节交给 ViewModel，不进入 JSON。未来增加截图记录时，Observation 只能携带 Episode 内 `frames/` 相对路径，不写 Base64 或本机绝对路径。

## Episode 与 SkillResult 协议

每次开始观察创建独立目录：

```text
User/IntelligentTask/Episodes/<episode-id>/
└── events.jsonl
```

每行是一个 Episode 事件信封：

- 公共字段：`schema_version`、`event_id`、`episode_id`、`sequence`、`occurred_at_utc`、`event_type`；
- `event_type=observation` 时携带 `observation`；
- `event_type=skill_result` 时携带 `skill_result`；
- `event_type=task_result` 时携带 `task_result`；
- `event_type=human_event` 时携带 `human_event`。

`SkillResult.status` 仅允许 `succeeded`、`failed`、`cancelled`、`timeout`。技能结果字段包括：

- `skill_result_id`：每次结果创建时生成的唯一标识；`skill_name`：封闭技能名称，当前为 `wait_observe` 或 `auto_dialogue`；
- `reason_code`：机器可读原因代码，与自由文本 `reason` 并存；
- `started_at_utc`、`ended_at_utc`：UTC 时间；
- `previous_observation_id`、`next_observation_id`：结果前后的观测引用；
- `evidence_path`：Episode 内相对路径，例如 `evidence/skill-0001.json`，禁止绝对路径、`..` 和 Base64；
- `human_correction`：`corrected_status`、`corrected_at_utc`、`note`。

`TaskResult` 记录一次任务运行的汇总：`task_id`、`status`（`succeeded`、`failed`、`cancelled`、`timeout`、`handover`）、`reason_code`、`reason`、起止时间、`skill_result_ids` 和 `final_observation_id`。

`HumanEvent` 记录人工修正、接管、恢复和停止：`kind`（`correction`、`takeover`、`resume`、`stop`）、`occurred_at_utc`、`observation_id`、`skill_result_id`、`corrected_value` 和 `reason`。人工事件只保存结构化数据，不保存截图、用户名或本机路径。

新增字段保持旧 `events.jsonl` 可解析；未知字段忽略，未知 `event_type` 不导致解析失败。当前默认观察循环产生 Observation 和 `wait_observe` SkillResult，不伪造 TaskResult 或 HumanEvent；页面手动触发 `auto_dialogue` 时写入独立的 `skill_result` 与 `task_result`，人工纠正目前仍只由协议支持。

`EpisodeRecorder` 使用 `System.Text.Json`、单一 `StreamWriter` 和 `SemaphoreSlim` 串行追加并 Flush，没有无界队列。写入一旦开始便完整结束当前行；释放后拒绝新事件。停止顺序为：取消在途技能、退出 TaskRunner 与观察循环，再释放 Recorder。

## 技能协议

### `wait_observe`

- 输入：本轮 `GameRuntime`、episode id、generation、超时、lease 和外部取消令牌；服务默认超时为 10 秒。
- 行为：取得同 lease 的执行权后，仅构建一次 Observation，不持有或调用任何输入能力。
- 输出：`WaitObserveResult(skill_result, observation)`。Observation 状态为 `ok`、`empty`、`fallback` 或 `insufficient_evidence` 时技能成功；识别异常、lease 不可用和其他异常返回 `failed`。
- 外部取消与 lease 取消返回 `cancelled`，超时返回 `timeout`。默认服务每轮先记录可用 Observation，再记录 SkillResult，包括取消和超时等终态结果。

### `auto_dialogue`

- 调用边界：只能由智能任务页的“执行一次自动对话”按钮或代码显式传入本轮 `GameRuntime`、有效 lease 和超时时执行；没有模型自动调度。按钮触发时创建独立 Episode，并记录 `skill_result` 与 `task_result`。
- 行为：取得 lease 执行权后创建并 `OnEnabled` 一个 `AutoSkipTrigger`，每 200ms 截图一次。只有当前帧具有对话 UI 证据时才调用 `OnCapture`，非对话帧不会补充黑屏识别或输入。
- 正常结果：对话尚未激活时返回 `succeeded / dialogue-not-active`；对话开始后检测到结束返回 `succeeded / dialogue-ended`。
- 终态结果：外部或 lease 取消返回 `cancelled`，超时返回 `timeout`，重入、lease 不可用、异常及清理失败返回 `failed`，并附带结构化 `reason_code`。
- 清理：进入执行后无论成功、取消、超时或异常，均在 `finally` 中依次尝试 `AutoSkipTrigger.OnDisabled()` 和 `InputHub.ReleaseAll()`；清理异常会附加到结果原因，成功结果会改为 `failed / cleanup-failed`。
- 安全边界：该技能会发送自动剧情键鼠输入，不属于默认只读观察路径；同实例重入直接拒绝。

### AutoSkipTrigger 的协作式取消边界

`AutoSkipTrigger.OnCapture` 是同步方法，内部存在 `Thread.Sleep` 以及运行环境的同步 `Sleep`。外层令牌只能在截图、帧处理和异步间隔等检查点生效，无法即时打断已经进入的同步 Sleep 或同步识别/输入调用。

因此停止和超时不是强制线程终止：先取消 lease 与 TaskRunner，再等待在途 `OnCapture` 返回；随后执行技能 `finally` 清理、TaskRunner 收尾和 Recorder 释放。停止延迟可能包含当前同步 Sleep 的剩余时间，不能用单元测试中的即时取消替代真实游戏停止验收。

## 只读 Episode 回放

智能任务页列出 `User/IntelligentTask/Episodes` 下的目录，读取所选 Episode 的 `events.jsonl` 并在页面时间线中展示 Observation、SkillResult、TaskResult 和人工事件。回放只读取 JSONL：不回放键鼠输入、不请求模型、不执行历史建议、不修改 Episode 文件；损坏行跳过并显示跳过数量，未知 `event_type` 保留原始字段。

## 线程、取消和资源

- 默认观察由 `PeriodicTimer` 驱动单后台循环，下一轮必须等待上一轮完成；同一 lease 的执行门进一步保证技能不并发。
- 截图、PNG 编码和 OCR 在线程池执行，WPF DependencyProperty 和 ViewModel UI 状态只经 Dispatcher 更新。
- 取消在截图前、OCR 前和 OCR 后检查；自动剧情还在帧处理和 200ms 间隔处检查，但受上述同步 Sleep 边界约束。
- 默认每轮最多一次游戏截图；OCR 使用任务栏限定 ROI，以 1Hz 采样，避免进入逐帧模型回路。显式自动剧情使用独立的 200ms 节奏。
- 每帧创建的 `ImageRegion`、派生 ROI 和临时 `Mat` 在当轮释放；BetterGI 的识别资产缓存仍由原有缓存设施管理。
- Recorder 的取消只在开始写一行之前生效，写入与 Flush 中途不可取消。

## 验证与后续阶段

当前未提交 P2 工作树的主程序 x64 Debug 构建通过，IntelligentTask 定向测试 60/60 通过，评审 blocker/major 已修复。这些证据不代表真机验收通过；真实 WPF、OCR、自动剧情、停止按钮/热键、RuntimeStopped、超时和无遗留输入仍须验收。

后续顺序：

1. 先完成 P2 真机验收，覆盖同 lease 串行、协作式停止、同步 Sleep 在途收尾、异常清理和非智能 BGI 回归。
2. 再适配 `teleport`、`follow_path`、`auto_combat`、`interact`，分别提供结构化结果、取消、超时和松键验证。
3. 独立回环决策服务消费 Observation，返回技能请求；禁止第二个键鼠控制循环。
4. 评估 Lumine 协议迁移时同时处理观测频率、动作协议、grammar、校验和历史上下文，不能只修改 Prompt。
5. 小模型训练、LoRA、蒸馏和导出需要独立工程与带技能结果、任务成功及前后状态标签的数据集。
