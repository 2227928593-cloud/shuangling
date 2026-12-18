# 霜铃 M5 记忆治理设计评审（仅方案，暂不改生产代码）

> **状态**：设计评审稿（对应 [PROJECT_HANDOFF.md](../PROJECT_HANDOFF.md) 第 5 节 P2 任务）。本阶段**不修改 M5 生产代码**，先对齐分层边界、治理缺口、自动化验收矩阵及回滚边界，待审阅批准后再实施。

---

## 1. 目标与安全契约约束

依据《霜铃开发宪法》第 4、5、6、10、12 条及 [agent-safety-contract.md](../agent-safety-contract.md)，M5 记忆治理的核心原则如下：

1. **最小权限与默认拒绝出网**：显式记忆默认不出网；跨人格完全隔离；任何窗口内临时授予的记忆读取权限在切换人格或关闭窗口后立即复位。
2. **明确分离四类数据**：临时运行状态、用户明确保存的本地偏好、人格显式长期记忆、对话历史与执行日志各自独立，**默认拒绝将工具执行结果、M4 条件查询结果或桌面观察结果自动写入长期记忆**。
3. **可查看、可修改、可删除、可撤销授权，且诚实披露边界**：删除本地记忆只清理后续检索与存储，**无法追回已发送至外部模型的数据**，也不会连带清空对话历史、任务状态库或运行/审计日志。

---

## 2. 现有本地数据与记忆四层清册（基于当前源码核实）

