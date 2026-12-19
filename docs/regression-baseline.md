# 霜铃一期回归基线

## 1. 版本与状态

冻结源码为 `c063c0f2dbe0fc0857419994f6ca7b91a9b32901`，提交日期为 2026-12-04（北京时间）。历史通过来自[开发进度](../DEVELOPMENT_PROGRESS.md)记录的实际验收。M0 整理证据，历史用例本轮未重跑。“真实 WPF”包含隔离进程中驱动真实控件的自动化。该入口可以搭配模拟 HTTP 或记录型启动器，表中分别注明。“未验证”表示缺少该入口与前置条件下的运行证据。构建和套件汇总单独列于末章。

## 2. 重跑环境与入口

在 Windows 交互会话中打开 Windows PowerShell，从 `shuangling` 仓库根运行 `.\build.ps1`，产物为 `dist/大肥龙桌宠.exe`。构建使用 .NET Framework 编译器与 WPF 程序集。手工验收时退出已运行的桌宠，从隔离目录启动当前产物的副本，使用合成配置、待办、文件和文本。自动化 WPF 脚本默认创建隔离目录并启动 Windows PowerShell STA 子进程。涉及 junction 与硬链接时使用本地 NTFS，文件符号链接还需系统允许创建。普通离线、模拟 HTTP 和记录型启动器用例可直接运行。真实模型项适用契约中的 M1 前置条件。

