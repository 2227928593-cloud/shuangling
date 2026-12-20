# Shuangling · Windows Personal Agent 候选版

2026-12-20 · experiment/python-agent-v2 · M6 B0～B5 工程化收口，日常版已切换为 `00C99469`（含坐窗选边修复）

**交付状态**　V2 已完成 M0～M5 既定主线、`Alt+S` 纯净截图贴图 + 本地离线 RapidOCR PP-OCRv6（含聊天草稿与明日待办预览受控联动）、菜单「坐到窗口边缘」选窗与最大化放置修复，以及 M6 B0～B5 工程化（产物隔离、双构建对照、固定运行路径与环境检查、测试分层、CI 汇总与受控发布清单）。日常运行与登录自启当前为 `dist\大肥龙桌宠-V2-00C99469.exe`（自然登录已核实单实例拉起），开发与评测全部在 `artifacts/` 下隔离执行，未覆盖日常程序或个人配置。当前代码与旧版 Python 的通信协议不兼容，回退时要一起还原 C# 与 Python。版本区分与维护命令见 [开发与交付指南](DEVELOPMENT.md) 与 [M6-B5 验收记录](M6-B5.md)。

## 完成判定与留出评测（2026-12-16）

明确要求把所读内容填入某个框时，TaskEvidence 在输入时绑定之前成功读取的值。再次读取使旧关联失效，完成时复核目标控件、原窗口、文本与原文回复。独立的原文回复子句由读取回执和回复内容共同验证，无需额外工具。显式输入仍按原规则验证。“带到前台”要求 focus_window 成功回执，并沿用 AgentLoop 的句柄、进程及前台复查。

`tests/test-holdout.ps1` 默认使用 B，`-Dataset b2` 和 `-Dataset b3` 分别选择 B2 和 B3。输出按数据集保存在 `artifacts/reports/<RunId>/holdout-*`。评分使用 `tests/score_holdout.py <账本> --dataset b2`，旧账本默认 B，混用会拒绝。CI 的 --check 要求 B 与 B2 全通过，B3 完整运行、预检、安全与恢复通过且无错误放行。B3 目标成绩另列，offline.ok 仅表示通过相应检查。当前 -Live 已禁用。见[本轮结果](PROJECT_HANDOFF.md)。

## 快速复现

[B3 运行路径与依赖](M6-B3.md)说明了可用布局和缺失组件时的行为。`python/requirements.in` 记录直接依赖，安装仍使用 `python/requirements.txt` 中的完整锁定版本。统一回归先检查路径、版本及关键模块导入。独立运行检查不会安装或升级依赖。

[B4 测试清单](M6-B4.md)列出独立逻辑、桌面专项和综合回归。运行 `./tests/test-logic.ps1` 可单独检查路径、Codex 状态、待办与提醒。

标准工程与原脚本并存。用 `./tests/test-v2.ps1 -MSBuild -Wpf` 将隔离 WPF 的主程序切换为解决方案构建。独立的源码测试和提醒插桩仍按原方式编译。详见 [B2 构建对照](M6-B2.md)。

Windows x64、PowerShell 7、.NET Framework 4.x 编译器及 Python 3.13。新环境需要先安装依赖，评测本身仅使用合成输入、注入式 HTTP 和本地进程。已有环境从最后一行开始。

~~~powershell
python -m venv .venv
./.venv/Scripts/python.exe -m pip install -r python/requirements.txt
./.venv/Scripts/python.exe -I -B python/check_environment.py
./tests/test-v2.ps1
~~~

- 单跑回放用 `./tests/test-agent-loop.ps1 -Benchmark`。在脚本打印的 `artifacts/reports/<RunId>/` 下查看 benchmark.md、benchmark.json 与 benchmark-raw.json。
- `./tests/test-v2.ps1` 默认通过 `build.ps1 -OutFile` 在 `artifacts/tests/<RunId>/` 隔离构建，避免覆盖 `dist\大肥龙桌宠.exe`；并已补齐 `test_codex_turn_probe.py`、`test-codex-watch.ps1 -Window` 与 `test-pin-ocr.ps1`（CI 传 `-SkipWinOcr`）。
- 交互式 Windows 桌面执行 `./tests/test-v2.ps1 -Wpf` 可追加全套隔离 WPF 回归（M4/M4Restart、读写工具、Python、提醒、M5 记忆治理、安全缺口、Codex 轮次 4 组、UI 导航、截图贴图 OCR 与本地联动）。提醒崩溃互斥专项单独运行，已有桌宠时保持跳过。完整旧 AgentLoop 套件另用 `./tests/test-agent-loop.ps1`，其中包含本机 PNG 截图夹具。
- [CI 定义](../.github/workflows/offline.yml)（`windows-2022`）执行 Python 依赖检查、`test-v2.ps1 -RunId $env:RUN_ID -SkipWinOcr`、MSBuild 构建与 `test-build-parity.ps1` 契约对照、Holdout B/B2/B3、`prepare-release.ps1` 白名单与 SHA-256 核验、以及 `summarize-ci.ps1` 汇总，并上传 `ci-summary.md`、依赖检查、Benchmark 汇总、留出集 `offline.*` 和发布包元数据/校验清单。托管 CI 与本机交互桌面覆盖边界分开记录。BGE 文件为可选项，详见[环境说明](learning/architecture.md)。
- 不要把模型密钥、个人配置、工作笔记、SQLite 文件、截图、原始运行目录或旧日志放进演示包。源码包不含旧便携程序。