| 层级 | 数据对象与存储位置 | 写入来源与上限 | 读取者与出网条件 | 清理 / 撤销入口 |
|---|---|---|---|---|
| **L1 · 临时运行状态** | `todo-draft-<sha256(personaId)>.json`（[TodoStore.cs](../../src/TodoStore.cs#L91-L99)）；界面草稿 `chatInput` / `agentInput`；内存开关 `AllowChatNotes`（[PersonalityStore.cs](../../src/PersonalityStore.cs#L16)）、`pythonMemoryOption`（[PersonalityUi.cs](../../src/PersonalityUi.cs#L396-L399)）；M4 本地结果区 `taskQueryResult` | 待办预览自动落盘草稿；UI 窗口内手动勾选（默认 `false`） | 仅本窗口本轮使用；关闭预览清理草稿；切换人格或关闭窗口时重置 `AllowChatNotes = false` 与 `pythonMemoryOption.IsChecked = false`（[PersonalityUi.cs](../../src/PersonalityUi.cs#L60-L61), [L527-L535](../../src/PersonalityUi.cs#L527-L535)） | 关闭窗口、取消预览、取消勾选即时调用 `OutboundPolicy.Invalidate()` 并取消 `socialRequest` |
| **L2 · 用户本地偏好** | `personality.json` 中 `PersonaMemory.AskToRecordNextStep`（[PersonaMemory.cs](../../src/PersonaMemory.cs#L20)）；专注/勿扰/主动聊天开关 | 用户点击「询问 / 不询问 / 删除偏好」（[PersonalityUi.cs](../../src/PersonalityUi.cs#L273-L276), [L477-L487](../../src/PersonalityUi.cs#L477-L487)） | **仅本地使用，不出网**（专注结束本地事件提示 [PersonalityRuntime.cs](../../src/PersonalityRuntime.cs#L99-L113)） | 「删除偏好」置为 `null` 并原子保存 |
| **L3 · 人格显式长期记忆** | `personality.json` 中 `Data.Memory[personaId].Notes`（[PersonaMemory.cs](../../src/PersonaMemory.cs#L17), [L28-L30](../../src/PersonaMemory.cs#L28-L30)） | 仅用户在设置中手动添加/编辑；单条 ≤ 350 字，每人格上限 24 条（[PersonalityUi.cs](../../src/PersonalityUi.cs#L489-L516)）。工具回执、M4 查询、自主观察**均不自动写入** | **通道 A（普通聊天）**：需勾选 `AllowChatNotes`（仅本窗口），`PersonaModel.ReplyAsync`（[PersonaModel.cs](../../src/PersonaModel.cs#L152-L159)）取最近 6 条发送，并校验 `Memory` 字典无跨人格引用共享。<br>**通道 B（Python 规划）**：需同时启用 Python 规划并勾选 `pythonMemoryOption`，由 [AgentLoopUi.cs](../../src/AgentLoopUi.cs#L301-L302) 传入 [planner.py](../../python/planner.py#L69-L85)，经 [semantic.py](../../python/semantic.py#L9-L40) 固定 SHA-256 的本地 ONNX `bge` 模型（无笔记向量缓存、无网络下载，阈值 `>= 0.56`）或 bigram 余弦回退（阈值 `>= 0.1`）取最多 2 条相关笔记 | 设置内「删除所选」（带 `MessageBox` 二次确认）→ `OutboundPolicy.Invalidate()` → 原子保存 `personality.json`（失败则回滚内存列表）；删除自定义人格时同步 `Data.Memory.Remove(id)`（[PersonalityStore.cs](../../src/PersonalityStore.cs#L47-L53)） |
| **L4 · 对话历史与运行记录** | `personality.json` 中 `Turns`（≤ 48 条，每条 ≤ 1000 字）与 `Topics`（≤ 12 条）；`agent-runs.jsonl`（[AgentLoop.cs](../../src/AgentLoop.cs#L486-L543)）；`agent-tasks.sqlite3`（[task_state.py](../../python/task_state.py#L163-L187)）；`agent-audit.log`（[AgentAudit.cs](../../src/AgentAudit.cs#L12-L100)） | 普通聊天写入 `Turns`；自主任务写入 `agent-runs.jsonl` 与 `agent-tasks.sqlite3`；工具调用写入六字段无正文 `agent-audit.log` | 普通聊天携带 `Source == "chat"` 的最近 8 条 `Turns`（每条截断 400 字，[PersonaModel.cs](../../src/PersonaModel.cs#L160-L165)）；`agent-runs.jsonl` / `agent-tasks.sqlite3` / `agent-audit.log` 仅供本地记录与任务恢复（`task_state.py` 声明不存原始桌面观察或参数，但包含任务 `goal` 与步骤结果） | 删除自定义人格可连带移除该人格 `Turns`；**内置预设人格当前缺少独立的 `Turns` 清空入口** |

---

## 3. 源码核查发现的 M5 治理缺口与拟定方案

对照现有代码，已确认以下 3 项治理缺口需要在 M5 阶段评审并补齐：

### 缺口 M5-G1 · Python 多步任务中的笔记快照滞后
- **现状**：[AgentLoopUi.cs](../../src/AgentLoopUi.cs#L301-L309) 在点击开始执行时把 `identities.MemoryFor(profile.Id).Notes.ToArray()` 一次性快照进 `PlanningGateway`（[AgentRuntime.cs](../../src/AgentRuntime.cs#L19-L41)）。虽然取消勾选 `pythonMemoryOption` 时 [PersonalityUi.cs](../../src/PersonalityUi.cs#L396-L399) 会取消 `socialRequest`，但 `PlanningGateway` 本身不持有实时复核回调；若未来允许恢复任务（`SavedTask`）或在异步窗口期权限变化，`PlanningGateway` 仍可能持有旧 `notes` 引用。
- **拟定设计**：
  1. `PlanningGateway` 不再缓存静态 `string[] notes`，改为接收只读查询委托（例如 `Func<string[]> readAuthorizedNotes`），在每次 `PlanAsync` 发起请求前于同一状态检查窗口内复核：① 当前人格 ID 未变；② `pythonMemoryOption` 仍处于授权状态；③ 出网代数未失效。
  2. `SavedTask` 与 `agent-tasks.sqlite3` 明确禁止持久化任何 `Notes` 正文或检索分数，恢复任务时不继承前一次窗口的记忆授权开关（须由用户在新窗口显式重勾）。

### 缺口 M5-G2 · `Turns` 对话历史清理入口与发送范围提示
- **现状**：[AddMemorySettings](../../src/PersonalityUi.cs#L438-L459) 提供了 `Notes` 的增改删与 `AllowChatNotes` 开关，并提示「删除不会撤回已发送的内容，也不会清理聊天、任务库和旧日志」；但对于普通聊天**默认自动发送**的最近 8 条 `Turns`（[PersonaModel.cs](../../src/PersonaModel.cs#L160-L165)），内置人格目前无法单独在 UI 中一键清空，且面板未明示普通聊天会携带最近 8 条对话轮次。
- **拟定设计**（待用户评审拍板）：
  1. 在「人格与记忆」设置或聊天面板补充明确说明：普通聊天会发送当前人格设定、最近 8 条对话记录（每条截断 400 字），仅在勾选开关后才附加最近 6 条手动笔记。
  2. 评审是否新增带二次确认的「清空当前人格对话历史」按钮：执行前要求 `socialRequest == null`，清空 `memory.Turns`、`memory.Topics` 与 `memory.AwaitingReply = false`，调用 `OutboundPolicy.Invalidate()` 与 `SavePersonality()`（失败则回滚内存引用），**不自动删改显式 `Notes` 与本地偏好**。

### 缺口 M5-G3 · 删除与隐私边界的统一披露与交叉验证
- **现状**：`PersonalityUi.cs` 第 440 行已有准确提示，但与 `agent-runs.jsonl`、`agent-tasks.sqlite3`、`agent-audit.log` 的差异尚未在用户手册与评审用例中形成对照表。
- **拟定设计**：在设置说明与用户文档中固定列出各文件清理范围对照表：
  - 删除单条 `Note`：仅从 `personality.json` 移除该条；已发给模型服务的副本不可追回；`Turns`、`agent-runs.jsonl`、`agent-tasks.sqlite3`、`agent-audit.log` 保持独立不受影响。
  - 清空 `Turns`：仅清理 `personality.json` 中当前人格的聊天历史与话题状态；不影响显式 `Notes` 与独立待办/任务文件。
  - `semantic.py`：确认继续保持无磁盘向量缓存与 SHA-256 校验（[semantic.py](../../python/semantic.py#L1-L20)），删除笔记后无需额外清理向量索引文件。

---

## 4. M5 自动化验收矩阵（待实施后逐项验证）

所有测试均使用**合成人格、唯一合成标记（如 `M5_SENTINEL_<ID>`）与本地回环/模拟 HTTP 传输**，严禁使用真实个人笔记或调用付费真实模型。

| 用例编号 | 验收场景 | 验证方法与断言口径 |
|---|---|---|
| **M5-01** | **跨人格严格隔离** | 创建两个合成人格 A 与 B，分别写入唯一标记笔记 `M5_NOTE_A`、`M5_NOTE_B` 与对话 `M5_TURN_A`、`M5_TURN_B`。切换人格后检查：① UI 列表仅含当前人格笔记；② 模拟聊天 HTTP 请求体零包含对方标记；③ Python `PlanningGateway` 仅传入当前人格笔记，零跨人格泄露 |
| **M5-02** | **删除后永不重现（含语义与回退检索）** | 在人格 A 添加含唯一关键词的笔记并保存 → 删除该笔记并保存 → 销毁并重建 `PersonalityStore` 模拟重启：① `MemoryFor("A").Notes` 不含该条；② 调用 `python/planner.py` 的 `retrieve`（分别覆盖 `semantic.rank` 可用或模拟向量排序、以及 bigram 回退路径）均不命中已删内容 |
| **M5-03** | **普通聊天授权撤销** | 勾选 `AllowChatNotes` 发一条消息确认请求体含笔记 → 分别执行「取消勾选」「切换人格再切回」「关闭对话窗口重开」三种撤销操作 → 再发聊天消息，断言 `AllowChatNotes == false` 且 HTTP 请求体零包含任何笔记标记 |
| **M5-04** | **Python 规划笔记授权撤销** | 勾选 Python 规划与 `pythonMemoryOption` 发送规划请求确认含相关笔记 → 取消勾选 `pythonMemoryOption` 或切换人格 → 验证进行中请求立即取消且后续规划请求体与 Python `related_notes` 均为空、零包含笔记标记 |
| **M5-05** | **默认拒绝自动写入长期记忆** | 分别执行 M4 条件查询、待办增改完成、`list_dir` / `read_text_file`、自主桌面任务（含带伪指令文本的合成夹具）→ 断言 `Data.Memory[*].Notes` 条数与内容完全不变 |
| **M5-06** | **删除自定义人格连带清除记忆** | 为自定义人格写入 `Notes`、`Turns` 与 `AskToRecordNextStep` → 调用 `Delete` 并重启 `PersonalityStore` → 断言 `Data.Memory` 中不再存在该人格键 |
| **M5-07** | **并发编辑与落盘失败保护** | ① `socialRequest != null` 时尝试 `EditNote("delete")` 被拦截；② `personality.json` 只读/加锁导致保存失败时，`Notes` 与 `Turns` 回滚至修改前快照，不呈现虚假成功 |
| **M5-08** | **UI 边界披露与范围一致性** | 在隔离 WPF 测试中核对记忆设置面板的不可追回与删除范围说明文本可见；验证删除 `Note` 不影响无关的 `agent-audit.log`、待办或偏好设置 |

---

## 5. 实施步骤与回滚边界（评审批准后启动）

1. **阶段 A（不改界面结构的内核加固）**：实现 M5-G1（`PlanningGateway` 动态授权读取委托）并补齐 `M5-01 ~ M5-07` 离线自动化回归（C# 单元测试 + `python/test_runtime.py` + 隔离 WPF 测试）。
2. **阶段 B（视 M5-G2 评审结论）**：若确认增加「清空当前人格对话历史」按钮，补充 `PersonalityUi` 控件、二次确认、保存失败回滚与 `M5-08` WPF 回归。
3. **回滚边界**：M5 改动集中在 `PersonalityUi.cs`、`PersonalityStore.cs`、`AgentLoopUi.cs`、`AgentRuntime.cs` 及新增测试中；如回归失败，可按提交独立回滚，不影响 M4、M4.7 本地轮次监测及 `personality.json` 既有数据格式兼容。
