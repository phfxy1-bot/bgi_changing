# 智能任务只读基础

## 基线与目标

- BetterGI tag：`0.67.0`
- BetterGI commit：`6c222e1f1d0b8a6c7a1321cebee6fc626920c932`
- 构建目标：`net10.0-windows10.0.22621.0`，x64，.NET 10 SDK
- 当前交付：智能任务只读 UI、Observation、Episode JSONL 和单元测试。

当前切片不实现模型动作、技能接管、训练、Lumine Client/Server 迁移或 `IntelligentTaskLease`，也不修改 `TaskRunner`、全局 `InputHub`、既有触发器和技能。

## 模块与文件所有权

| 模块 | 所有权 |
|---|---|
| `IntelligentTaskPage` / ViewModel | 按钮、状态、OCR 摘要、内存预览和 Episode 路径显示 |
| `IntelligentTaskService` | Episode 生命周期、顺序后台循环、取消和事件发布 |
| `ObservationBuilder` | 单帧截图内容、限定 ROI OCR、QuestWatch 语义解析、剧情状态与 PNG 编码 |
| `EpisodeRecorder` | 单个 `events.jsonl` 的串行追加、序号、Flush 和释放 |
| Model DTO | 可序列化托管数据，不持有 `Mat`、`ImageRegion` 或 WPF 对象 |

`IntelligentTaskService` 每次使用时读取 `GameRuntimeService.Current`，只借用其 `Capture`。未在原启动页启动截图器时拒绝开始观察。服务不得启动、停止或释放运行环境。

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

## Episode 协议

每次开始观察创建独立目录：

```text
User/IntelligentTask/Episodes/<episode-id>/
└── events.jsonl
```

每行是一个 Episode 事件信封：

- 公共字段：`schema_version`、`event_id`、`episode_id`、`sequence`、`occurred_at_utc`、`event_type`；
- `event_type=observation` 时携带 `observation`；
- `event_type=skill_result` 时携带 `skill_result`，预留给后续技能适配层。

`SkillResult.status` 仅允许 `succeeded`、`failed`、`cancelled`、`timeout`。当前切片只产生 Observation，不伪造技能执行结果。

`EpisodeRecorder` 使用 `System.Text.Json`、单一 `StreamWriter` 和 `SemaphoreSlim` 串行追加并 Flush。没有无界队列。写入一旦开始便完整结束当前行；释放后拒绝新事件。停止顺序为：取消并退出观察循环，再释放 Recorder。

## 线程、取消和资源

- `PeriodicTimer` 驱动单后台循环，下一轮必须等待上一轮完成。
- 截图、PNG 编码和 OCR 在线程池执行，WPF DependencyProperty 和 ViewModel  UI 状态只经 Dispatcher 更新。
- 取消在截图前、OCR 前和 OCR 后检查。
- 每轮最多一次游戏截图；OCR 使用任务栏限定 ROI，以 1Hz 采样，避免进入逐帧模型回路。
- 每帧创建的 `ImageRegion`、派生 ROI 和临时 `Mat` 在当轮释放；BetterGI 的识别资产缓存仍由原有缓存设施管理。
- Recorder 的取消只在开始写一行之前生效，写入与 Flush 中途不可取消。

## 后续阶段

1. 增加输入租约和技能生命周期，不改变现有 BGI 自动化语义。
2. 将剧情、战斗、传送和寻路包装成具有结构化结果的 C# 技能。
3. 独立回环决策服务消费 Observation，返回技能请求；禁止第二个键鼠控制循环。
4. 评估 Lumine 协议迁移时必须同时处理观测频率、动作协议、grammar、校验和历史上下文，不能只修改 Prompt。
5. 小模型训练、LoRA、蒸馏和导出需要独立工程与带技能结果、任务成功及前后状态标签的数据集。

每个阶段分别进行真实游戏人工验收；构建和单元测试不构成键鼠安全性验证。