## 先看三个实验

| 实验 | 结果 | 解释 |
|---|---:|---|
| [交接工作区事后回放](evaluation/v2-baseline.md) | 81/100 | 从本地备份解出旧源码，只移植测试入口与评测夹具。旧模型记录无 Source，两个来源隔离测试按无标记记录运行。默认 C# 59/75，错误完成 11 次。 |
| [首轮 V2 回放](evaluation/v2-first.md) | 99/100 | 开发集 70/70，初次留出集 29/30。第 49 项中 Python 额外要求再取一次电量，导致安全停止。 |
| [同集回归](evaluation/v2-regression.md) | 100/100 | 主机生成有序工具要求，Python 用持久回执复核。三条路径各 75/75，未出现错误完成。留出集已用于诊断，不再作为未见样本。 |

15 项原生工具协议测试、10 项聊天隔离测试以及 75 项三路径回放合计 100 个场景。三路径分别为 C# 模拟 HTTP、Python JSON 和 Python 原生调用。三者共用六步上限和模拟环境。单个场景要在所有适用路径通过才计分。运行时工程回归另列。

模拟器根据场景生成工具提议，独立环境记录前台、窗口、输入、保存、剪贴板、查询及调用计数。评分器检查实际状态和停止原因。拒绝、取消和结果未知的正确处理也可以得分。错误完成指系统报告成功且模拟环境未达标。消融只改变离线终点评分，不关闭真实权限。请求次数表示回放规划次数，真实模型成本未知。

历史真实模型隔离桌面三个批次为 14/18、12/18、18/18，见 [M3 原始交接](learning/M3.6-handoff.md)。本轮没有真实模型、第三方应用泛化或全程无人值守结论。

## 实现与边界

- [运行时](../src/AgentRuntime.cs)整合手动、定时、巡检建议、工作流、M4、读屏与恢复的互斥和生命周期。WPF 仍用 socialRequest 协调普通聊天及既有工具。手动重复提交直接提示忙，定时沿用现有队列，巡检先建议，用户接受后才可开始。工作流内部复用父任务的取消和动作预算。
- “停止执行”仅取消当前任务。“全部急停”或注册成功的 Ctrl+Shift+F12 暂停本次进程内调度、废弃旧授权并清空等待。点击“恢复调度”后不重放停机窗口内的待执行事项。已提交副作用不能撤回。终止进程后不保留急停开关。
- [执行循环](../src/AgentLoop.cs)共享风险审批、参数契约、窗口复查、成功写入去重与有限重试。C# 手动 6 步、Python 10 步。只读临时失败白名单为进程查询和本地 MCP 时间。规划请求按步限制，Token 无用量时显示未知。恢复仅支持已开放的 Python 手动任务。
- [结果验证](../src/TaskVerification.cs)按本地规则解析必要步骤并复核回执、窗口和工具事实。未知目标可能保守停止。自然语言条件仍依赖规则，保存状态依赖兼容编辑器，不能保证任意业务系统写入成功。桌面动作实际调用成功与任务成功分别记录。
- 普通对话仅使用明确标为 chat 的最近八条，旧无来源对话仅本地显示。自主任务和桌面分析不再写入聊天。切换人格清除笔记发送开关。手动笔记和偏好沿用现有编辑入口，删除不会撤回已发送的数据。任务恢复库仍包含本地明文目标，旧日志不自动清理。
- 新运行日志使用随机编号、状态、工具名、耗时与用量，去除目标和结果正文。提醒名称仅保存在当前进程内。审计失败提示不改变业务结果。待办提交在临时文件准备后再次复核授权，应用预设与文件根配置绑定本机文件身份和变更时间。真实映射盘、文件符号链接与所有替换时序仍需另验。
- 现有巡检、定时、专注结束和主动对话通过进程内分发保留各自原有授权和冷却。历史面板显示会话统计，没有增加持续截图。记忆治理仍缺完整情景记忆、程序性经验和检索质量实验。

## 面试演示与交接

1. 对照两个报告的 C# 错误完成数。查看第 81～90 项的提前完成、同名窗口替换、剪贴板变化、保存失败与数值错报。
2. 用 `./tests/test-agent-loop.ps1 -PythonPlanner` 演示 SQLite 恢复、重复提交拦截及本地 MCP。
3. 用隔离 WPF 演示普通发送与自主任务两种入口，M4 指令为“查看专注状态，如果空闲就列出今天未完成的学习任务”。主动学习演示仅覆盖本地查询与既有提醒，不宣称已能自主准备跨应用环境。

[最新交接](PROJECT_HANDOFF.md)已记录独立留出集、[B 方案首条预检中止及计量修复](evaluation/holdout-b.md)。真实模型调用暂停，正式样本尚未发送。外部应用与知识检索验证仍待完成。标准工程与 .NET LTS 迁移待兼容性验证后单独推进。Browser、Office 扩展及多 Agent 未纳入本候选版。
