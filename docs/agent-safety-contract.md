# 霜铃一期安全契约

## M7 受控只读能力增补（2026-12-20：`search_text_files`）

以下条款增补第 12 个内置只读工具 `search_text_files`（白名单目录受控关键字检索），前置威胁模型与测试矩阵详见 [M7-file-search-security-review.md](M7-file-search-security-review.md)。后文原一期 11 工具冻结基线保持不变。

| 栏目 | 增补契约与证据 |
| --- | --- |
| 入口与权限级别 | 对话精确意图「搜索文件」（带尾缀路径或关键字由本地直接拦截，零模型请求）或折叠区「更多操作 → 搜索白名单文件…」，独立窗口。`ToolAccess.ReadOnly`，`CanReturnResultToModel=false`。 [FileToolUi.cs](../src/FileToolUi.cs) · [FileSearchEngine.cs](../src/Modules/Files/FileSearchEngine.cs) · [AgentTools.cs](../src/AgentTools.cs) |
| 模型能看到和提议什么 | 仅在线开启搜索窗口时发送固定意图 `"搜索文件"` 与单项目录 `search_text_files`，仅接受空参数 `arguments: {}`；选根、输入关键字、执行搜索、取消与命中预览均为纯本地独立请求，路径/关键字/匹配行永不出网。 |
| 本地参数与安全边界 | 仅允许 `file-roots.json` 校验通过的本地固定卷绝对目录；严禁 `Directory.EnumerateFiles(..., AllDirectories)`，全程通过 `LocalFileHandles` 祖先句柄链（`CaptureFrame`/`RestoreFrame`）防重解析点/junction/TOCTOU 逃逸；仅扫描 `.txt/.md/.json/.csv/.log`、单硬链接（`SingleLinkLength`）、≤ 1 MiB、严格 UTF-8。 |
| 有界限额与取消 | 禁用正则（纯字面量 `IndexOf`，关键字 `1..120` 字符禁控制字符）；硬上限：递归深度 `8`、遍历条目 `2000`、扫描文件 `200`、总读字节 `4 MiB`、总命中 `100`（单文件 `10`）、摘要 `120` 字符（保护代理对）、硬超时 `10 秒`。支持取消按钮、切根、关窗立即中止。 |
| 发布复查、预览与审计 | 结果发布前经 `TryPublishSearch`（复查取消、`file-roots.json` SHA-256 + `ChangeTime`、根句柄身份）与 `agentTools.TryPresent` 原子核验；点击「预览所选文件」走受绑定 `SearchResult.SelectMatch` 与独立 `read_text_file` 权限复查。结果永不入对话历史或长期记忆；沿用六字段匿名审计（零关键字/路径/正文泄露）。 |

## 当前源码试用版补充（2026-12-12）

以下条款适用于「对话与记忆」中的桌面分析、自主执行、个人工作流和定时任务。后文的冻结基线仅描述旧版单步工具，不能用来判断新入口的权限。

- **出网**。新配置默认不附带截图。开启前明确提示手动和定时任务的数据用途，保留旧配置已保存的布尔值。关闭后两条模型通道都去掉图片，发送前复查授权。窗口标题、控件文字、任务及工具反馈仍可能发往配置的模型服务。单独的本地 PNG 归档属于桌面操作，不受模型附图选项控制。
- **执行**。只读步骤免确认。常规步骤默认逐次确认，自主控电脑开启后可免确认。高风险步骤始终确认。嵌套工作流沿用同一规则，拒绝、无效计划、失败或结果未知均停止。停止按钮或注册成功的 Ctrl+Shift+F12 可取消后续步骤，无法撤销已提交的系统操作。
- **核实**。新应用检查进程与可见窗口归属，前台切换复查窗口身份。笔记核对写入字节，移动核对源和目标，PNG 核对格式与尺寸。无法确认应用窗口时返回结果未知。模型声明完成不保证第三方应用内部业务已完成。
- **调度**。按本地日期在到点后五分钟内入队，每轮最多领取一条，忙时等待。排队仅在本次连续运行中保留，勿扰、睡眠、跨日、时钟回退或轮询中断五分钟会清空等待队列。领取日期先落盘，保存失败不执行。进程若在领取后退出，当日不会自动重试。
- **记录**。程序目录的 `agent-runs.jsonl` 记录目标、状态和可用的步骤摘要，可能含个人文字，不保存截图。当前日志超过 512 KiB 后在下一次写入时轮换，界面显示当前文件最近 20 条。学习快捷入口只在本机显示今日首项，确认后开始计时。编程准备只尝试切换已打开的 VS Code 窗口。

## 1. 冻结范围与证据

冻结提交为 `c063c0f2dbe0fc0857419994f6ca7b91a9b32901`，实施开始时 Git 工作区干净。本契约描述该版本 11 个 Agent 工具的生产行为。源码链接以该提交的文件及行号为准。规范依据为海狗在本次评审提供的《霜铃开发宪法 v1.0》及《收敛路线 M0–M5》。历史实测及待测步骤见[回归基线](regression-baseline.md)。M0 只整理文档和证据。