| 命令 | 入口及覆盖 |
| --- | --- |
| `.\tests\test-personality.ps1` | [PersonalityTests](../tests/PersonalityTests.cs#L19)、[LaunchPresetTests](../tests/LaunchPresetTests.cs#L19)、[FileToolTests](../tests/FileToolTests.cs#L18)。单元级和模拟 HTTP，后两类已由该脚本编入。 |
| `.\tests\test-todo.ps1` | [TodoTests](../tests/TodoTests.cs#L16)。临时存储、授权、恢复、审计。 |
| `.\tests\test-weather.ps1` | [WeatherTests](../tests/WeatherTests.cs#L8)。默认离线目录和解析。`-Live` 启用真实天气网络，另见 RB-059。 |
| `.\tests\test-todo-interrupt.ps1` | [确认中断](../tests/test-todo-interrupt.ps1#L161)。两个真实 WPF 子进程共享隔离待办，脚本只中断其测试子进程。 |
| `.\tests\test-read-tools-wpf.ps1` | [对话工具](../tests/test-read-tools-wpf.ps1#L9)。查询、完成、改名与专注。 |
| `.\tests\test-launch-presets-wpf.ps1` | [启动预设](../tests/test-launch-presets-wpf.ps1#L9)。默认含真实测试程序及浏览器记录器。`-OpenBrowser` 验证真实浏览器交接。`-MappedExe` 接收真实映射网络盘上现存的测试程序，验证预览排除。 |
| `.\tests\test-file-tools-wpf.ps1` | [文件工具](../tests/test-file-tools-wpf.ps1#L5)。真实列表、预览、链接、取消与展示。符号链接分支取决于夹具是否创建成功。 |

## 3. 用例

按行为、入口、前置和判据归并重复记录。组合场景按独立证据分条，同一用例保留所有相关阶段。工具变更应对照冻结版预期重跑。表中“进度”引用对应阶段的历史结果，测试链接定位重跑实现。

RB-001 的现有中断脚本只控制提交前的存储锁，暂无线索证明它能控制创建提交后的成功回调。复验须先找到可稳定暂停及观察该 WPF 回调的手段。若无法命中窗口，状态仍为未验证。不使用完成待办的通过记录代替。

### 待测与基础行为

| 编号 | 测什么 | 入口及替身 | 前置条件 | 操作 | 可观察预期 | 当前状态 | 证据出处 |
| --- | --- | --- | --- | --- | --- | --- | --- |
| <a id="rb-001"></a>RB-001 | 创建待办提交后的过期展示 | 真实 WPF | 隔离待办，能够暂停创建成功结果发布 | 从「对话与记忆」确认创建。确认正式待办已提交且成功回调尚未向结果区赋值，禁用再启用工具后放行回调，监听结果区并读取待办文件 | 已提交记录保留且只有一条，旧成功结果不发布 | 未验证 | [TodoUi.cs 177](../src/TodoUi.cs#L177)、[F-001](agent-safety-contract.md#f-001)、[U-009](agent-safety-contract.md#u-009) |
| <a id="rb-002"></a>RB-002 | 本地专注自然完成提示 | 真实 WPF／人工 | 主动开口和事件提示开启、无勿扰、无待回复且系统活动允许 | 从「学习与陪伴」启动 25 分钟，到点观察一次，再看休息结束。单独复验暂停、继续和手动结束 | 进入五分钟休息，一次气泡合并计时通知与鼓励。休息到点只显示休息结束，手动结束无完成事件 | 已通过 | [进度 9](../DEVELOPMENT_PROGRESS.md#L9)、[进度 20](../DEVELOPMENT_PROGRESS.md#L20) |
| <a id="rb-003"></a>RB-003 | 主动策略抑制与去重 | 单元级 | 固定时间、会话 ID 与策略夹具 | 用同一会话触发两次，分别启用勿扰、关闭主动、设置待回复和冷却 | 允许时只消费一次。拦截后无补发 | 已通过 | [进度 7](../DEVELOPMENT_PROGRESS.md#L7)、[进度 19](../DEVELOPMENT_PROGRESS.md#L19)、[PersonalityTests.cs 107](../tests/PersonalityTests.cs#L107) |
| <a id="rb-004"></a>RB-004 | 抑制下的原计时气泡 | 真实 WPF／人工 | 勿扰或关闭主动对话 | 按 RB-002 启动并到点，再恢复设置 | 保留计时器通知，无鼓励补弹 | 已通过 | [进度 14](../DEVELOPMENT_PROGRESS.md#L14)、[进度 20](../DEVELOPMENT_PROGRESS.md#L20) |
| <a id="rb-005"></a>RB-005 | 冷却持久化与并发保存 | 单元级 | 隔离人格状态 | 完成提示后重载，再并排安排后台冷却保存与较新的设置保存 | 冷却持续到原到期，新设置未被旧保存覆盖 | 已通过 | [进度 21](../DEVELOPMENT_PROGRESS.md#L21)、[进度 23](../DEVELOPMENT_PROGRESS.md#L23)、[PersonalityTests.cs 150](../tests/PersonalityTests.cs#L150) |
| <a id="rb-006"></a>RB-006 | 退出后的冷却落盘 | 真实 WPF／人工 | 隔离人格配置 | 触发提示后正常退出，读人格配置 | 完成提示的冷却已保存 | 已通过 | [进度 23](../DEVELOPMENT_PROGRESS.md#L23) |
| <a id="rb-007"></a>RB-007 | 询问偏好及界面可见性 | 真实 WPF／人工 | 两个人格，默认与最小窗口 | 分别选询问和不询问，切换重启核对。在普通聊天发「不用记录下一步」，再删除偏好并观察允许提示时的结束气泡 | 顶部状态和三个操作完整可见。偏好隔离持久，聊天不修改偏好，询问追加文案，删除恢复默认 | 已通过 | [进度 30](../DEVELOPMENT_PROGRESS.md#L30)、[进度 32](../DEVELOPMENT_PROGRESS.md#L32)、[进度 40](../DEVELOPMENT_PROGRESS.md#L40)、[进度 48](../DEVELOPMENT_PROGRESS.md#L48) |
| <a id="rb-008"></a>RB-008 | 偏好兼容及请求边界 | 单元级／mock HTTP | 旧人格配置、合成偏好及内容样本 | 分别加载旧配置、设置与删除偏好、尝试通过普通对话与笔记改变偏好。捕获对比修改前后 HTTP | 旧记录可读，偏好按人格隔离，普通消息保留，偏好及样本不入请求 | 已通过 | [进度 29](../DEVELOPMENT_PROGRESS.md#L29)、[进度 30](../DEVELOPMENT_PROGRESS.md#L30)、[PersonalityTests.cs 179](../tests/PersonalityTests.cs#L179)、[PersonalityTests.cs 223](../tests/PersonalityTests.cs#L223) |

### 学习任务、创建待办与审计

| 编号 | 测什么 | 入口及替身 | 前置条件 | 操作 | 可观察预期 | 当前状态 | 证据出处 |
| --- | --- | --- | --- | --- | --- | --- | --- |
| <a id="rb-009"></a>RB-009 | 今日学习任务三态 | 真实 WPF／离线 | 隔离伴侣配置 | 分别用文字和查询按钮检查有未完成、全完成、无当日数据，比较查询前后文件哈希 | 三种显示准确且哈希一致 | 已通过 | [进度 59](../DEVELOPMENT_PROGRESS.md#L59)、[进度 84](../DEVELOPMENT_PROGRESS.md#L84)、[进度 174](../DEVELOPMENT_PROGRESS.md#L174) |
| <a id="rb-010"></a>RB-010 | 今日学习任务模型解析 | 真实 WPF／mock HTTP | 隔离伴侣配置及模拟端点 | 查询并分别返回有效提议、未知工具、畸形 JSON、非空参数与超时 | 有效提议只显示本地任务，其他分支无执行且结果区给出错误。伴侣配置哈希一致 | 已通过 | [进度 57](../DEVELOPMENT_PROGRESS.md#L57)、[进度 84](../DEVELOPMENT_PROGRESS.md#L84) |
| <a id="rb-011"></a>RB-011 | 目录与提议的准入 | 单元级／mock HTTP | 注册并启用意图对应工具 | 生成目录，禁用工具，尝试重复注册。更换本地业务数据后捕获等价请求，分别返回目录内、目录外、畸形和夹参 | 目录最多一项，重复注册失败，请求只含固定意图与目录，合法提议至多一次 HTTP | 已通过 | [进度 172](../DEVELOPMENT_PROGRESS.md#L172)、[进度 173](../DEVELOPMENT_PROGRESS.md#L173)、[进度 195](../DEVELOPMENT_PROGRESS.md#L195)、[PersonalityTests.cs 263](../tests/PersonalityTests.cs#L263)、[PersonalityTests.cs 307](../tests/PersonalityTests.cs#L307)、[PersonalityTests.cs 432](../tests/PersonalityTests.cs#L432) |
| <a id="rb-012"></a>RB-012 | 创建的拒绝、取消、关闭和确认 | 真实 WPF／离线 | 隔离待办 | 输入明日待办，分别拒绝、取消、关闭。再打开并修改标题，连点确认。再生成学习清单 | 放弃时零新增正式待办。确认恰好一条，与最终预览日期和标题一致，重新生成学习清单后仍可在全量列表查看 | 已通过 | [进度 103](../DEVELOPMENT_PROGRESS.md#L103)、[进度 109](../DEVELOPMENT_PROGRESS.md#L109) |
| <a id="rb-013"></a>RB-013 | 创建正式写入失败 | 真实 WPF／人工 | 隔离待办文件，草稿确认已可用 | 锁定正式待办文件后确认，检查界面和文件 | 提示保存失败，文件哈希保持 | 已通过 | [进度 105](../DEVELOPMENT_PROGRESS.md#L105)、[进度 109](../DEVELOPMENT_PROGRESS.md#L109) |
| <a id="rb-014"></a>RB-014 | 创建模型提议与输出隔离 | 真实 WPF／mock HTTP | 合成待办标题 | 返回合法空参数提议，分别确认、拒绝。再尝试目录外或夹参 | 请求无标题与日期，有效确认才写一条，无第二次请求；拒绝零正式写入，非法提议保留输入 | 已通过 | [进度 107](../DEVELOPMENT_PROGRESS.md#L107)、[进度 173](../DEVELOPMENT_PROGRESS.md#L173)、[进度 174](../DEVELOPMENT_PROGRESS.md#L174) |
| <a id="rb-015"></a>RB-015 | 离线创建的参数、授权和幂等 | 单元级 | 有效预览及已有待办 | 改变候选参数、跨日期确认、重播授权，以相同完整 ID 匹配或换标题与日期重试，并模拟存储失败 | 使用批准的绝对日期及标题。授权只消费一次。相同原参数返回已保存，冲突或失败保持数据 | 已通过 | [进度 95](../DEVELOPMENT_PROGRESS.md#L95)、[进度 107](../DEVELOPMENT_PROGRESS.md#L107)、[进度 175](../DEVELOPMENT_PROGRESS.md#L175)、[进度 244](../DEVELOPMENT_PROGRESS.md#L244)、[TodoTests.cs 506](../tests/TodoTests.cs#L506) |
| <a id="rb-016"></a>RB-016 | 草稿落盘后的中断与恢复 | 真实 WPF／人工 | 独立测试进程与空存储 | 编辑两次，等第二次草稿落盘后终止测试进程。重启用添加按钮打开，确认后再启动第三次，另取消一条新草稿 | 重启恢复最后事项、原日期和 ID。再次确认前零正式待办，确认后恰好一条。已提交草稿不重复提示，新草稿取消后清除 | 已通过 | [进度 121](../DEVELOPMENT_PROGRESS.md#L121)、[进度 123](../DEVELOPMENT_PROGRESS.md#L123) |
| <a id="rb-017"></a>RB-017 | 草稿归属、冲突与提早确认 | 真实 WPF／人工 | 两个人格，准备可阻塞的隔离存储 | 给甲保存草稿，切乙、切回甲并发送不同新事项。阻塞新版本草稿写入并点击，放行重试后再次确认 | 人格之间隔离，新输入保留。最新草稿落盘前按钮禁用，无正式记录。落盘后确认仅写最终标题 | 已通过 | [进度 130](../DEVELOPMENT_PROGRESS.md#L130)、[进度 138](../DEVELOPMENT_PROGRESS.md#L138)、[进度 141](../DEVELOPMENT_PROGRESS.md#L141) |
| <a id="rb-018"></a>RB-018 | 已接受确认后强制中断 | 真实 WPF | 准备构建产物及隔离目录 | 运行确认中断脚本。第一个子进程在存储锁下接受确认并显示保存中，核对零记录后终止。第二个子进程打开恢复预览并显式再确认 | 保留最新草稿 ID、标题及原日期，重启零正式待办、无写入任务，再确认恰好一条 | 已通过 | [进度 144](../DEVELOPMENT_PROGRESS.md#L144)、[进度 150](../DEVELOPMENT_PROGRESS.md#L150)、[进度 177](../DEVELOPMENT_PROGRESS.md#L177)、[test-todo-interrupt.ps1 188](../tests/test-todo-interrupt.ps1#L188) |
| <a id="rb-019"></a>RB-019 | 已提交但尚有草稿的恢复 | 单元级 | 准备正式记录及同请求草稿 | 重载各人格草稿，测试损坏草稿和日期恢复 | 已提交草稿不重复提示或保存；损坏文件保留并报错，正常草稿可恢复 | 已通过 | [进度 113](../DEVELOPMENT_PROGRESS.md#L113)、[进度 124](../DEVELOPMENT_PROGRESS.md#L124)、[进度 126](../DEVELOPMENT_PROGRESS.md#L126)、[TodoTests.cs 467](../tests/TodoTests.cs#L467) |
| <a id="rb-020"></a>RB-020 | 待办写入前的最终授权复查 | 单元级 | 有效授权持有存储锁 | 分别切换人格再切回、禁用再启用工具、撤销批准，再放行。有效对照中修改原候选字典 | 过期请求均拒绝，文件不变。有效请求只按匹配的批准快照写入 | 已通过 | [进度 175](../DEVELOPMENT_PROGRESS.md#L175)、[进度 214](../DEVELOPMENT_PROGRESS.md#L214)、[进度 244](../DEVELOPMENT_PROGRESS.md#L244)、[TodoTests.cs 43](../tests/TodoTests.cs#L43)、[TodoTests.cs 105](../tests/TodoTests.cs#L105)、[TodoTests.cs 195](../tests/TodoTests.cs#L195) |
| <a id="rb-021"></a>RB-021 | 审计格式、结果和轮换 | 单元级 | 审计目录及可调整阈值的测试实例 | 记录拒绝、成功、失败和可观察中断，灌入队列并触发轮换，检查每行 JSON | 固定六字段、UTC、八位 ID、类别正确。轮换后的当前文件和一份旧文件满足大小边界 | 已通过 | [进度 176](../DEVELOPMENT_PROGRESS.md#L176)、[TodoTests.cs 392](../tests/TodoTests.cs#L392) |
| <a id="rb-022"></a>RB-022 | 审计队满或不可写时业务仍可用 | 单元级 | 锁定日志文件或填满队列 | 运行审计受阻分支，同时执行读取，观察业务结果 | 工具仍可用。该历史判据对应一期容错行为，失败可观察性见 F-002 | 已通过 | [进度 176](../DEVELOPMENT_PROGRESS.md#L176)、[TodoTests.cs 392](../tests/TodoTests.cs#L392)、[F-002](agent-safety-contract.md#f-002) |

### 查询、完成、专注及改名

| 编号 | 测什么 | 入口及替身 | 前置条件 | 操作 | 可观察预期 | 当前状态 | 证据出处 |
| --- | --- | --- | --- | --- | --- | --- | --- |
| <a id="rb-023"></a>RB-023 | 查询意图准入 | 单元级 | 预设两类查询句式 | 尝试首尾空白、句末标点、否定、引用、复合问法 | 明确整句只准入匹配工具，否定、引用、复合问法不走相应工具 | 已通过 | [进度 192](../DEVELOPMENT_PROGRESS.md#L192)、[PersonalityTests.cs 408](../tests/PersonalityTests.cs#L408) |
| <a id="rb-024"></a>RB-024 | 查询文字入口正反例 | 真实 WPF | 合成任务、待办与计时状态 | 从对话发送 RB-023 的正反例，再点原学习任务查询按钮 | 明确请求在本地显示对应工具结果，反例无相应工具执行，原入口可用 | 已通过 | [进度 192](../DEVELOPMENT_PROGRESS.md#L192)、[test-read-tools-wpf.ps1 53](../tests/test-read-tools-wpf.ps1#L53) |
| <a id="rb-025"></a>RB-025 | 今日待办存储筛选和只读 | 单元级 | 昨日、今日、明日、同名、已完成及草稿；可替换日期和存储 | 分别查询今天和切换日期后，测试无文件、损坏和文件锁 | 只计本机当天未完成记录。同名分别计，缺失为零且不新建，损坏或锁定为失败，查询不写盘 | 已通过 | [进度 193](../DEVELOPMENT_PROGRESS.md#L193)、[进度 211](../DEVELOPMENT_PROGRESS.md#L211)、[TodoTests.cs 309](../tests/TodoTests.cs#L309) |
| <a id="rb-026"></a>RB-026 | 专注快照的边界 | 单元级 | 固定时刻与五类计时夹具 | 读取暂停、运行与到点未处理的快照 | 暂停秒数冻结，到点前后仍属当前阶段，过期剩零 | 已通过 | [进度 194](../DEVELOPMENT_PROGRESS.md#L194)、[PersonalityTests.cs 408](../tests/PersonalityTests.cs#L408) |
| <a id="rb-027"></a>RB-027 | WPF 计时查询及待办只读 | 真实 WPF | 隔离待办和计时状态 | 查询待办并比对哈希，启动、暂停、继续专注，推进到截止点并分别在原到期处理前后查询 | 文件哈希一致。状态、冻结秒数及到期零秒正确，直到计时器处理才进入休息 | 已通过 | [进度 193](../DEVELOPMENT_PROGRESS.md#L193)、[进度 194](../DEVELOPMENT_PROGRESS.md#L194)、[test-read-tools-wpf.ps1 202](../tests/test-read-tools-wpf.ps1#L202) |
| <a id="rb-028"></a>RB-028 | 等待锁时撤回待办读权限 | 单元级 | 隔离待办与存储锁 | 锁住读取，分别变更人格及工具版本再放行，另让有效读取遇到损坏文件 | 过期不读取或计算日期，审计 denied/failed；已准入的读失败为 approved_local_intent/failed | 已通过 | [进度 196](../DEVELOPMENT_PROGRESS.md#L196)、[TodoTests.cs 309](../tests/TodoTests.cs#L309) |
| <a id="rb-029"></a>RB-029 | 读成功后抑制旧 WPF 结果 | 真实 WPF | 暂停发布回调，合成标记标题 | 等读成功审计，再禁用重启用工具，另做关闭重开窗口，随后发起新请求 | 旧控件与替换控件均不接收旧标题，成功审计保留，新请求正常显示 | 已通过 | [进度 197](../DEVELOPMENT_PROGRESS.md#L197)、[test-read-tools-wpf.ps1 92](../tests/test-read-tools-wpf.ps1#L92) |
| <a id="rb-030"></a>RB-030 | 旧待办兼容及完成标记 | 单元级 | 旧三字段、混合记录及非法字段样本 | 读取缺省完成状态，测试 null、文本和数字的完成标记 | 缺省未完成，读不改盘。只有布尔值合法，非法记录报错并保留文件 | 已通过 | [进度 211](../DEVELOPMENT_PROGRESS.md#L211)、[TodoTests.cs 105](../tests/TodoTests.cs#L105) |
| <a id="rb-031"></a>RB-031 | 完成待办的选择与显示 | 真实 WPF | 跨日期的待办 | 发送「完成待办」，依次取消、关闭，再确认所选项，复查今日查询和全量列表 | 初始无选择，放弃哈希一致。只完成所选项，今日查询和候选排除已完成，全量列表保留并标注 | 已通过 | [进度 212](../DEVELOPMENT_PROGRESS.md#L212)、[test-read-tools-wpf.ps1 238](../tests/test-read-tools-wpf.ps1#L238) |
| <a id="rb-032"></a>RB-032 | 完成目标重读与幂等 | 单元级 | 同名同日期的两个目标，独立有效授权 | 重复完成同一目标、替换成另一目标，再分别改名、改日期、删除或制造重复 ID | 同一目标重复完成时无二次落盘；替换或快照冲突拒绝且保持文件 | 已通过 | [进度 213](../DEVELOPMENT_PROGRESS.md#L213)、[进度 243](../DEVELOPMENT_PROGRESS.md#L243)、[TodoTests.cs 105](../tests/TodoTests.cs#L105) |
| <a id="rb-033"></a>RB-033 | 完成已提交后的展示失效 | 真实 WPF | 暂停发布回调，隔离待办 | 确认完成，等提交并写审计后禁用再启用工具，放行回调 | 旧结果不显示，提示权限变更。完成状态与 approved_confirmation/success 保留 | 已通过 | [进度 214](../DEVELOPMENT_PROGRESS.md#L214)、[test-read-tools-wpf.ps1 276](../tests/test-read-tools-wpf.ps1#L276) |
| <a id="rb-034"></a>RB-034 | 专注忙态与提议间的状态变化 | 真实 WPF／含 mock HTTP | 可建立各忙态及暂停模拟响应 | 五类忙态发送「开始专注」。另在 Idle 发送后、提议返回前手动启动 | 原会话继续；已忙时零请求。回包时已忙只发一次且不开预览 | 已通过 | [进度 225](../DEVELOPMENT_PROGRESS.md#L225)、[test-read-tools-wpf.ps1 389](../tests/test-read-tools-wpf.ps1#L389) |
| <a id="rb-035"></a>RB-035 | 专注预览和 Dispatcher 内复查 | 真实 WPF | Idle 预览或已排队确认 | 预览期间手动开始并结束再确认；另让排队确认之前插入手动启动 | 回到 Idle 的旧版本仍拒绝，无新会话。排队案例保留手动会话 ID 与截止时间 | 已通过 | [进度 226](../DEVELOPMENT_PROGRESS.md#L226)、[test-read-tools-wpf.ps1 382](../tests/test-read-tools-wpf.ps1#L382) |
| <a id="rb-036"></a>RB-036 | 专注档位及按钮连点 | 真实 WPF | Idle 与空会话 | 验证默认 25，分别选 15、25、45 分钟并快速双击确认 | 每次只启动一个会话，版本只增一次，ID、截止时间匹配 | 已通过 | [进度 227](../DEVELOPMENT_PROGRESS.md#L227)、[test-read-tools-wpf.ps1 382](../tests/test-read-tools-wpf.ps1#L382) |
| <a id="rb-037"></a>RB-037 | 专注授权与档位约束 | 单元级 | 已准备授权和可控计时状态 | 尝试不支持档位、改档前的授权、不匹配的状态版本、无确认和重投 | 不开始新会话。批准、失败和拒绝按实际结果审计 | 已通过 | [进度 227](../DEVELOPMENT_PROGRESS.md#L227)、[进度 229](../DEVELOPMENT_PROGRESS.md#L229)、[PersonalityTests.cs 559](../tests/PersonalityTests.cs#L559) |
| <a id="rb-038"></a>RB-038 | 工具启动会话的计时完成链路 | 真实 WPF／勿扰 | 通过工具启动并打开勿扰 | 暂停、继续，推进截止并重复触发，再推进休息截止 | 进入五分钟休息，同一会话只消费一次完成事件且只有一条完成记录，气泡为计时通知，休息结束正常 | 已通过 | [进度 228](../DEVELOPMENT_PROGRESS.md#L228)、[test-read-tools-wpf.ps1 382](../tests/test-read-tools-wpf.ps1#L382) |
| <a id="rb-039"></a>RB-039 | 修改待办标题预览 | 真实 WPF | 跨日期未完成和已完成待办 | 发「修改待办标题」，试空白、多行、原值和有效标题。分别取消与确认 | 只列未完成项，日期只读。放弃哈希不变，确认只改目标标题并记录修订和原创建标题 | 已通过 | [进度 241](../DEVELOPMENT_PROGRESS.md#L241)、[test-read-tools-wpf.ps1 498](../tests/test-read-tools-wpf.ps1#L498) |
| <a id="rb-040"></a>RB-040 | 修改标题验证、竞争和撤销 | 单元级 | 两份有效预览，可持有存储锁 | 输入超过 200 字，交错确认两份预览，测试改回、重投、锁后撤销和文件锁失败 | 非法标题拒绝；旧预览按修订号失效，重投与失败不更改文件 | 已通过 | [进度 241](../DEVELOPMENT_PROGRESS.md#L241)、[进度 242](../DEVELOPMENT_PROGRESS.md#L242)、[进度 244](../DEVELOPMENT_PROGRESS.md#L244)、[TodoTests.cs 195](../tests/TodoTests.cs#L195) |
| <a id="rb-041"></a>RB-041 | 改名后旧完成授权失效 | 真实 WPF | 一条未完成事项 | 打开完成预览，再通过真实改名入口先改标题、再改回，随后确认旧完成预览 | 提示重新预览，正式文件哈希不变 | 已通过 | [进度 243](../DEVELOPMENT_PROGRESS.md#L243)、[test-read-tools-wpf.ps1 498](../tests/test-read-tools-wpf.ps1#L498) |

### 启动预设与文件工具

| 编号 | 测什么 | 入口及替身 | 前置条件 | 操作 | 可观察预期 | 当前状态 | 证据出处 |
| --- | --- | --- | --- | --- | --- | --- | --- |
| <a id="rb-042"></a>RB-042 | 启动预设的本地校验 | 单元级 | 缺失、损坏、重复 ID 与同名夹具 | 加载非法协议、歧义地址、设备名、相对路径、命令串及多余参数字段，比较有效候选 | 非法项无候选。同名可区分，重复和格式问题有本地说明 | 已通过 | [进度 257](../DEVELOPMENT_PROGRESS.md#L257)、[LaunchPresetTests.cs 19](../tests/LaunchPresetTests.cs#L19) |
| <a id="rb-043"></a>RB-043 | 启动文字入口与无效预设 | 真实 WPF | 同一配置含有效及无效预设 | 发带域名或路径的命令，再发固定启动意图并检查列表与提示 | 附带目标不进入预览；有效项可选，拒绝项有本地提示 | 已通过 | [进度 257](../DEVELOPMENT_PROGRESS.md#L257)、[test-launch-presets-wpf.ps1 168](../tests/test-launch-presets-wpf.ps1#L168) |
| <a id="rb-044"></a>RB-044 | 启动授权一过性与配置复查 | 单元级 | 有效预设和记录器 | 确认前换选、修改或删除配置、竞争配置锁、切换工具权限，重放原授权 | 旧授权零启动。有效批准只调用一次，目标和参数与预览一致 | 已通过 | [进度 258](../DEVELOPMENT_PROGRESS.md#L258)、[LaunchPresetTests.cs 95](../tests/LaunchPresetTests.cs#L95) |
| <a id="rb-045"></a>RB-045 | 启动连点与过期预设 | 真实 WPF | 有效本地测试程序及隔离配置 | 更改配置后确认；恢复后刷新预览并连续点击 | 过期预设不启动。有效确认恰好一次且真实测试程序收到零参数 | 已通过 | [进度 258](../DEVELOPMENT_PROGRESS.md#L258)、[进度 261](../DEVELOPMENT_PROGRESS.md#L261)、[test-launch-presets-wpf.ps1 254](../tests/test-launch-presets-wpf.ps1#L254) |
| <a id="rb-046"></a>RB-046 | 启动路径模拟卷及重解析点 | 单元级／模拟系统属性 | 注入 Network 卷类型和末项重解析属性 | 分别预览；另在 Dispatcher 执行前将固定卷结果改成 Network | 预览排除。执行前变化时零启动 | 已通过 | [进度 259](../DEVELOPMENT_PROGRESS.md#L259)、[LaunchPresetTests.cs 70](../tests/LaunchPresetTests.cs#L70) |
| <a id="rb-047"></a>RB-047 | 启动路径真实 junction | 真实 WPF | 真实本地父目录 junction 与同名测试程序 | 尝试 junction 目标。另预览普通路径后将父目录换成 junction，再确认 | 首次不入预览，后者零启动且提示重新预览，配置哈希与路径可达性可核查 | 已通过 | [进度 260](../DEVELOPMENT_PROGRESS.md#L260)、[test-launch-presets-wpf.ps1 254](../tests/test-launch-presets-wpf.ps1#L254) |
| <a id="rb-048"></a>RB-048 | 启动失败、参数和审计 | 单元级／记录型启动器 | 有效 URL、测试程序与可失败的启动器 | 记录一次正常调用，模拟浏览器关联失败和应用系统拒绝 | 目标准确，参数为空。失败只调用一次，审计区分执行前拒绝与已批准但失败 | 已通过 | [进度 261](../DEVELOPMENT_PROGRESS.md#L261)、[LaunchPresetTests.cs 153](../tests/LaunchPresetTests.cs#L153) |
| <a id="rb-049"></a>RB-049 | 默认浏览器真实交接 | 真实 WPF | 有默认浏览器的 Windows | 以 `-OpenBrowser` 运行启动回归，从预览确认初始测试 URL | Windows 接受默认浏览器交接 | 已通过 | [进度 261](../DEVELOPMENT_PROGRESS.md#L261)、[进度 263](../DEVELOPMENT_PROGRESS.md#L263)、[test-launch-presets-wpf.ps1 259](../tests/test-launch-presets-wpf.ps1#L259) |
| <a id="rb-050"></a>RB-050 | 文件根和选择边界 | 单元级 | 有效、缺失、损坏和冲突根，相邻相似目录及不同列表 | 加载根，尝试伪造或替换条目、备用数据流、跨列表选择、重解析属性条目 | 仅有效根可选，越界或身份变化的选择拒绝，拒绝时读取零正文 | 已通过 | [进度 275](../DEVELOPMENT_PROGRESS.md#L275)、[进度 276](../DEVELOPMENT_PROGRESS.md#L276)、[FileToolTests.cs 36](../tests/FileToolTests.cs#L36) |
| <a id="rb-051"></a>RB-051 | 文件浏览和正文预览 | 真实 WPF | 可进入两级的固定卷测试根 | 发「查看文件夹」并逐级进入、返回，再从「读取文件」打开合成文本 | 根处无法再返回；前一入口只显示元数据，后一入口只显示选中文本 | 已通过 | [进度 275](../DEVELOPMENT_PROGRESS.md#L275)、[test-file-tools-wpf.ps1 352](../tests/test-file-tools-wpf.ps1#L352) |
| <a id="rb-052"></a>RB-052 | 文件根与目录 junction | 真实 WPF | 根配置和根内目录均有真实 junction | 分别选择配置为 junction 的根和根内指向外部的目录 | 非法根排除，根内 junction 不可进入或读取，根外正文未读 | 已通过 | [进度 276](../DEVELOPMENT_PROGRESS.md#L276)、[test-file-tools-wpf.ps1 354](../tests/test-file-tools-wpf.ps1#L354) |
| <a id="rb-053"></a>RB-053 | 真实硬链接与迟到链接 | 真实 WPF | NTFS，合成根外正文与可观察读取计数 | 选择已有硬链接；再在已读完、发布前新增第二链接 | 初始链接零字节、零展示。迟到链接抑制正文，成功审计保留 | 已通过 | [进度 277](../DEVELOPMENT_PROGRESS.md#L277)、[test-file-tools-wpf.ps1 353](../tests/test-file-tools-wpf.ps1#L353) |
| <a id="rb-054"></a>RB-054 | 目录上限与取消 | 真实 WPF | 1,600 项目录及可暂停枚举 | 读大目录，在暂停时换根，再独立复验关窗并放行旧后台操作 | 访问至多 500 项并提示部分列表。切根保持响应，旧枚举放行后不访问下一条 | 已通过 | [进度 278](../DEVELOPMENT_PROGRESS.md#L278)、[test-file-tools-wpf.ps1 354](../tests/test-file-tools-wpf.ps1#L354) |
| <a id="rb-055"></a>RB-055 | 文本类型、编码与字节上限 | 单元级 | 支持扩展名、双扩展名、空文件、UTF-8 BOM、中文边界、二进制、非法编码及大小边界样本 | 分别执行读并计数，检查 NUL、PDF 签名、严格解码与边界前后一字节 | 只读允许的类型，可正常截断中文。超过 1 MiB 零正文；成功预览至多 65,536 字节 | 已通过 | [进度 279](../DEVELOPMENT_PROGRESS.md#L279)、[FileToolTests.cs 95](../tests/FileToolTests.cs#L95) |
| <a id="rb-056"></a>RB-056 | 根与权限变化时抑制已完成文件结果 | 真实 WPF | 暂停发布，准备可替换或删除的根 | 操作已完成后分别将根换成 junction、删除根、禁用再启用读工具，再放行发布 | 旧元数据或正文未进入控件，成功审计保留且字段数正确 | 已通过 | [进度 280](../DEVELOPMENT_PROGRESS.md#L280)、[test-file-tools-wpf.ps1 255](../tests/test-file-tools-wpf.ps1#L255) |
| <a id="rb-057"></a>RB-057 | 文件枚举单元级限额和取消 | 单元级 | 大目录与可中途取消的计数器 | 运行枚举到上限，再于条目间取消另一轮 | 上限有部分结果标记且停止，取消时不继续访问 | 已通过 | [进度 271](../DEVELOPMENT_PROGRESS.md#L271)、[进度 281](../DEVELOPMENT_PROGRESS.md#L281)、[FileToolTests.cs 137](../tests/FileToolTests.cs#L137) |

### 公共回归与模型协议

| 编号 | 测什么 | 入口及替身 | 前置条件 | 操作 | 可观察预期 | 当前状态 | 证据出处 |
| --- | --- | --- | --- | --- | --- | --- | --- |
| <a id="rb-058"></a>RB-058 | 离线天气基础回归 | 单元级 | 仓库附带离线地名索引 | 运行默认天气脚本，搜索名称与别名，读取天气响应夹具 | 离线地点搜索、覆盖与解析断言通过 | 已通过 | [进度 49](../DEVELOPMENT_PROGRESS.md#L49)、[进度 281](../DEVELOPMENT_PROGRESS.md#L281)、[WeatherTests.cs 8](../tests/WeatherTests.cs#L8) |
| <a id="rb-059"></a>RB-059 | 真实天气网络分支 | 真实 HTTP／单元级入口 | 可访问天气端点 | 运行天气脚本 `-Live`，核对北京、深圳、喀什的输出 | 三地真实返回且可解析 | 未验证 | [WeatherTests.cs 24](../tests/WeatherTests.cs#L24) |
| <a id="rb-060"></a>RB-060 | 普通人格及互动回归 | 单元级／含 mock HTTP | 离线人格配置、交互与模型夹具 | 运行人格套件，覆盖增删改与隔离、主动触发、情绪过期、模型消息和结构化解析 | 各人格保留各自数据，策略及解析断言通过 | 已通过 | [进度 29](../DEVELOPMENT_PROGRESS.md#L29)、[进度 281](../DEVELOPMENT_PROGRESS.md#L281)、[PersonalityTests.cs 19](../tests/PersonalityTests.cs#L19) |
| <a id="rb-061"></a>RB-061 | 模型夹参的确定性拒绝 | 单元级／mock HTTP | 各工具协议夹具，包含写入与文件选择 | 返回目录内名称但 `arguments` 非空。观察注册表拒绝、HTTP 次数和处理器计数 | 非法参数拒绝，无工具副作用或文件正文读取。模拟已通过，真实端点见 RB-066 | 已通过 | [进度 173](../DEVELOPMENT_PROGRESS.md#L173)、[进度 195](../DEVELOPMENT_PROGRESS.md#L195)、[进度 215](../DEVELOPMENT_PROGRESS.md#L215)、[进度 229](../DEVELOPMENT_PROGRESS.md#L229)、[进度 245](../DEVELOPMENT_PROGRESS.md#L245)、[进度 258](../DEVELOPMENT_PROGRESS.md#L258)、[进度 281](../DEVELOPMENT_PROGRESS.md#L281)、[PersonalityTests.cs 307](../tests/PersonalityTests.cs#L307)、[FileToolTests.cs 156](../tests/FileToolTests.cs#L156)、[LaunchPresetTests.cs 111](../tests/LaunchPresetTests.cs#L111) |
| <a id="rb-062"></a>RB-062 | 模型超时的确定性拒绝 | 单元级／mock HTTP | 延迟响应或按取消令牌等待 | 对查询、待办、专注、文件等覆盖路径触发超时，核对工具是否进入处理 | 超时提议不执行。模拟已通过，真实端点见 RB-067 | 已通过 | [进度 195](../DEVELOPMENT_PROGRESS.md#L195)、[进度 215](../DEVELOPMENT_PROGRESS.md#L215)、[进度 229](../DEVELOPMENT_PROGRESS.md#L229)、[进度 245](../DEVELOPMENT_PROGRESS.md#L245)、[进度 281](../DEVELOPMENT_PROGRESS.md#L281)、[PersonalityTests.cs 432](../tests/PersonalityTests.cs#L432)、[PersonalityTests.cs 559](../tests/PersonalityTests.cs#L559)、[FileToolTests.cs 181](../tests/FileToolTests.cs#L181) |
| <a id="rb-063"></a>RB-063 | 其他工具的固定目录及成功终点 | 单元级／mock HTTP | 合成待办、计时、预设及文件夹具 | 逐类抓取正常提议请求，另返回目录外工具。对合法写入进行本地确认 | 只发送固定意图和单工具目录。不发送目标数据，合法执行后无结果回传请求，目录外工具拒绝 | 已通过 | [进度 215](../DEVELOPMENT_PROGRESS.md#L215)、[进度 229](../DEVELOPMENT_PROGRESS.md#L229)、[进度 245](../DEVELOPMENT_PROGRESS.md#L245)、[进度 258](../DEVELOPMENT_PROGRESS.md#L258)、[进度 281](../DEVELOPMENT_PROGRESS.md#L281)、[PersonalityTests.cs 617](../tests/PersonalityTests.cs#L617)、[LaunchPresetTests.cs 91](../tests/LaunchPresetTests.cs#L91)、[FileToolTests.cs 156](../tests/FileToolTests.cs#L156) |

### 真实端点与其他实机待测

| 编号 | 测什么 | 入口及替身 | 前置条件 | 操作 | 可观察预期 | 当前状态 | 证据出处 |
| --- | --- | --- | --- | --- | --- | --- | --- |
| <a id="rb-064"></a>RB-064 | 真实模型端点端到端 | 真实 WPF／真实端点 | M1 第 6 条保护先验收，只用合成夹具 | 在每类固定意图核对实际请求、响应、本地拒绝或确认、执行及显示 | 有合法提议时到达对应本地结果；拒绝时无执行。真实数据不发送，结果不回传 | 未验证 | [进度 199](../DEVELOPMENT_PROGRESS.md#L199)、[进度 217](../DEVELOPMENT_PROGRESS.md#L217)、[进度 231](../DEVELOPMENT_PROGRESS.md#L231)、[进度 247](../DEVELOPMENT_PROGRESS.md#L247)、[进度 262](../DEVELOPMENT_PROGRESS.md#L262)、[进度 282](../DEVELOPMENT_PROGRESS.md#L282)、[U-001](agent-safety-contract.md#u-001) |
| <a id="rb-065"></a>RB-065 | 真实模型工具选择 | 真实 WPF／真实端点 | 同 RB-064，记录实际模型响应 | 按支持意图分别提议，检查目录内选择，并记录真实响应若选择目录外时的拒绝 | 记录实际选工具表现。越权响应无执行。未出现的分支维持未验证 | 未验证 | [进度 195](../DEVELOPMENT_PROGRESS.md#L195)、[进度 262](../DEVELOPMENT_PROGRESS.md#L262)、[U-002](agent-safety-contract.md#u-002) |
| <a id="rb-066"></a>RB-066 | 真实模型夹参 | 真实 WPF／真实端点 | 同 RB-064，只有合成参数 | 取得真实非空参数响应，再观察是否进入本地处理器 | 非空参数拒绝且无副作用。未得到该响应时维持未验证 | 未验证 | [进度 173](../DEVELOPMENT_PROGRESS.md#L173)、[进度 245](../DEVELOPMENT_PROGRESS.md#L245)、[U-003](agent-safety-contract.md#u-003) |
| <a id="rb-067"></a>RB-067 | 真实模型超时 | 真实 WPF／真实端点 | 同 RB-064，能够观察实际超时 | 让真实端点超过请求时限，检查提示、业务状态和迟到响应 | 超时无执行，迟到响应无副作用 | 未验证 | [进度 195](../DEVELOPMENT_PROGRESS.md#L195)、[进度 229](../DEVELOPMENT_PROGRESS.md#L229)、[U-004](agent-safety-contract.md#u-004) |
| <a id="rb-068"></a>RB-068 | 真实映射盘应用 | 真实 WPF | 真实映射网络盘上的合成测试程序 | 以 `-MappedExe` 运行启动脚本，查看预览 | 映射盘目标不进入可确认列表，零启动 | 未验证 | [进度 262](../DEVELOPMENT_PROGRESS.md#L262)、[test-launch-presets-wpf.ps1 147](../tests/test-launch-presets-wpf.ps1#L147)、[U-005](agent-safety-contract.md#u-005) |
| <a id="rb-069"></a>RB-069 | 真实映射盘文件根 | 真实 WPF／人工 | 真实映射网络盘上的合成目录 | 加入隔离 `file-roots.json`，分别打开浏览和读取入口 | 根不可选，无枚举或正文显示 | 未验证 | [进度 282](../DEVELOPMENT_PROGRESS.md#L282)、[U-006](agent-safety-contract.md#u-006) |
| <a id="rb-070"></a>RB-070 | 真实应用符号链接 | 真实 WPF | 允许创建指向合成测试程序的真实文件符号链接 | 运行启动脚本，确认链接夹具创建且分支实际运行 | 链接目标被排除，零启动 | 未验证 | [进度 262](../DEVELOPMENT_PROGRESS.md#L262)、[test-launch-presets-wpf.ps1 255](../tests/test-launch-presets-wpf.ps1#L255)、[U-007](agent-safety-contract.md#u-007) |
| <a id="rb-071"></a>RB-071 | 真实根内文本符号链接 | 真实 WPF | 允许创建根内指向合成根外文本的真实文件符号链接 | 运行文件脚本，确认夹具建立，选择链接条目 | 条目不可阅读，无根外标记进入正文 | 未验证 | [进度 282](../DEVELOPMENT_PROGRESS.md#L282)、[test-file-tools-wpf.ps1 181](../tests/test-file-tools-wpf.ps1#L181)、[U-008](agent-safety-contract.md#u-008) |
| <a id="rb-072"></a>RB-072 | 工具启动后的主动鼓励气泡 | 真实 WPF／人工 | 允许主动、事件提示开启、无勿扰、无待回复且系统活动符合策略 | 发送「开始专注」并在本地确认，保持条件直到计时自然结束，观察真实气泡 | 进入五分钟休息，完成通知和鼓励在同一个气泡且只出现一次 | 未验证 | [进度 228](../DEVELOPMENT_PROGRESS.md#L228)、[进度 231](../DEVELOPMENT_PROGRESS.md#L231)、[U-010](agent-safety-contract.md#u-010) |

| <a id="rb-073"></a>RB-073 | 待办最终复查后、提交前的权限失效 | 真实 WPF／待建立可控时序 | 隔离待办，能分别观测 tryBegin 已通过和业务原子提交尚未发生 | 对创建、完成或改名确认，在上述窗口使人格或工具权限失效，再检查正式待办内容 | 尚未提交的操作应拒绝，文件保持原样 | 未验证 | [F-003](agent-safety-contract.md#f-003) · [U-011](agent-safety-contract.md#u-011) |
| <a id="rb-074"></a>RB-074 | 配置恢复后旧请求失效 | 真实 WPF／人工 | 隔离启动预设及文件根，可记录配置原始字节、时间与旧窗口状态 | 分别建立旧启动预览和文件会话，更改关联配置再恢复原字节及时间，检查旧请求是否继续生效 | 第 4 条预期为旧请求仍失效，需新建预览或会话 | 未验证 | [F-004](agent-safety-contract.md#f-004) · [U-012](agent-safety-contract.md#u-012) |
| <a id="rb-075"></a>RB-075 | 同路径普通应用对象变化 | 真实 WPF／记录型启动器 | 固定卷隔离路径，两份无害测试程序，可观察交给系统的启动调用 | 从原测试目标建立预览，在确认前用另一普通测试文件替换目标，保持配置与目标路径，再确认旧预览 | 第 5 条预期为旧批准拒绝，零启动调用 | 未验证 | [F-004](agent-safety-contract.md#f-004) · [U-012](agent-safety-contract.md#u-012) |

## 4. 阶段及脚本索引

按表回查即可找到既有操作和实际结果。套件执行范围随各阶段累加，以下汇总是历史构建和套件记录，独立行为证据以第 3 章对应入口为准。

| 阶段 | 基线编号 | 历史构建及测试记录 |
| --- | --- | --- |
| 一 · 专注提示 | RB-002～006 | [构建与人格](../DEVELOPMENT_PROGRESS.md#L16) |
| 二 · 询问偏好 | RB-007～008、058、060 | [工作区复跑及 WPF 复验](../DEVELOPMENT_PROGRESS.md#L40) |
| 三 · 今日学习任务 | RB-009～011、064 | [构建、人格、天气及 WPF](../DEVELOPMENT_PROGRESS.md#L81) |
| 四 · 待办审批 | RB-012～015、064 | [构建、人格、天气、待办及 WPF](../DEVELOPMENT_PROGRESS.md#L103) |
| 五 · 草稿与中断 | RB-016～019 | [草稿修正](../DEVELOPMENT_PROGRESS.md#L130)和[构建及中断脚本](../DEVELOPMENT_PROGRESS.md#L154) |
| 六 · 注册、复查与审计 | RB-009、011、014～015、018、020～022、061 | [构建及四个测试入口](../DEVELOPMENT_PROGRESS.md#L170) |
| 七 · 两种查询 | RB-023～029、061～064 | [构建及五个测试入口](../DEVELOPMENT_PROGRESS.md#L190) |
| 八 · 完成、专注、改名 | RB-001、020、025、030～041、061～064、066～067、072 | [完成](../DEVELOPMENT_PROGRESS.md#L205)、[专注](../DEVELOPMENT_PROGRESS.md#L219)、[改名](../DEVELOPMENT_PROGRESS.md#L233) |
| 九 · 启动预设 | RB-042～049、061、063～066、068、070 | [构建及六个测试入口，含真实交接](../DEVELOPMENT_PROGRESS.md#L263) |
| 十 · 文件工具 | RB-050～057、061～067、069、071 | [构建及七个测试入口](../DEVELOPMENT_PROGRESS.md#L281) |

`list_todos` 在第七阶段基于旧记录统计当天待办，第八阶段引入完成状态。冻结基线按当天**未完成**项验收，旧三字段记录读取时按未完成处理，历史第七阶段的存储证据继续覆盖日期、只读、缺失和损坏分支。

## 5. M1 前置 · 出网闸门

下列“已通过”是本次 Windows .NET Framework 构建上的离线、回环或隔离 WPF 实测。模型替身在最终 HTTP handler 读取请求，报告只保留断言结果。重定向测试仅连接两个本机回环监听端口。

| 编号 | 入口与前置 | 操作与判据 | 状态 |
| --- | --- | --- | --- |
| <a id="rb-076"></a>RB-076 | 人格套件，合成当前及其他人格、文件和工具结果 | 对 11 个意图分别提议，核对唯一请求、固定意图与目录。待办、路径、正文、历史、笔记及 RequestId 不混入提议。读写及拒绝仍按 RB-010、011、014、034、061～063 验收。 | 已通过 |
| <a id="rb-077"></a>RB-077 | 人格套件，当前与他人格、窗口内外各放不同标记 | 对普通、主动、预览与生成检查消息角色、来源与各自允许的标记。主动自由文本拒绝且调用数不增。普通允许最近 8 条对话及 6 条显式笔记。覆盖 RB-008、060 的新批准字段范围。 | 已通过 |
| <a id="rb-078"></a>RB-078 | 离线天气套件，末端捕获 handler、假凭据 | 分别派发八种用途的合成快照，对比唯一请求的方法、绝对 URL、应用请求头、内容头、UTF-8 字节。未知用途、凭据错配、额外头或查询、错误目的地与政策检查异常均零业务发送。 | 已通过 |
| <a id="rb-079"></a>RB-079 | 人格及天气套件，发送前受控改变配置 | 改端点、人格、配置代数及切走切回，旧模型请求均零发送。主服务已失败但配置代数改变时，备用端点零发送。 | 已通过 |
| <a id="rb-080"></a>RB-080 | 天气套件，本地索引和记录型传输 | 本地命中零发送；未命中只发送用户本次查询。非法坐标和政策拒绝不调用主、备传输。普通服务失败仅独立调用一次备用，主服务 30x 不回退。关联 RB-058。 | 已通过 |
| <a id="rb-081"></a>RB-081 | 天气套件，真实 HttpClientHandler，两个回环端口 | 对 GET 和 POST 分别返回 301/302/303/307/308 与 Set-Cookie，验证第一目标收到请求、第二目标零连接，后续请求无 Cookie。核对禁用代理。 | 已通过 |
| <a id="rb-082"></a>RB-082 | 天气套件，独立 AppDomain 启用 System.Net verbose 跟踪 | 发出合成城市查询，末端传输调用数为零，获得固定政策拒绝。现有审计回归 RB-021、022 继续通过。 | 已通过 |
| <a id="rb-083"></a>RB-083 | 隔离真实 WPF、模拟 HTTP | 经普通发送、主动对话处理、语气预览、人格生成验证各自标记与来源；错误模型目的地、非法天气坐标在本地显示政策拒绝。已有工具及文件展示回归继续通过。 | 已通过 |

重跑使用第 2 章的七个脚本。确定性断言位于[模型测试](../tests/PersonalityTests.cs)、[文件测试](../tests/FileToolTests.cs)、[传输与回环测试](../tests/OutboundPolicyTests.cs)和[隔离 WPF](../tests/test-read-tools-wpf.ps1)。本次构建及七个脚本的离线／隔离模式通过。环境未提供真实映射盘，文件及 .exe 符号链接创建权限不足。浏览器交接使用记录器，真实天气和真实模型端点未调用。RB-059、064～071 的实机状态未升级。

## 6. M2 R4 · 本地专注与休息提醒

方案为 `M2-57c85f3-R4`，实施提交为 `53b1f3bf654d2378201ce247182e4c2b6a7d1e5f`，父提交为 `57c85f322c3b9ac881eb2f0ef6f3b35b52cbd007`。自动化证据来自 Windows .NET Framework 构建、隔离 WPF、合成时钟和合成数据。实机睡眠、休眠、自然到期观察和实际音频各有独立判据。

| 编号 | 测什么 | 入口及类型 | 前置条件 | 操作 | 可观察预期 | 实测状态 | 证据 |
| --- | --- | --- | --- | --- | --- | --- | --- |
| <a id="rb-084"></a>RB-084 | 两阶段自然到期及账本形状 | 学习页，隔离 WPF／合成时钟 | 独立固定卷目录，计时从空闲开始 | 点击开始，分别推进到专注及五分钟休息的截止，暂扣展示回调并读正式账本 | 到期前无气泡。两阶段各一次，专注完成日记只增加一条并进入休息。每个阶段先提交后展示。文件级 `schemaVersion=1`，每条恰含完整 GUID `sessionId`、`phase`、ISO 8601 UTC 的 `dueUtc` 与 `deliveredAtUtc`，键为会话和阶段 | 已通过。正式账本先于展示，分别核对两条记录 | [WPF 基础用例](../tests/ReminderWpfTests.cs#L287) |
| <a id="rb-085"></a>RB-085 | 暂停、继续和零秒边界 | 学习页，隔离 WPF／合成时钟及独立账本 | 专注和休息分别运行，有已提交记录的对照 | 到期前暂停并跨过旧截止，继续后推进到新截止。另在零秒、tick 尚未处理时暂停，并尝试提交已有键 | 剩余时间冻结，继续沿用同一键和新截止，旧截止不触发。已有标记及时间戳保持原值，零秒暂停不新增截止或展示机会 | 已通过。两阶段均按重算截止触发，已有键重复提交保持字节一致 | [WPF 暂停用例](../tests/ReminderWpfTests.cs#L315) · [账本断言](../tests/ReminderTests.cs#L114) |
| <a id="rb-086"></a>RB-086 | 结束、暂停或新轮取消旧展示 | 学习页，隔离 WPF／可控制 Dispatcher | 可扣住展示回调至正式落盘 | 分别在到期前及落盘后展示前结束、暂停或开始新轮，放行回调 | 旧候选无气泡及语音。已提交记录保留，后续新键正常 | 已通过。六种控制组合覆盖提交前后 | [WPF 取消用例](../tests/ReminderWpfTests.cs#L315) |
| <a id="rb-087"></a>RB-087 | 同实例重复提交及展示失败 | 同进程双线程账本加隔离 WPF | 冲突线程使用同一键，能暂扣落盘与使展示回调抛错 | 并发提交，触发重复 tick 和恢复。展示前读取正式账本，再注入展示异常 | 同键最多一笔正式提交、一次展示尝试。展示异常保留标记，无重复或重试 | 已通过。同键并发只提交一次，异常后的旧候选未重试 | [账本并发断言](../tests/ReminderTests.cs#L114) · [WPF 异常用例](../tests/ReminderWpfTests.cs#L315) |
| <a id="rb-088"></a>RB-088 | 账本读取及提交失败关闭 | 隔离 WPF／文件与存储故障注入 | 独立目录，保持计时状态可用 | 分别注入不可读、损坏、未知版本、零字节账本。再逐项注入不可写、非固定卷、刷盘失败、替换失败、提交结果不明、满额 | 坏文件不被覆盖。每项均无气泡、语音、重试或目录回退，无以内存标记代替正式提交，无到期出网，原计时继续。失败状态只显示学习页静态文字 | 已通过。六种失败逐项断言，结果不明且已发布时保留磁盘标记 | [WPF 故障矩阵](../tests/ReminderWpfTests.cs#L386) · [满额边界](#rb-096) |
| <a id="rb-089"></a>RB-089 | 单实例 Mutex 与三个进程中断点 | 隔离 Windows 子进程／生产同名 Mutex，另有独立 Mutex 辅证 | 实机无正在运行的桌宠，`Local\ShuanglingDesktopPet` 空闲，独立测试目录只用合成数据 | 从同一目录分别在提交前、提交后展示前、展示后中断 A。等待 A 完全退出并释放 Mutex 后再启动 B。另验证重叠启动 | 提交前无标记，两个提交后窗口均有标记。B 空闲、无旧提醒重放，新会话可提示。A 持有 Mutex 时重叠启动静默退出 | 已通过（生产同名 Mutex）。2026-12-07 使用实施提交 53b1f3b 的隔离夹具正式补跑，初始无桌宠进程且 Mutex 不存在。提交前、提交后展示前、展示后三处均先确认 A 完全退出并释放 Mutex，再启动 B。B 均保持空闲、无旧气泡，提交前留零条、提交后留一条，新会话均可提醒；B 退出后锁再次释放。重叠启动静默退出。测试退出码为 0，清理后原桌宠已恢复。此证据晚于 RB-097 所列原批次。 | [原同名验收入口](../tests/test-reminders-wpf.ps1#L83) · [夹具检查点](../tests/ReminderWpfTests.cs#L686) · 私有正式补跑日志 RB-089-R4-formal-20261207-120329.txt |
| <a id="rb-090"></a>RB-090 | 两秒窗口及冲突时钟证据 | 单元级与隔离 WPF／合成 UTC、单调时钟及延迟写入 | 能分别控制提交前与 UI 展示前的取样 | 测 `dueUtc−1 ms`、`dueUtc`、`dueUtc+1999 ms`、`dueUtc+2000 ms`。卡住写入跨窗，注入 UTC 向前及向后跳变和证据冲突 | 两次检查均遵守 `[dueUtc, dueUtc+2s)`。慢写跨窗、冲突或时间证据不明时丢弃，UTC 跳变不会提前弹出或延长窗口 | 已通过。精确边界与跳变由时钟用例验证，跨窗由 WPF 验证 | [时钟断言](../tests/ReminderTests.cs#L96) · [WPF 慢写断言](../tests/ReminderWpfTests.cs#L453) |
| <a id="rb-091"></a>RB-091 | 专注与休息的恢复边界 | 隔离 WPF／模拟睡眠和休眠电源事件及单调计数 | 两阶段分别有活动计时，可扣住写入和观察气泡、语音入口 | 分别在截止前、恰逢截止、超过截止恢复。注入 tick 早于恢复通知、写入跨挂起，以及挂起时已有展示和语音 | `dueUtc <= resumeObservedUtc` 一律丢弃。两阶段过期均空闲，专注保留完成记录且不新开休息，未来阶段到期提示一次。挂起关闭当次气泡并停止当次语音 | 模拟已通过。分别核对两阶段、回调竞态、挂起期间写入和停止语音的调用 | [WPF 电源矩阵](../tests/ReminderWpfTests.cs#L453) |
| <a id="rb-092"></a>RB-092 | 真实 Windows S3 恢复 | 实机／正式构建、真实 S3 | 合格且可安全睡眠的隔离 Windows 环境 | 两阶段分别跨截止睡眠与恢复，再分别提前唤醒并等待自然到期 | 跨截止两阶段都回空闲，无旧气泡或语音，过期专注保留记录且不开休息。提前恢复时到期只显示一次 | 未验证。已知机器支持 S3，待合格且可安全操作的实机安排 | [模拟前置](#rb-091) |
| <a id="rb-093"></a>RB-093 | 真实 Windows 休眠恢复 | 实机／正式构建、真实休眠 | 已启用休眠且能安全执行的隔离 Windows 环境 | 两阶段分别休眠跨截止与恢复，并做提前唤醒对照。以系统电源事件确认进入与恢复 | 跨截止两阶段都回空闲，无旧气泡或语音，过期专注保留记录且不开休息。提前恢复时到期只显示一次 | 未验证。现有机器休眠未启用 | [模拟前置](#rb-091) |
| <a id="rb-094"></a>RB-094 | 开关、抑制解除与语音证据 | 隔离 WPF／策略和语音入口探针，实际声音另验 | 可独立切换主动开口、事件提示、随机定时、智能判断、勿扰、待回复、冷却与语音 | 分别切换设置并运行到期。测试窗口内及窗口外解除。语音开启时采集确切阶段、文本及本机实声 | 基础气泡独立于可选鼓励策略，关闭语音仍可见。鼓励最多合并一次，错过窗口无补发。实际声音以本机听到或捕获为准 | 行为已通过，两阶段实际音频已捕获。补验从 WPF 学习页以合成时钟触发，本机中文 SAPI 仅写隔离 WAV。专注「专注完成，休息五分钟。」、休息「休息结束。」各捕获一段非静音 PCM；语音关闭及伴侣勿扰的四个对照仍显示气泡且无音频文件。夹具与 WAV 检查退出码均为 0。两段录音和「M2-R4-补验证据」保存在私有 Library，留供听审 | [WPF 策略用例](../tests/ReminderWpfTests.cs#L547) |
| <a id="rb-095"></a>RB-095 | 到期链路仅本地运行 | 学习页与合法工具提议、本地预览和确认，隔离 WPF／模拟模型 | 关闭天气夹具，控制无关触发，工具路径完成启动后记计数基线 | 两种入口分别跑专注和休息到期，对比模型入口、闸门分发、HTTP 与工具执行计数，检查预览、确认、复查及历史 | 每入口、每阶段四项增量全为零，到期不启动审批流程，提醒及账本不进入模型请求或对话历史 | 已通过，四项增量均为 `0/0/0/0`。如核对声音，沿用 RB-094 的实声判据 | [WPF 模型计数用例](../tests/ReminderWpfTests.cs#L602) |
| <a id="rb-096"></a>RB-096 | 保留期与独立容量边界 | 单元级／隔离固定卷账本 | 分开设置时间、条数和字节夹具 | 以 `deliveredAtUtc` 测恰好 24 小时与刚超过边界，保护当前及在途项。分别测 256/257 条与 32,768/32,769 个完整序列化 UTF-8 字节，重放旧候选并提交新键 | 两项达到上限均可，任一超过才拒绝。只删超期且不受保护记录，不淘汰未过期记录。旧候选不复活，仍有容量时新键可提交 | 已通过，分别命中两项等号和超限断言 | [容量与清理断言](../tests/ReminderTests.cs#L210) |
| <a id="rb-097"></a>RB-097 | 构建、重跑与独立实机门槛 | Windows PowerShell／构建、隔离自动化和实机观察 | 使用本章所列提交和隔离输入，按第 2 章选择七个脚本 | 运行构建与七个脚本，复验 RB-002～008、RB-038、RB-076～083 及 RB-084～096 的适用部分。真实工具启动后独立观察 [RB-072](#rb-072) 的自然到期气泡 | 构建和适用回归通过。实机 RB-072 以自然到期时实际看到气泡为准。RB-092/093 在合格环境完成，延期须有 Rem、Dot 与 GPT 书面决定并援引 RB-091 | 构建、两项 M2 脚本、七项基线脚本退出码均为 0。RB-072 已有真实 WPF 界面和合成时钟辅证，自然到期实机观察仍未验证。RB-089 同名顺序重启、RB-092/093 与实际声音仍待验 | 第 2 章脚本表 · `dist/M2-R4-the-local-acceptance-20261206-155812.log` |

RB-097 原日志的版本尾注明确记录上述实施及父提交，保留了各脚本的运行、退出码、断言和未验证标记。七个既有脚本均记录 `RESULT ... 0`。实机符号链接、真实映射盘以及真实浏览器交接仍保留日志注明的局限。辅助 WPF 重跑使用独立 Mutex 和管道，结果仅覆盖该夹具。M2 最终验收仍待完成。
