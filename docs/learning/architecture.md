# 霜铃 M7～M12 技术架构

## 从请求到回执

```text
WPF 手动自主任务
    ├─ C# 默认规划
    └─ Python 实验规划
         ├─ C# 保留目标、最近回执和桌面摘要
         ├─ LangGraph 准备资料 → 请求 C# 调用模型 → 检查提议
         ├─ LangGraph 任务状态 → SQLite 记录 → WPF 审批
         ├─ C# 工具执行 → 写回成功、失败或未知
         └─ 继续规划 / 等待恢复 / 核对目标 / 停止
```

- **M7**　[本机通信](../../src/PythonPlanner.cs)用标准输入输出传送单行 JSON。一个桌宠按需启动一个规划进程，一次处理一个请求。进程不继承 API 密钥。模型请求保留原有 HTTPS 出网检查。响应超时或协议异常时结束该进程，不重放当前操作。MCP 服务按调用另起本地子进程。
- **M8**　[规划图](../../python/planner.py)按连接词拆解子目标，复用编译后的图。普通模式校验模型输出的 JSON。原生模式要求服务支持 tools，每轮只允许一个调用，额外提供 finish_task 和 stop_task。[状态图](../../python/task_state.py)把每次事件作为一次图调用。等待人工确认时保存状态并退出本轮，由 C# 把下一事件交回图处理。没有把整个桌面操作交给模型。
- **M9**　[执行循环](../../src/AgentLoop.cs)在实际操作前提交状态，等待结果后写回回执。SQLite 事务按人格、任务编号和版本检查更新，过期恢复请求会被拒绝。恢复时不会复用上次的审批。目标核验采用有限的中文规则、工具成功回执、指定毫秒数和部分窗口前台状态。陌生表达可能被保守地判为未知。它无法理解任意应用内部的业务状态。
- **M10**　[离线检索](../../python/semantic.py)使用量化 BGE 中文编码器，将目标和当前人格的授权笔记编码成 512 维向量。按余弦相似度排序，阈值 0.56，最多两条。这是初步阈值。模型和分词器按 SHA-256 校验。不持久化笔记向量。模型无法加载时退回相邻双字匹配。
- **M11**　程序目录里的 agent-tasks.sqlite3 包含目标、人格编号、步骤状态、工具名、耗时和可用的用量统计。agent-runs.jsonl 还包含目标和结果摘要，可能有私人文字。它们是本机明文文件。缺失的模型用量记为 null。SQLite 不存截图、原始工具参数或完整观察。用户自定义笔记继续保存在 personality.json。
- **M12**　[时钟服务](../../python/clock_server.py)通过 MCP 标准输入输出连接。客户端只接受唯一的、标记为只读的 local_time 工具，以固定空参数调用。模型不能选择服务器地址、程序路径或启动参数。未开放监听端口。

## 在另一台 Windows 电脑准备环境

在项目根目录使用 Python 3.13、PowerShell 7 和原项目的 .NET Framework 构建环境。

```powershell
python -m venv .venv
.\.venv\Scripts\python.exe -m pip install -r python\requirements.txt
.\.venv\Scripts\python.exe -m pip check
.\build.ps1
```

本机已下载模型，虚拟环境与模型不提交 Git。换机后可选用下面的命令安装同一版本。下载地址固定在 [Xenova/bge-small-zh-v1.5](https://huggingface.co/Xenova/bge-small-zh-v1.5/tree/75c43b069aac4d136ba6bc1122f995fedcfd2781)，无需发送笔记。

```powershell
$base = 'https://huggingface.co/Xenova/bge-small-zh-v1.5/resolve/75c43b069aac4d136ba6bc1122f995fedcfd2781'
New-Item -ItemType Directory -Force .venv/bge | Out-Null
Invoke-WebRequest "$base/tokenizer.json" -OutFile .venv/bge/tokenizer.json
Invoke-WebRequest "$base/onnx/model_quantized.onnx" -OutFile .venv/bge/model_quantized.onnx
.\.venv\Scripts\python.exe -X utf8 -m unittest discover -s python
```

启动 dist 目录里的程序。Python 实验、恢复列表和 MCP 时钟都依赖上级目录里的 .venv 和 python 文件夹。使用普通桌宠功能不需要启动 Python。
