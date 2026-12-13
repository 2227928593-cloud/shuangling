# 霜铃实验分支评测记录 · 2026-12-13

测试环境为 Windows、Python 3.13.9、实验分支 experiment/python-agent-v2。以下证据分开统计。

| 项目 | 本次观测 | 解释 |
| --- | --- | --- |
| 构建 | 通过 | 生成实验版 WPF 程序 |
| 原有 11 组回归脚本 | 通过已执行项 | 包括人格、待办、天气、提醒、Agent、桌面感知、窗口入口、启动与文件工具、中断以及提醒界面 |
| Python 单元测试 | 8/8 | 含真实本地语义模型、强制文字回退、重复提交防护、目标顺序和跨人格隔离 |
| Python 进程联调 | 通过 | 复用、拒绝、取消、超时、非法计划、两次重规划上限、关闭进程后恢复、错误完成拦截、实际本地 MCP 时钟 |
| 隔离 WPF | 通过 | 真实桌宠控件，模拟模型。C# → Python JSON → Python 原生工具调用 → C#，检查新增和编辑笔记、按需检索、模拟用量写入。规划进程只启动一次 |
| 模拟工具协议 | 30/30 | 模拟器按题目给出预设答案，检查工具名与指定参数。没有操作真实电脑 |
| 真实大模型 | 未运行 | 环境没有配置评测服务地址和模型名。无真实选工具准确率、费用或端到端成功率 |

## 耗时怎么读

本轮 30 道模拟题只启动一次 Python。首题 735 ms，后 29 题均值约 1.93 ms，逐题均值约 26.37 ms。脚本含调度开销的整轮均值为 27 ms。此前 6 道模拟题每次新建进程，历史均值 1013 ms。题目数量和环境不同，不能直接换算为真实用户任务提速比例。

模拟评测没有返回 Token 数据。WPF 的模拟服务另设 123 个 Token 作为测试值，检查能否正确记录。它不代表真实用量。

## 怎样复查

在实验目录运行下列命令。每次评测会更新 dist 里的对应报告。

```powershell
.\build.ps1
.\.venv\Scripts\python.exe -X utf8 -m unittest discover -s python -v
.\tests\test-agent-loop.ps1 -PythonPlanner
.\tests\test-agent-loop.ps1 -Evaluate
.\tests\test-python-wpf.ps1
```

模拟报告是 dist/mock-eval.json。真实评测另用 `-Evaluate -Live`，需要 SHUANGLING_EVAL_ENDPOINT、SHUANGLING_EVAL_MODEL 和服务要求的 SHUANGLING_API_KEY。它会向指定 HTTPS 地址发送 30 道合成题和可用工具说明，可能计费，结果写入 dist/live-eval.json。不采集用户桌面、不加载个人配置、不执行模型提出的动作。

本次未验证真实人工点击恢复确认框、真实服务联调、语音听感、自然计时到期、真实电源切换和单实例冲突。系统未允许创建两类符号链接，相关测试未覆盖。恢复逻辑已用模拟操作和真实 SQLite 文件跨 Python 进程验证。

[回到使用手册](overview.md)
