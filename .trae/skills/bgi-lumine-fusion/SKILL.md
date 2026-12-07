---
name: bgi-lumine-fusion
description: 管理本仓库 BGI 与 Lumine 融合项目的架构、实现、许可证和社区规范，不用于未经授权的发布操作。
---

# BGI Lumine Fusion

处理架构或实现前阅读 [智能任务基础设计](../../../Docs/design/intelligent-task-foundation.md) 和根目录 [README](../../../README.md)。

## 仓库隔离

- 当前仓库是 `phfxy1-bot/bgi_changing`，`origin` 只能指向该项目。
- `bgi-upstream` 是 `babalae/better-genshin-impact`，基线为 tag `0.67.0`、commit `6c222e1f1d0b8a6c7a1321cebee6fc626920c932`。
- `lumine-upstream` 是 `LumineResearch/Lumine2`，只作参考上游。
- 不向任何上游执行 push，不把上游 `origin` 当作项目仓库。

## 实现约束

- BGI C# 主程序负责 UI、Observation、任务生命周期、技能适配和输入租约；独立决策服务负责模型。禁止恢复 BGI/Lumine 双键鼠控制循环。
- 只读切片只借用 `GameRuntimeService.Current`，不得自行启动或停止游戏运行环境，不接入 `TaskRunner`，不修改全局 `InputHub`。
- 后台轮次顺序执行且可取消；截图/OCR 离开 WPF UI 线程；ViewModel 通过 Dispatcher 更新。
- 每轮截图资源当轮释放，DTO 不携带 `Mat` 或 `ImageRegion`。Recorder 不建立无界队列，写入后 Flush，释放后拒绝事件。
- 截图记录默认关闭；未来只能记录 Episode 内相对路径，不写 Base64、本机绝对路径或敏感配置。

## 许可证与数据

- BGI 代码及其衍生项目遵循 GPL-3.0，保留根目录 LICENSE 和上游归属。
- Lumine 源码为 Apache-2.0，但模型权重、数据集、模板和截图必须单独核查再分发权。
- 不提交 `.env`、令牌、用户配置、权重、缓存、真实日志、隐私截图或本机路径依赖。
- 本地决策服务默认只使用回环地址；披露模型输入、数据记录和网络权限。

## BGI 社区规则

- 主页面、TaskRunner、InputHub、触发器或内置技能的社区改动，先在 BGI 主仓库 Issue/设计讨论，再形成最小 PR；不要假设存在应用插件入口。
- 只有适合独立分发的 JS 内容才提交到 `bettergi-scripts-list` 的 `repo/js/<脚本目录>`，完整融合项目保留在自有仓库。
- 社区提交前重新读取目标仓库最新 README 和 https://bettergi.com/dev/pr.html ，以维护者最新规则为准。
- 核对 `main.js`、`manifest.json`、`settings.json`、资源、最低 `bgi_version` 和最小化 `http_allowed_urls`；API 必须存在于对应 `bettergi.d.ts`。
- 普通脚本 PR 不手工修改生成的 `repo.json`，不携带无关文件、缓存或构建产物。
- 网络、敏感数据、文件或系统操作使用安全默认值、最小权限和明确确认，并在 README 披露。
- 不提交 AI 生成的战斗策略。

## 授权边界

未经用户当次明确授权，不 commit、不 push、不创建 PR、不发布 Release，也不向社区提交内容。仓库映射或设计文档本身不构成发布授权。