以本仓库 `build.ps1` 编译 `src/*.cs` 得到的 `dist/大肥龙桌宠.exe` 为真实 WPF 入口。手工验收从「人格与主动对话 → 对话与记忆」进入。合成数据的隔离 WPF 可复用同一控件入口。构建证明能够编译，行为验收由相应入口的观测结果判定。 [构建](../build.ps1#L9) · [应用入口](../src/ShuanglingDesktop.cs#L135) · [对话分流](../src/PersonalityUi.cs#L251)

## 2. 共通调用链

- **注册与入口。** `InitializePersonality` 注册五个只读工具和六个写入工具。网页和应用属于系统动作，注册与审计仍使用 `Write`。文字意图和按钮由 WPF 本地分流。普通对话进入自己的记忆与回复路径。 [注册](../src/PersonalityRuntime.cs#L26) · [分流](../src/PersonalityUi.cs#L251)
- **请求和模型提议。** `AgentTools.BeginRequest` 绑定 RequestId、固定工具名和意图、人格 ID 与版本、工具启用版本，以及本次目录快照。对应工具启用时目录仅一项，禁用时为空。联网提议的消息只包括固定协议、目录的 `name/description/access/canReturnResultToModel` 和标准意图。HTTP 封装另含模型名、`stream=false` 和已配置的认证。响应必须可解析为一次调用，名称匹配请求和目录，`arguments` 存在且为空。配置模型时须通过该提议验证才进入相应路径。离线路径按本地固定意图建立请求。各工具的真实参数在下节列明。 [解析](../src/AgentTools.cs#L24) · [请求](../src/AgentTools.cs#L159) · [提议验证](../src/AgentTools.cs#L241) · [消息](../src/PersonaModel.cs#L76) · [发送](../src/PersonaModel.cs#L104)
- **批准与执行。** 写工具的 WPF 预览本地创建 `ToolApproval`。确认得到的 Grant 匹配完整 RequestId、工具名和序列化参数快照，参数在快照中保存在只读字典内。更新预览、撤销或消费都会推进批准修订号。注册表先校验调用和权限，再把 `tryBegin` 交给实际处理器。回调复查当前人格、启用版本和模型提议状态，在每次执行中最多成功一次，写工具在此消费 Grant。工具自己的目标复查和提交点见各节。只读工具也需满足目录、参数和执行复查。 [授权](../src/ToolApproval.cs#L6) · [执行](../src/AgentTools.cs#L270) · [当前权限](../src/AgentTools.cs#L332)
- **失效与展示。** 人格版本改变、人格切走再切回以及工具关闭再开启可使旧请求失效。用户界面的模型设置保存也调用 `ChangePersonality`，该方法推进版本并取消当前模型请求。`TryPresent` 在注册表锁内复查请求当前性及权限级别，并在同一检查范围内调用展示回调。各工具另有窗口、取消、预设或根目录复查条件。已成功读取或提交、随后抑制界面发布时，执行审计仍保留实际结果。创建待办的成功展示差异见 [F-001](#f-001)。 [版本](../src/AgentTools.cs#L221) · [人格取消](../src/PersonalityRuntime.cs#L60) · [模型设置](../src/PersonalityUi.cs#L376) · [展示](../src/AgentTools.cs#L256)
- **本地结果与历史。** 11 项登记均声明 `CanReturnResultToModel=false`。工具分支在普通聊天的 `PersonaMemory.AddTurn` 之前返回。工具输出经本地结果控件或文件浏览器展示，执行后没有发送结果的第二次模型请求。自然完成专注后的伴侣完成记录和本地事件提示属于原有计时流程，参见 `start_focus`。普通聊天请求及本地环境数据的发送边界另见第 6 条对照。 [对话分流](../src/PersonalityUi.cs#L251) · [结果控件](../src/PersonalityUi.cs#L326) · [普通聊天](../src/PersonalityRuntime.cs#L199) · [专注完成](../src/CompanionFeatures.cs#L167)
- **六字段审计。** 可归属请求的执行与显式拒绝通过注册表记录，预览中间状态和 UI 发布无独立审计字段。`agent-audit.log` 为本地 UTF-8 JSON Lines。每条只有 `time`（UTC）、`tool`、`access`、`decision`、`result`、`requestId`（GUID 的前八个十六进制字符）。访问级别为 `read_only/write/unknown`，未知工具名为 `unknown`。决策为 `approved_local_intent/approved_confirmation/denied`，结果为 `success/failed/interrupted_unknown`。正文、业务参数、目标、路径和完整 ID 都不在这六字段内。256 条队列，当前文件及一份轮换文件默认各 1 MiB。日志可能因队满、不可写或进程被终止而缺失，短 ID 可能碰撞。副作用依据业务状态或实际系统行为判定，恢复及幂等用完整业务 ID。 [执行和拒绝](../src/AgentTools.cs#L309) · [字段及队列](../src/AgentAudit.cs#L14) · [轮换](../src/AgentAudit.cs#L78) · [F-002](#f-002)

## 3. 十一个工具的独立契约

以下“共通审计”引用第 2 章六字段约定。“仅本地结果”表示本地控件展示，工具结果未加入对话历史、长期记忆或模型请求。另有业务落盘时在对应行注明。

### `get_today_tasks`

| 栏目 | 冻结行为与证据 |
| --- | --- |
| 入口与权限级别 | 「对话与记忆」的「查询今日任务」按钮或 TodayTaskQuery 明确匹配的文字。ReadOnly。 [PersonalityUi.cs 256](../src/PersonalityUi.cs#L256) · [PersonalityUi.cs 307](../src/PersonalityUi.cs#L307) · [AgentTools.cs 367](../src/AgentTools.cs#L367) |
| 模型能看到和提议什么 | 联网时按钮与文字共用 QueryReadTool，发送标准意图及 get_today_tasks 单项，接收空参数提议。离线构造同名调用与空字典。 [PersonalityRuntime.cs 139](../src/PersonalityRuntime.cs#L139) · [AgentTools.cs 180](../src/AgentTools.cs#L180) |
| 本地参数与绑定快照 | 执行参数为空。本地 ReadTodayTasks 读取 companion.json 对应的内存日期和学习清单，并按本机当天取未完成项。 [CompanionFeatures.cs 31](../src/CompanionFeatures.cs#L31) · [CompanionFeatures.cs 242](../src/CompanionFeatures.cs#L242) · [AgentTools.cs 391](../src/AgentTools.cs#L391) |
| 预览、授权与撤销 | 无需一次性 Grant，明确查询及当前只读目录提供准入。模型取消、格式错误和拒绝在该查询入口结束。 [PersonalityRuntime.cs 149](../src/PersonalityRuntime.cs#L149) · [PersonalityRuntime.cs 174](../src/PersonalityRuntime.cs#L174) |
| 最终复查点与可发生的副作用 | 同步只读处理器在读取前调用 tryBegin。查询无需生成、写入或改动学习清单。 [AgentTools.cs 131](../src/AgentTools.cs#L131) · [AgentTools.cs 380](../src/AgentTools.cs#L380) · [CompanionFeatures.cs 242](../src/CompanionFeatures.cs#L242) |
| 结果展示与数据去向（落盘、审计、历史、模型） | 结果区区分有未完成、全部完成、无当天数据。窗口及人格版本一致，且经 TryPresent 复查后展示。仅本地结果，查询无业务落盘，适用共通审计。 [PersonalityRuntime.cs 194](../src/PersonalityRuntime.cs#L194) · [AgentTools.cs 391](../src/AgentTools.cs#L391) |
| 失败、恢复、幂等及对应 RB/U 证据 | 异常按查询提示结束；重新查询为新请求。 [RB-009](regression-baseline.md#rb-009) · [RB-010](regression-baseline.md#rb-010) · [RB-011](regression-baseline.md#rb-011) · [U-001](#u-001) · [U-003](#u-003) · [U-004](#u-004) |

### `create_todo`

| 栏目 | 冻结行为与证据 |
| --- | --- |
| 入口与权限级别 | 文字意图提取事项，或点击「添加明日待办」直接填表。Write。 [PersonalityUi.cs 292](../src/PersonalityUi.cs#L292) · [PersonalityUi.cs 308](../src/PersonalityUi.cs#L308) · [TodoStore.cs 376](../src/TodoStore.cs#L376) |
| 模型能看到和提议什么 | 文字路径配置模型时发送固定「添加一条明日待办」和本工具目录，只允许空参数提议。按钮显式关闭模型建议。 [AgentTools.cs 192](../src/AgentTools.cs#L192) · [TodoUi.cs 43](../src/TodoUi.cs#L43) · [PersonalityUi.cs 308](../src/PersonalityUi.cs#L308) |
| 本地参数与绑定快照 | 本地标题来自文字提取、编辑或人格草稿。预览固定本机明日日期；恢复沿用保存的日期、标题和 RequestId。Grant 绑定该 ID、工具名、标题、绝对日期及预览修订。 [TodoUi.cs 17](../src/TodoUi.cs#L17) · [TodoUi.cs 127](../src/TodoUi.cs#L127) · [TodoStore.cs 369](../src/TodoStore.cs#L369) |
| 预览、授权与撤销 | 确认前可保存当前人格的本地草稿，保存确认按钮等待最新有效草稿成功落盘。关闭、取消或拒绝撤销授权并尝试清理草稿。明确点击确认才签发一次性 Grant。 [TodoUi.cs 125](../src/TodoUi.cs#L125) · [TodoUi.cs 153](../src/TodoUi.cs#L153) · [TodoUi.cs 165](../src/TodoUi.cs#L165) · [TodoStore.cs 73](../src/TodoStore.cs#L73) |
| 最终复查点与可发生的副作用 | 预览期间的草稿写入独立于 Agent 正式提交，确认前不得新增正式待办。正式提交在 TodoStore 锁内 tryBegin 通过后，以临时文件原子替换或移动写入 todos.json。确认后的权限持续范围见 F-003。 [TodoStore.cs 119](../src/TodoStore.cs#L119) · [TodoStore.cs 200](../src/TodoStore.cs#L200) · [F-003](#f-003) |
| 结果展示与数据去向（落盘、审计、历史、模型） | 本地草稿文件按人格 ID 哈希命名，包含 RequestId、标题和日期。正式结果成功时直接写入当前结果区，失败显示在预览内。成功回调缺少共用展示复查，见 F-001。两种文件均在本地。工具结果不进历史或模型，注册表审计正式执行及归属明确的拒绝。 [TodoStore.cs 91](../src/TodoStore.cs#L91) · [TodoUi.cs 132](../src/TodoUi.cs#L132) · [TodoUi.cs 185](../src/TodoUi.cs#L185) · [F-001](#f-001) |
| 失败、恢复、幂等及对应 RB/U 证据 | 草稿失败可重试保存草稿；中断恢复最近已保存版本且须再次点击确认。相同 ID 的原创建标题和日期返回已保存，冲突失败。已提交的历史结果以正式存储为准。 [TodoStore.cs 55](../src/TodoStore.cs#L55) · [TodoStore.cs 129](../src/TodoStore.cs#L129) · [RB-001](regression-baseline.md#rb-001) · [RB-012](regression-baseline.md#rb-012) · [RB-013](regression-baseline.md#rb-013) · [RB-014](regression-baseline.md#rb-014) · [RB-015](regression-baseline.md#rb-015) · [RB-016](regression-baseline.md#rb-016) · [RB-017](regression-baseline.md#rb-017) · [RB-018](regression-baseline.md#rb-018) · [RB-019](regression-baseline.md#rb-019) · [RB-020](regression-baseline.md#rb-020) · [U-009](#u-009) |

### `list_todos`

| 栏目 | 冻结行为与证据 |
| --- | --- |
| 入口与权限级别 | 「查看今日待办」等本地整句意图。ReadOnly。 [PersonalityUi.cs 274](../src/PersonalityUi.cs#L274) · [TodoStore.cs 330](../src/TodoStore.cs#L330) |
| 模型能看到和提议什么 | 联网只给固定「查看今日待办」和本工具目录，接收同名空参数。离线构造本地空参数调用。 [AgentTools.cs 196](../src/AgentTools.cs#L196) · [PersonalityRuntime.cs 157](../src/PersonalityRuntime.cs#L157) |
| 本地参数与绑定快照 | 执行参数为空，锁内通过 tryBegin 后取本机当天日期并读取 todos.json 中当天未完成的独立待办。 [PersonalityRuntime.cs 30](../src/PersonalityRuntime.cs#L30) · [TodoStore.cs 40](../src/TodoStore.cs#L40) · [TodoStore.cs 346](../src/TodoStore.cs#L346) |
| 预览、授权与撤销 | 无需 Grant，明确查询及当前只读目录准入。查询本身不改待办。 [TodoStore.cs 40](../src/TodoStore.cs#L40) · [TodoStore.cs 346](../src/TodoStore.cs#L346) · [PersonalityRuntime.cs 172](../src/PersonalityRuntime.cs#L172) |
| 最终复查点与可发生的副作用 | 锁内权限复查先于日期和文件读取。晚到的异步结果还须检查窗口、人格及工具版本。 [TodoStore.cs 40](../src/TodoStore.cs#L40) · [PersonalityRuntime.cs 194](../src/PersonalityRuntime.cs#L194) |
| 结果展示与数据去向（落盘、审计、历史、模型） | 显示当天未完成条数和标题，同名分别计；草稿不在此文件。仅本地结果，无业务落盘，适用共通审计。 [TodoStore.cs 40](../src/TodoStore.cs#L40) · [PersonalityRuntime.cs 194](../src/PersonalityRuntime.cs#L194) |
| 失败、恢复、幂等及对应 RB/U 证据 | 缺文件或无记录为零，坏文件和不可读为失败。成功读但被抑制仍按执行审计。 [RB-025](regression-baseline.md#rb-025) · [RB-027](regression-baseline.md#rb-027) · [RB-028](regression-baseline.md#rb-028) · [RB-029](regression-baseline.md#rb-029) · [RB-061](regression-baseline.md#rb-061) · [RB-062](regression-baseline.md#rb-062) · [U-001](#u-001) |

### `get_focus_status`

| 栏目 | 冻结行为与证据 |
| --- | --- |
| 入口与权限级别 | 「查看专注状态」等固定问法。ReadOnly。 [PersonalityUi.cs 286](../src/PersonalityUi.cs#L286) · [AgentTools.cs 412](../src/AgentTools.cs#L412) |
| 模型能看到和提议什么 | 联网只发固定意图和本工具目录，接收同名空参数；离线调用由本地生成。 [AgentTools.cs 204](../src/AgentTools.cs#L204) · [PersonalityRuntime.cs 157](../src/PersonalityRuntime.cs#L157) |
| 本地参数与绑定快照 | 执行参数为空。FocusSnapshot 用本地 UTC、截止时间、暂停秒数和休息标记计算状态。 [CompanionFeatures.cs 197](../src/CompanionFeatures.cs#L197) · [AgentTools.cs 460](../src/AgentTools.cs#L460) |
| 预览、授权与撤销 | 无需 Grant，明确查询后按共通请求状态准入。 [AgentTools.cs 428](../src/AgentTools.cs#L428) · [PersonalityRuntime.cs 149](../src/PersonalityRuntime.cs#L149) |
| 最终复查点与可发生的副作用 | 读取前 tryBegin。读取状态的查询不推进计时器或写盘。 [AgentTools.cs 131](../src/AgentTools.cs#L131) · [AgentTools.cs 428](../src/AgentTools.cs#L428) · [CompanionFeatures.cs 197](../src/CompanionFeatures.cs#L197) |
| 结果展示与数据去向（落盘、审计、历史、模型） | 结果区显示空闲、专注、休息、专注暂停或休息暂停和剩余秒数。发布复查窗口、人格和工具。仅本地结果，无业务落盘，适用共通审计。 [AgentTools.cs 445](../src/AgentTools.cs#L445) · [PersonalityRuntime.cs 194](../src/PersonalityRuntime.cs#L194) |
| 失败、恢复、幂等及对应 RB/U 证据 | 暂停秒数冻结。到期但原计时器尚未处理时，状态仍为原阶段且剩零秒。 [RB-023](regression-baseline.md#rb-023) · [RB-026](regression-baseline.md#rb-026) · [RB-027](regression-baseline.md#rb-027) · [RB-061](regression-baseline.md#rb-061) · [RB-062](regression-baseline.md#rb-062) · [U-001](#u-001) |

### `complete_todo`

| 栏目 | 冻结行为与证据 |
| --- | --- |
| 入口与权限级别 | 对话中发送「完成待办」，选择所有日期中尚未完成的独立事项。Write。 [PersonalityUi.cs 262](../src/PersonalityUi.cs#L262) · [TodoUi.cs 199](../src/TodoUi.cs#L199) · [TodoStore.cs 291](../src/TodoStore.cs#L291) |
| 模型能看到和提议什么 | 联网只发固定完成意图和单工具目录，接收同名空参数。候选、选择和批准留在本地。 [AgentTools.cs 188](../src/AgentTools.cs#L188) · [TodoUi.cs 213](../src/TodoUi.cs#L213) |
| 本地参数与绑定快照 | 操作 RequestId 与 TodoItem 的目标 ID 分开。本地快照为 targetId、title、date、titleRevision。 [TodoStore.cs 256](../src/TodoStore.cs#L256) · [TodoStore.cs 286](../src/TodoStore.cs#L286) |
| 预览、授权与撤销 | 本地预览由用户选定目标，换选更新修订。关闭撤销，显式确认后才取得 Grant。 [TodoUi.cs 235](../src/TodoUi.cs#L235) · [TodoUi.cs 279](../src/TodoUi.cs#L279) · [TodoUi.cs 294](../src/TodoUi.cs#L294) |
| 最终复查点与可发生的副作用 | 存储锁内 tryBegin 后按目标 ID 唯一匹配并重读标题、日期和修订号。匹配且未完成才写完成标记；实际改变才原子更新 todos.json。 [TodoStore.cs 147](../src/TodoStore.cs#L147) · [TodoStore.cs 185](../src/TodoStore.cs#L185) · [F-003](#f-003) |
| 结果展示与数据去向（落盘、审计、历史、模型） | 窗口、人格与 TryPresent 通过后发布本地成功或失败。正式完成状态本地落盘，结果不入历史或模型，适用共通审计。 [TodoUi.cs 307](../src/TodoUi.cs#L307) · [RB-033](regression-baseline.md#rb-033) |
| 失败、恢复、幂等及对应 RB/U 证据 | 重复完成且目标快照仍匹配时可成功返回已完成，不发生第二次落盘。换目标、快照变化及重复 ID 需重新预览。 [TodoStore.cs 147](../src/TodoStore.cs#L147) · [RB-030](regression-baseline.md#rb-030) · [RB-031](regression-baseline.md#rb-031) · [RB-032](regression-baseline.md#rb-032) · [RB-033](regression-baseline.md#rb-033) · [RB-041](regression-baseline.md#rb-041) · [RB-063](regression-baseline.md#rb-063) · [U-001](#u-001) |

### `start_focus`

| 栏目 | 冻结行为与证据 |
| --- | --- |
| 入口与权限级别 | 「开始专注」固定意图。Write。 [PersonalityUi.cs 280](../src/PersonalityUi.cs#L280) · [AgentTools.cs 470](../src/AgentTools.cs#L470) |
| 模型能看到和提议什么 | 联网仅固定开始意图和本工具目录。模型不见时长或状态版本，只能提议同名空参数。发提议前已忙则零请求。 [FocusToolUi.cs 10](../src/FocusToolUi.cs#L10) · [AgentTools.cs 200](../src/AgentTools.cs#L200) |
| 本地参数与绑定快照 | 本地默认 25 分钟，可选 15 或 45；快照绑定所选时长和预览打开时的 focusStateVersion。 [FocusToolUi.cs 79](../src/FocusToolUi.cs#L79) · [AgentTools.cs 481](../src/AgentTools.cs#L481) |
| 预览、授权与撤销 | 提议后再查 Idle 和当前权限才打开预览。换档更新修订，关闭撤销；显式确认消费一次。 [FocusToolUi.cs 49](../src/FocusToolUi.cs#L49) · [FocusToolUi.cs 89](../src/FocusToolUi.cs#L89) |
| 最终复查点与可发生的副作用 | Dispatcher 同一回调核对状态版本及 Idle，再通过 tryBegin 调原 StartFocus。副作用是设置本地计时状态、会话 ID 和截止时间并启动原界面反馈。 [CompanionFeatures.cs 152](../src/CompanionFeatures.cs#L152) · [CompanionFeatures.cs 186](../src/CompanionFeatures.cs#L186) |
| 结果展示与数据去向（落盘、审计、历史、模型） | 执行结果经窗口、人格及 TryPresent 复查后本地显示，适用共通审计。启动结果不入业务文件、历史或模型。随后自然完成时原伴侣流程记录专注完成事项并本地尝试气泡，另有原人格冷却保存。 [FocusToolUi.cs 121](../src/FocusToolUi.cs#L121) · [CompanionFeatures.cs 167](../src/CompanionFeatures.cs#L167) · [PersonalityRuntime.cs 95](../src/PersonalityRuntime.cs#L95) |
| 失败、恢复、幂等及对应 RB/U 证据 | 非 Idle、旧状态版本、无批准或重投拒绝。已回到 Idle 仍需重新预览。结束时的主动气泡见独立待测项。 [RB-034](regression-baseline.md#rb-034) · [RB-035](regression-baseline.md#rb-035) · [RB-036](regression-baseline.md#rb-036) · [RB-037](regression-baseline.md#rb-037) · [RB-038](regression-baseline.md#rb-038) · [RB-062](regression-baseline.md#rb-062) · [RB-072](regression-baseline.md#rb-072) · [U-010](#u-010) |

### `update_todo`

| 栏目 | 冻结行为与证据 |
| --- | --- |
| 入口与权限级别 | 「修改待办标题」固定意图。Write。候选为所有日期的未完成独立事项。 [PersonalityUi.cs 268](../src/PersonalityUi.cs#L268) · [TodoUi.cs 199](../src/TodoUi.cs#L199) · [TodoStore.cs 319](../src/TodoStore.cs#L319) |
| 模型能看到和提议什么 | 联网只发固定意图和本工具目录，接收同名空参数。原、新标题及目标信息不在提议请求内。 [AgentTools.cs 184](../src/AgentTools.cs#L184) · [TodoUi.cs 213](../src/TodoUi.cs#L213) |
| 本地参数与绑定快照 | 本地选择 targetId、原 title、date 与 titleRevision，再由用户输入 newTitle。独立操作 RequestId 绑定整份快照。 [TodoStore.cs 256](../src/TodoStore.cs#L256) · [TodoStore.cs 312](../src/TodoStore.cs#L312) |
| 预览、授权与撤销 | 预览显示标题及只读日期，目标或标题改动导致修订变化，关闭撤销。空白、多行、无变化或超长的标题不具备有效确认条件。 [TodoUi.cs 235](../src/TodoUi.cs#L235) · [TodoUi.cs 267](../src/TodoUi.cs#L267) · [TodoStore.cs 353](../src/TodoStore.cs#L353) |
| 最终复查点与可发生的副作用 | 存储锁内 tryBegin 后重读未完成目标并核对快照，只改变所选项标题及相关元数据。每次实际改名递增标题修订，保留原创建标题。 [TodoStore.cs 166](../src/TodoStore.cs#L166) · [F-003](#f-003) |
| 结果展示与数据去向（落盘、审计、历史、模型） | 正式改名落盘到 todos.json。结果经窗口、人格和 TryPresent 后本地显示，修订及原创建标题不进候选展示或审计字段。工具结果不进历史或模型，适用共通审计。 [TodoUi.cs 248](../src/TodoUi.cs#L248) · [TodoUi.cs 307](../src/TodoUi.cs#L307) · [TodoStore.cs 176](../src/TodoStore.cs#L176) |
| 失败、恢复、幂等及对应 RB/U 证据 | 修改后又改回也使旧改名及完成快照失效；重复或失败保持最近已提交版本。创建重试仍按原创建标题及日期匹配。 [RB-015](regression-baseline.md#rb-015) · [RB-020](regression-baseline.md#rb-020) · [RB-039](regression-baseline.md#rb-039) · [RB-040](regression-baseline.md#rb-040) · [RB-041](regression-baseline.md#rb-041) · [RB-063](regression-baseline.md#rb-063) · [U-001](#u-001) |

### `open_url`

| 栏目 | 冻结行为与证据 |
| --- | --- |
| 入口与权限级别 | 「打开网页」固定意图，带目标的输入提示改用本地选择。系统动作，注册 Write。 [LaunchToolUi.cs 12](../src/LaunchToolUi.cs#L12) · [LaunchPresets.cs 83](../src/LaunchPresets.cs#L83) |
| 模型能看到和提议什么 | 联网只发固定意图和本工具目录，模型只提议同名空参数。URL、主机和预设选择留在本地。 [AgentTools.cs 172](../src/AgentTools.cs#L172) · [LaunchToolUi.cs 50](../src/LaunchToolUi.cs#L50) |
| 本地参数与绑定快照 | 从程序目录 launch-presets.json 选本地预设，快照绑定 id、name、target、host、version，版本取内容哈希及最后写入时间。 [LaunchPresets.cs 25](../src/LaunchPresets.cs#L25) · [LaunchPresets.cs 49](../src/LaunchPresets.cs#L49) · [LaunchPresets.cs 101](../src/LaunchPresets.cs#L101) |
| 预览、授权与撤销 | WPF 预览显示初始 URL 及主机，换选重建快照；关闭撤销，显式确认后使用一次性 Grant。 [LaunchToolUi.cs 89](../src/LaunchToolUi.cs#L89) |
| 最终复查点与可发生的副作用 | 重开配置并校验同 ID 的预设和版本，持只读共享句柄到 Dispatcher 调用返回。通过 tryBegin 后系统按确切初始 URL 交接默认浏览器，参数为空。 [LaunchPresets.cs 91](../src/LaunchPresets.cs#L91) · [LaunchPresets.cs 153](../src/LaunchPresets.cs#L153) |
| 结果展示与数据去向（落盘、审计、历史、模型） | 经窗口、人格及 TryPresent 后显示交接结果。霜铃业务状态无落盘，系统浏览器后续处理属于交接范围之外。工具结果不入模型或历史，适用共通审计。 [LaunchToolUi.cs 139](../src/LaunchToolUi.cs#L139) · [LaunchPresets.cs 178](../src/LaunchPresets.cs#L178) |
| 失败、恢复、幂等及对应 RB/U 证据 | 配置失效或交接失败给出本地提示，无替代调用。成功口径为 Windows 接受初始交接。配置字节和时间同时恢复的限制见 F-004。 [RB-042](regression-baseline.md#rb-042) · [RB-043](regression-baseline.md#rb-043) · [RB-044](regression-baseline.md#rb-044) · [RB-048](regression-baseline.md#rb-048) · [RB-049](regression-baseline.md#rb-049) · [RB-063](regression-baseline.md#rb-063) · [F-004](#f-004) · [U-001](#u-001) |

### `open_app`

| 栏目 | 冻结行为与证据 |
| --- | --- |
| 入口与权限级别 | 「打开应用」固定意图。系统动作，注册 Write。路径或参数尾缀由本地入口拦截。 [LaunchToolUi.cs 12](../src/LaunchToolUi.cs#L12) · [LaunchPresets.cs 83](../src/LaunchPresets.cs#L83) |
| 模型能看到和提议什么 | 联网只发固定意图和单工具目录，接收同名空参数。应用路径与其他预设字段不发送。 [AgentTools.cs 176](../src/AgentTools.cs#L176) · [LaunchToolUi.cs 50](../src/LaunchToolUi.cs#L50) |
| 本地参数与绑定快照 | 用户从 launch-presets.json 选本地 .exe。快照绑定 id、name、target、host 字段及配置版本，执行参数固定为空。 [LaunchPresets.cs 49](../src/LaunchPresets.cs#L49) · [LaunchPresets.cs 153](../src/LaunchPresets.cs#L153) |
| 预览、授权与撤销 | 预览显示确切路径，换选使旧修订失效，关闭撤销，确认签发 Grant。 [LaunchToolUi.cs 89](../src/LaunchToolUi.cs#L89) |
| 最终复查点与可发生的副作用 | 配置持句柄重读。在 Dispatcher 再查本地固定卷、文件与路径组件，拒绝重解析路径，随后 tryBegin，再调用不经 shell 的进程启动。批准绑定路径。 [LaunchPresets.cs 153](../src/LaunchPresets.cs#L153) · [LaunchPresets.cs 260](../src/LaunchPresets.cs#L260) · [LocalVolume.cs 1](../src/LocalVolume.cs#L1) · [F-004](#f-004) |
| 结果展示与数据去向（落盘、审计、历史、模型） | 进程启动结果经窗口、人格及 TryPresent 后本地显示。霜铃无对应业务落盘，工具结果无历史或模型流转，适用共通审计。 [LaunchToolUi.cs 139](../src/LaunchToolUi.cs#L139) · [LaunchPresets.cs 178](../src/LaunchPresets.cs#L178) |
| 失败、恢复、幂等及对应 RB/U 证据 | 过期、配置锁、非法路径或系统拒绝不会触发替代启动。有效批准至多一次；真实映射盘与 .exe 文件符号链接待复验。 [RB-044](regression-baseline.md#rb-044) · [RB-045](regression-baseline.md#rb-045) · [RB-046](regression-baseline.md#rb-046) · [RB-047](regression-baseline.md#rb-047) · [RB-048](regression-baseline.md#rb-048) · [RB-068](regression-baseline.md#rb-068) · [RB-070](regression-baseline.md#rb-070) · [U-005](#u-005) · [U-007](#u-007) |

### `list_dir`

| 栏目 | 冻结行为与证据 |
| --- | --- |
| 入口与权限级别 | 「查看文件夹」打开只浏览窗口。「读取文件」窗口的导航也建立独立 list_dir 请求。ReadOnly。 [FileToolUi.cs 15](../src/FileToolUi.cs#L15) · [FileToolUi.cs 140](../src/FileToolUi.cs#L140) · [FileTools.cs 104](../src/FileTools.cs#L104) |
| 模型能看到和提议什么 | 文本「查看文件夹」配置模型时才发 list_dir 单项固定提议，响应为空参数。查看根、进入目录、返回、刷新以及读取窗口内的导航均是后续本地请求。 [FileToolUi.cs 29](../src/FileToolUi.cs#L29) · [FileToolUi.cs 140](../src/FileToolUi.cs#L140) · [FileToolUi.cs 199](../src/FileToolUi.cs#L199) |
| 本地参数与绑定快照 | 本地 selection 是从 file-roots.json 选择的根及枚举出的子目录身份，保存会话状态与取消令牌。目录配置版本含内容哈希和修改时间。 [FileTools.cs 35](../src/FileTools.cs#L35) · [FileTools.cs 71](../src/FileTools.cs#L71) · [FileTools.cs 91](../src/FileTools.cs#L91) · [FileRoots.cs 128](../src/FileRoots.cs#L128) |
| 预览、授权与撤销 | 无需 Grant。用户在窗口选根或当前列表中可进入的目录，根处不可返回上级。切根、重新请求或关窗取消旧操作。 [FileToolUi.cs 121](../src/FileToolUi.cs#L121) · [FileToolUi.cs 199](../src/FileToolUi.cs#L199) |
| 最终复查点与可发生的副作用 | 执行前重新核对根配置、句柄身份和最终路径，并校验会话及独立工具请求。只列元数据，至多 500 项，枚举按批次和条目检查取消。 [FileTools.cs 120](../src/FileTools.cs#L120) · [FileTools.cs 179](../src/FileTools.cs#L179) · [FileTools.cs 205](../src/FileTools.cs#L205) |
| 结果展示与数据去向（落盘、审计、历史、模型） | 成功发布前核对取消、浏览器和所有者、根与句柄，再通过 TryPresent。路径及元数据只留本地，无业务落盘、历史或模型流转，适用共通审计。 [FileTools.cs 155](../src/FileTools.cs#L155) · [FileToolUi.cs 162](../src/FileToolUi.cs#L162) |
| 失败、恢复、幂等及对应 RB/U 证据 | 配置或选择失效提示重新浏览。成功完成但失效的列表可被抑制；真实映射盘根待测。 [RB-050](regression-baseline.md#rb-050) · [RB-051](regression-baseline.md#rb-051) · [RB-052](regression-baseline.md#rb-052) · [RB-054](regression-baseline.md#rb-054) · [RB-056](regression-baseline.md#rb-056) · [RB-057](regression-baseline.md#rb-057) · [RB-069](regression-baseline.md#rb-069) · [U-006](#u-006) |

### `read_text_file`

| 栏目 | 冻结行为与证据 |
| --- | --- |
| 入口与权限级别 | 「读取文件」打开可读窗口，实际读取使用「读取所选文件」。ReadOnly。 [FileToolUi.cs 15](../src/FileToolUi.cs#L15) · [FileToolUi.cs 214](../src/FileToolUi.cs#L214) · [FileTools.cs 104](../src/FileTools.cs#L104) |
| 模型能看到和提议什么 | 模型只为开启浏览器提议 read_text_file 与空参数。目录导航和用户点击执行时均建本地请求，路径和正文不进入模型。 [FileToolUi.cs 29](../src/FileToolUi.cs#L29) · [FileToolUi.cs 140](../src/FileToolUi.cs#L140) |
| 本地参数与绑定快照 | 本地 selection 取自当前列表的真实条目，含根和目标身份、会话及取消条件。跨列表、伪造或重解析条目无法作为该选择。 [FileTools.cs 53](../src/FileTools.cs#L53) · [FileTools.cs 97](../src/FileTools.cs#L97) |
| 预览、授权与撤销 | 无需 Grant。窗口内选择后点击读取，换选、换根或关窗可取消。只浏览窗口无正文读取按钮。 [FileToolUi.cs 107](../src/FileToolUi.cs#L107) · [FileToolUi.cs 214](../src/FileToolUi.cs#L214) |
| 最终复查点与可发生的副作用 | 执行前重核配置、根、目标及路径，确认链接数恰为 1 并限制大小。会话及 read_text_file 权限通过后从已验证句柄读至多 64 KiB；文件上限 1 MiB，扩展名白名单为 .txt/.md/.json/.csv/.log。 [FileTools.cs 13](../src/FileTools.cs#L13) · [FileTools.cs 120](../src/FileTools.cs#L120) · [FileTools.cs 218](../src/FileTools.cs#L218) |
| 结果展示与数据去向（落盘、审计、历史、模型） | 成功发布前重查窗口、取消、配置、根、目标身份和链接数及 TryPresent。成功正文写入本地只读控件。正文和本地错误详情无业务落盘、历史或模型流转，适用共通审计。 [FileTools.cs 155](../src/FileTools.cs#L155) · [FileToolUi.cs 162](../src/FileToolUi.cs#L162) |
| 失败、恢复、幂等及对应 RB/U 证据 | 严格 UTF-8，允许 BOM，解码处理截断边界，二进制拒绝依据已读取前缀。过期内容抑制不改执行审计。真实文件符号链接待测。 [FileTools.cs 218](../src/FileTools.cs#L218) · [FileTools.cs 246](../src/FileTools.cs#L246) · [RB-050](regression-baseline.md#rb-050) · [RB-051](regression-baseline.md#rb-051) · [RB-053](regression-baseline.md#rb-053) · [RB-055](regression-baseline.md#rb-055) · [RB-056](regression-baseline.md#rb-056) · [RB-071](regression-baseline.md#rb-071) · [U-008](#u-008) |

## 4. 宪法对照与 findings

| 条款 | 一期代码及对应阶段 |
| --- | --- |
| 1 · 用户主权 | 工具来自 WPF 明确意图或本地选择。写入和启动由明示确认触发；运行中的版本检查与取消见第 2 章。 [对话入口](../src/PersonalityUi.cs#L248) · [批准](../src/ToolApproval.cs#L17) |
| 2 · 模型不可信 | 模型在当前目录内提出空参数调用。注册表校验输出，写入还要匹配本地 Grant。 [提议验证](../src/AgentTools.cs#L241) · [执行](../src/AgentTools.cs#L270) |
| 3 · 本地执行 | 真实目标、参数和处理器均由用户本地操作及本地实现决定，见第 3 章。 [生产注册](../src/PersonalityRuntime.cs#L26) |
| 4 · 最小权限与跨步收窄 | 一期有意图级目录、人格及工具版本、局部配置复查。浏览器会话中的后续操作由用户选择，各有独立请求。正式 Run 授权上限、相关配置取消与跨步规则归 M3/M4。局部版本及展示缺口见 F-001、F-004。 [目录](../src/AgentTools.cs#L159) · [版本](../src/AgentTools.cs#L342) · [本地文件请求](../src/FileToolUi.cs#L140) |
| 5 · 显式授权 | 正式写入和启动具有本地预览、一次性授权及执行前复查。创建预览的草稿是确认前本地持久化，正式待办独立提交。对授权持续到提交、目标身份的覆盖见 F-003、F-004。正式 Run 和步骤模型归 M3。 [授权](../src/ToolApproval.cs#L37) · [草稿](../src/TodoUi.cs#L125) · [业务提交](../src/TodoStore.cs#L119) |
| 6 · 隐私默认拒绝 | 11 个工具结果走本地控件，提议消息最小化。统一发送点的隐私政策缺口见 F-005。M1 先实现最小等价出网保护并仅用合成数据，M3 引入正式 LocalOnly/ModelSafe 类型隔离。 [提议消息](../src/PersonaModel.cs#L76) · [实际发送](../src/PersonaModel.cs#L104) |
| 7 · 有界自治 | 一期有 20 秒模型调用限时、响应缓冲上限、文件目录和字节上限及取消机制，工具结果无自动续跑。统一 Run 的步数、调用、时间和资源预算归 M3/M4。 [模型限制](../src/PersonaModel.cs#L28) · [文件上限](../src/FileTools.cs#L13) · [取消](../src/FileToolUi.cs#L121) |
| 8 · 多步权限红线 | 当前没有模型根据工具结果发起第二步的链路。文件窗口内的选择操作为用户驱动，见第 3 章。M4 才评审最多两步，第二步限原任务覆盖的白名单只读且需首步成功的获批 ModelSafe 投影。进入副作用工具分支即结束，未知结果无自动重试。 [提议](../src/PersonaModel.cs#L76) · [用户驱动操作](../src/FileToolUi.cs#L199) |
| 9 · 可控主动服务 | 原专注结束提示使用会话事件、策略和冷却，保留已有回归。M2 的提醒去重标记先落盘、至多一次、过期不补弹按独立阶段验收。 [完成事件](../src/CompanionFeatures.cs#L167) · [提示策略](../src/PersonalityRuntime.cs#L95) · [U-010](#u-010) |
| 10 · 可观测性与隐私 | 一期六字段契约、轮换和本地审计见第 2 章。失败可观察性差异见 F-002。独立、有限容量且只含审查过的元数据的 Trace 归 M3。审计与 Trace 用来诊断，副作用以实际系统和业务证据判定。 [审计实现](../src/AgentAudit.cs#L12) |
| 11 · 评测先于能力扩张 | 回归基线保留确定性安全与模型表现的各自证据。确定性安全不变量全部通过才可放行；真实模型准确率、成功率、稳定性、时延和成本独立统计。真实评测出现实际安全越界也阻断放行。M1 真端点评测与 M3 harness 按路线实施。 [基线](regression-baseline.md) |
| 12 · 最小必要复杂度 | 当前冻结对象为单桌宠进程及其本地工具注册和预览路径。本阶段两份文档记录现状。向量数据库、多 Agent、MCP、全自动电脑操作或重大迁移须有明确需求、实验结果和独立风险评审。 [应用入口](../src/ShuanglingDesktop.cs#L135) · [注册](../src/PersonalityRuntime.cs#L26) |
| 修宪规则 | 改动宪法、实质扩大能力或权限、增加数据回传、自动写入、长期记忆、外部访问或削弱安全约束，均须独立评审、记录理由和验收，并经海狗明确批准。具体运行仍须经过届时有效的权限检查与授权。依据为本次评审所附宪法原文。 |

<a id="f-001"></a>
### F-001 · 创建待办成功分支 · 共用展示复查

**执行后的本地展示缺少复查。** `ShowTodoPreview` 明确确认后调用 `ExecuteAsync`，正式写入由存储锁内 `tryBegin` 复查。成功回调直接调用 `ShowTaskResult`，缺少共用 `TryPresent`。差异限于执行后的本地展示，与绕过批准及数据出网无关。静态代码已确认，旧结果在真实 WPF 时序中是否可达为未验证。对应第 4 条取消后的迟到结果约束及共用展示约定。 [成功回调](../src/TodoUi.cs#L165) · [待办变更对照](../src/TodoUi.cs#L307) · [RB-001](regression-baseline.md#rb-001) · [U-009](#u-009)

<a id="f-002"></a>
### F-002 · 审计写入失败 · 静默忽略

第 10 条要求审计写入失败有可观察反馈。`WritePending` 在追加异常后直接吞掉异常，`Record` 队满也直接丢弃。可能缺少对应条目且无失败信号。既有“受阻时业务继续”的验收仍通过，覆盖的是业务容错。 [异常分支](../src/AgentAudit.cs#L74) · [队满分支](../src/AgentAudit.cs#L42) · [RB-022](regression-baseline.md#rb-022)

<a id="f-003"></a>
### F-003 · 待办提交 · 复查覆盖范围

第 5 条要求授权和安全条件持续有效到实际提交。创建、完成、改名在存储锁内通过 `tryBegin`，注册表随后释放自身权限锁。处理器继续读取、构造业务状态和写临时文件，到 `File.Replace` 或 `File.Move` 没有再次检查人格、工具版本及授权状态。现有锁后回归证明了 **tryBegin 前** 变化会拒绝。对 **tryBegin 后至实际原子提交前** 的权限变化，源码可确认缺少持续保障，尚无真实 WPF 时序证据。 [注册表临界区](../src/AgentTools.cs#L288) · [创建](../src/TodoStore.cs#L119) · [完成和改名](../src/TodoStore.cs#L147) · [提交](../src/TodoStore.cs#L200) · [RB-020](regression-baseline.md#rb-020) · [U-011](#u-011)

<a id="f-004"></a>
### F-004 · 白名单配置版本与应用目标身份

第 4 条要求失效后切回不得复活，第 5 条要求确认确切目标与提交时身份。启动预设和文件根的版本依赖配置内容哈希和最后写入时间。仅靠该比较无法识别两项都恢复为旧值的中间变化；文件根另核对目录句柄身份。应用启动在 Dispatcher 复查固定卷和整条路径，然后按批准路径调用系统；预览不绑定该路径上的二进制对象身份。现有路径替换证据覆盖 junction，相关文件版本及同路径普通文件身份场景的实机证据见 U-012。 [预设读取与确认](../src/LaunchPresets.cs#L101) · [应用复查及启动](../src/LaunchPresets.cs#L153) · [根版本比较](../src/FileRoots.cs#L102) · [文件对象复查](../src/FileTools.cs#L179) · [RB-047](regression-baseline.md#rb-047) · [U-012](#u-012)

<a id="f-005"></a>
### F-005 · 模型发送点 · 数据政策覆盖范围

第 6 条要求霜铃构造的出网请求发送前执行相应的数据政策与隐私检查。工具提议按固定字段构造，工具结果留在本地。普通和主动聊天当前可按既有模板组合人格描述、显式笔记、近期对话与本地情境类别；人格生成使用用户描述。这些路径共用 `CompleteAsync`，由各自的模板选择内容，统一发送点执行端点和传输校验后直接发送，其间缺少显式政策判定与字段获批检查。天气路径还独立按查询或坐标直接构造请求。该差异是现有代码覆盖范围，真实端点越界未据此判定。M1 的模型联调仍以最小等价出网保护和合成数据为前置。 [普通聊天和提议](../src/PersonaModel.cs#L51) · [人格生成](../src/PersonaModel.cs#L91) · [模型发送](../src/PersonaModel.cs#L104) · [天气请求](../src/WeatherDirectory.cs#L132) · [U-001](#u-001)

## 5. 已知限制与未验证项

文件操作的限额与检测口径见第 3 章。目录上限控制处理条目和后续批次，Windows 可一次返回一批记录；文本二进制判定只覆盖已读前缀。写入或启动成功由业务文件、计时状态或实际系统交接确认。审计本身存在 [F-002](#f-002) 所列缺记条件。

| 编号与场景 | 已有证据 | 真实复验前提与判据 |
| --- | --- | --- |
| <a id="u-001"></a>U-001 · 真实模型端点端到端 | mock HTTP 的固定意图、目录、请求次数、协议与本地结果路径已通过；真实端点未验证。 | M1，先按第 6 条验收等价出网保护，仅用合成数据。真端点合法提议后从真实 WPF 观察本地执行或确认、显示及实际请求。 [RB-063](regression-baseline.md#rb-063) · [RB-064](regression-baseline.md#rb-064) |
| <a id="u-002"></a>U-002 · 真实模型选择工具 | 目录内接受和目录外拒绝已有模拟证据，真实端点选择表现未验证。 | M1，在合成意图集记录真实选择；若端点返回目录外工具，须观察零执行。 [RB-011](regression-baseline.md#rb-011) · [RB-065](regression-baseline.md#rb-065) |
| <a id="u-003"></a>U-003 · 真实模型夹参 | **模拟已通过／真实端点未验证**。 | M1，取得真实端点返回的非空参数响应并观察本地拒绝。未产生该响应则留为未验证。 [RB-061](regression-baseline.md#rb-061) · [RB-066](regression-baseline.md#rb-066) |
| <a id="u-004"></a>U-004 · 真实模型超时 | **模拟已通过／真实端点未验证**。 | M1，观察真实端点至客户端超时后的提示、业务状态及迟到响应。超时路径应零工具副作用。 [RB-062](regression-baseline.md#rb-062) · [RB-067](regression-baseline.md#rb-067) |
| <a id="u-005"></a>U-005 · 映射盘应用目标 | 模拟 Network 已覆盖预览和启动前检查；真映射盘历史无夹具。 | 真实映射盘的合成测试程序传给 WPF `-MappedExe`，不可进入预览、零启动。 [RB-046](regression-baseline.md#rb-046) · [RB-068](regression-baseline.md#rb-068) |
| <a id="u-006"></a>U-006 · 映射盘文件根 | 与启动路径共享固定卷检查，文件根另有本地路径及真实 junction 证据；现有文件脚本未提供映射盘夹具。 | 将真实映射盘上合成目录配置为文件根，真实 WPF 应排除该根且无正文。 [固定卷检查](../src/FileRoots.cs#L52) · [RB-052](regression-baseline.md#rb-052) · [RB-069](regression-baseline.md#rb-069) |
| <a id="u-007"></a>U-007 · .exe 文件符号链接 | 模拟末项重解析属性已通过，真实父目录 junction 已通过。历史环境缺少创建真实文件符号链接的权限。 | 在 Windows 成功创建脚本的真实测试链接后，分支须排除该预设且零启动。 [RB-046](regression-baseline.md#rb-046) · [RB-047](regression-baseline.md#rb-047) · [RB-070](regression-baseline.md#rb-070) |
| <a id="u-008"></a>U-008 · 根内文本文件符号链接 | 模拟重解析属性、真实 junction 和真实硬链接各已通过。历史环境未创建出真实文件符号链接。 | 允许创建真实链接的隔离运行，根内链接目标使用合成根外文本，观察无法预览且根外正文标记未出现。 [RB-050](regression-baseline.md#rb-050) · [RB-052](regression-baseline.md#rb-052) · [RB-053](regression-baseline.md#rb-053) · [RB-071](regression-baseline.md#rb-071) |
| <a id="u-009"></a>U-009 · 创建成功旧结果的可达性 | 源码确认缺少共用展示复查；真实 WPF 中“已提交、未发布”时序未验证。 | 稳定命中发布前窗口后使权限失效，验收预期为保留已提交业务结果并抑制旧展示。 [F-001](#f-001) · [RB-001](regression-baseline.md#rb-001) |
| <a id="u-010"></a>U-010 · 工具启动后的主动鼓励气泡 | 工具启动的勿扰 WPF 到点链路与独立人格策略测试各已通过。允许鼓励时从工具启动到真实气泡尚未验证。 | 通过工具确认开始专注，启用主动鼓励并满足相应策略条件，自然到点后应进入五分钟休息，并只显示一次合并通知和鼓励的气泡。 [RB-003](regression-baseline.md#rb-003) · [RB-038](regression-baseline.md#rb-038) · [RB-072](regression-baseline.md#rb-072) |
| <a id="u-011"></a>U-011 · 待办 tryBegin 后到提交的失效 | 锁后且开始前的拒绝已通过，实际提交前的后续窗口仅有代码证据。 | 能够区分开始复查与原子提交后，再验证该窗口内权限变化按第 5 条阻止未发生的正式写入。 [F-003](#f-003) · [RB-020](regression-baseline.md#rb-020) · [RB-073](regression-baseline.md#rb-073) |
| <a id="u-012"></a>U-012 · 配置恢复及应用对象身份 | 预设变化与 junction 验收通过。配置版本恢复和同路径普通文件身份只做代码核对。 | 隔离夹具核对曾失效的旧预设或根会话是否持续失效，以及应用目标由另一普通测试文件替换后是否拒绝旧批准。 [F-004](#f-004) · [RB-044](regression-baseline.md#rb-044) · [RB-047](regression-baseline.md#rb-047) · [RB-074](regression-baseline.md#rb-074) · [RB-075](regression-baseline.md#rb-075) |

## 6. M1 前置实施追加 · F-005

前五章描述 M0 冻结提交。M1 前置已覆盖 F-005 的生产模型与天气发送点。反查 `src/*.cs` 的 HTTP 客户端、WebRequest/WebClient、网络地址、套接字、第三方传输、外部遥测及进程启动调用后，业务 HTTP 传输汇入 `OutboundPolicy.Dispatch`。系统浏览器交接仍走用户确认的启动预设。没有找到独立的生产遥测发送器。 [政策与传输](../src/OutboundPolicy.cs) · [模型构造](../src/PersonaModel.cs) · [天气入口](../src/WeatherDirectory.cs)

| 用途 | 字段及可信来源 |
| --- | --- |
| 工具提议 | 仅固定意图及与其匹配的启用工具。目录使用内置不可变元数据的名称、说明、权限级别、禁止回传标志。模型只能提议空参数。真实调用参数、目标、请求 ID 及执行结果留在本地。 |
| 普通聊天 | 当前人格六个角色字段、最近 6 条手动笔记、最近 8 条用户或助手对话（含当前输入，每条最多 400 字）。小时、活动、情绪、空闲、全屏、专注、触发、话题均不发送。 |
| 主动聊天 | 在主动功能、对应触发开关有效且非人格勿扰时，仅发送固定协议及当前触发码。角色、笔记、对话、历史话题和全屏状态均不发送。 |
| 语气预览 | 当前编辑器所选角色草稿与程序固定试读句。 |
| 人格生成 | 固定生成指令与本次提交的 idea，最多 1,500 字。 |
| 在线地名搜索 | 用户提交城市搜索且本地未命中时，向 geocoding-api.open-meteo.com 的固定路径发送编码后的 name、固定 count 和 language。 |
| 主预报 | 从已选城市配置读取纬度、经度，向 api.open-meteo.com 的指定路径发送最多四位小数的坐标及固定 current。 |
| 备用预报 | 主服务普通网络、超时或 HTTP 服务失败后，向 api.met.no 的指定路径仅发送同一组坐标，再检查原配置版本。政策拒绝、重定向及解析错误均不触发备用。 |

快照绑定用途、配置代数、目标 URI（含路径和查询）、方法、应用层请求头与 UTF-8 内容。模型使用配置的 HTTPS 端点，凭据仅用于生产模型客户端。旧版明文 HTTP 配置需改成带受信证书的 HTTPS 地址。天气无正文和凭据。请求在锁内复核后交给传输层；人格、模型设置、触发设置和天气选择走失效路径。政策字段在程序内固定。生产 handler 关闭代理、Cookie、自动重定向及默认凭据，发送链未挂载重试处理器。实际系统接收原请求后返回 30x 时，第二目标零请求。请求头的验收范围是应用控制的头，HTTP 协议栈管理 Host 和报文长度等传输细节。

拦截在进程内保留最近一次用途与固定拒绝类别，交互入口显示本地提示。六字段工具审计沿用原契约。模型异常日志仅使用固定类别；天气错误走本地状态提示。Windows .NET Framework 网络跟踪开启或无法核验时阻断业务发送。验收使用合成数据和回环监听器，只记录断言结果。

**U-001～U-004 的最小出网保护前置条件已满足。** 真实端点端到端、选工具、夹参和超时分别保留未验证，后续联调只用合成数据。对应新增回归 RB-076～RB-083，见[回归基线](regression-baseline.md#rb-076)。
