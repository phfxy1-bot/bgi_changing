# BGI Lumine Fusion

基于 [BetterGI](https://github.com/babalae/better-genshin-impact) 0.67.0 的原神智能任务融合实验。项目保留 BetterGI 的 Windows UI、视觉感知和可靠自动化能力，后续由独立本地决策服务接入模型决策。

当前阶段是**只读基础设施**：智能任务页面可以开始/停止观察，显示任务 OCR 摘要、剧情状态与画面预览，并将结构化 Observation 写入本地 Episode；页面还可只读回放历史 Episode。当前版本不会调用模型、执行技能或发送额外键鼠输入。

## 仓库与上游

| 角色 | 地址 |
|---|---|
| 融合项目 | https://github.com/phfxy1-bot/bgi_changing |
| BetterGI 主程序上游 | https://github.com/babalae/better-genshin-impact |
| BetterGI 脚本社区 | https://github.com/babalae/bettergi-scripts-list |
| Lumine 参考上游 | https://github.com/LumineResearch/Lumine2 |

源码基线为 BetterGI tag `0.67.0`，精确提交 `6c222e1f1d0b8a6c7a1321cebee6fc626920c932`。基线导入提交与上游提交的 tree id 一致。

## 当前能力

- 复用 BetterGI 已启动的 `GameRuntimeService.Current`，不会自行启动或停止截图器。
- 每轮顺序执行截图、限定 ROI 的 Paddle OCR、任务文本解析和剧情 UI 观测，不重叠轮次。
- 保留任务原文、归一化文本、目标类型、目标名称、距离、高低方向和剧情状态。
- 每个 Episode 单独写入 `User/IntelligentTask/Episodes/<episode-id>/events.jsonl`。
- Episode 支持 `observation`、`skill_result`、`task_result` 和 `human_event` 事件；新增字段均可空，旧记录仍可解析。
- 智能任务页可读取历史 JSONL 并展示只读时间线；不回放键鼠输入、不请求模型、不执行历史建议。
- 页面预览使用内存中的 PNG 数据；截图文件记录默认关闭，JSONL 不保存 Base64 图像。
- 不接入 `TaskRunner`，不修改全局 `InputHub`，不改变既有触发器或技能的生命周期。

详细协议和所有权约束见 [智能任务基础设计](Docs/design/intelligent-task-foundation.md)。

## 构建与测试

要求：

- 64 位 Windows 10 或更高版本。
- .NET 10 SDK。
- Windows SDK `10.0.22621.0` 或更高兼容版本。

```powershell
dotnet build BetterGenshinImpact/BetterGenshinImpact.csproj -c Debug -p:Platform=x64
dotnet test Test/BetterGenshinImpact.UnitTest/BetterGenshinImpact.UnitTest.csproj -c Debug -p:Platform=x64 --filter "FullyQualifiedName~IntelligentTask"
```

实际 WPF 页面观感、真实游戏截图和 OCR 质量仍需人工验收；单元测试不能替代这些验证。

## 数据与安全边界

- Episode 可能包含游戏任务文本和事件时间，请在上传或分享前检查内容。
- 截图帧不落盘；未来若显式启用，只允许写入 Episode 内 `frames/` 相对路径。
- 技能证据只允许 Episode 内相对路径，不写绝对路径或 Base64；人工事件只保存结构化数据。
- 回放是只读视图，不执行历史建议，也不修改 Episode 文件。
- 不提交 `.env`、访问令牌、用户配置、模型权重、缓存、真实日志或隐私截图。
- 当前只读切片没有模型网络请求。后续本地决策服务默认仅监听回环地址，并需单独披露输入输出和网络权限。

## 开源与社区

本项目是 BetterGI 的 GPL-3.0 衍生项目，根目录 [LICENSE](LICENSE) 保留 GNU GPL-3.0 全文。BetterGI 与 Lumine 的代码、模型权重、数据集、模板和截图具有不同的许可与再分发边界；引入任何新资产前必须逐项核查并保留声明，不能因为 Lumine 源码使用 Apache-2.0 就推定其模型或数据集可再分发。

涉及 BetterGI 主页面、任务生命周期、输入所有权、触发器或内置技能的社区贡献，先向 BetterGI 主仓库提交 Issue 或设计讨论，再形成最小 PR。适合独立分发的 JS 脚本才进入 `bettergi-scripts-list`；完整融合项目保留在本仓库。不提交 AI 生成的战斗策略。

## 使用

先从 BetterGI“启动”页正常启动游戏截图，再打开“智能任务”页并选择“开始观察”。停止观察只会结束本页的记录循环，不会停止游戏截图，也不会释放或接管既有自动化输入。
