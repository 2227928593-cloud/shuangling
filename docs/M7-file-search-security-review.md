# M7 前置安全评审：白名单目录受控关键字检索（`search_text_files`）

> 评审日期：2026-12-20  
> 适用范围：霜铃 V2（`shuangling-python-v2`）新增第 12 个内置受控只读工具 `search_text_files`  
> 基准契约：[霜铃一期安全契约](agent-safety-contract.md) · [开发与交付指南](DEVELOPMENT.md)

---

## 1. 立项动机与能力边界

霜铃 V2 已具备基于 `file-roots.json` 白名单的「查看文件夹（`list_dir`）」与「读取文件（`read_text_file`）」能力，但在文档较多的本地目录内，用户只能逐层手动点选查找，无法直接定位包含特定关键字的文件与行号上下文。

本阶段在**不扩大白名单目录范围、不扩大出网数据披露、不引入跨进程新攻击面、不改动 Python 依赖与发布白名单**的前提下，新增纯 C# 本地受控只读工具 `search_text_files`：

- **技术路径选型**：纯 C# 内核句柄链实现（`src/Modules/Files/FileSearchEngine.cs` + `src/LocalFileHandles.cs` 句柄栈），不经由 Python IPC 或 MCP 传输文件路径、查询关键字或命中正文，符合宪法第 12 条「最小必要复杂度」。
- **正交最小权限**：`search_text_files` 拥有独立工具名与独立本地搜索窗口，不修改「查看文件夹」只列元数据（零文件内容读取）的既有边界；用户在搜索结果中点击「预览所选文件」时，必须走独立的 `read_text_file` 权限校验、句柄复查与 `TryPresent` 门禁（禁用 `read_text_file` 即禁止正文预览）。

---

## 2. 触发条件与入口隔离

| 维度 | 设计与边界 |
|---|---|
| 权限级别 | `ToolAccess.ReadOnly`，`CanReturnResultToModel = false` |
| 对话整句意图 | 仅精确匹配 `搜索文件`（允许末尾 `。`/`？`/`?`）打开本地搜索窗口 |
| 带尾缀输入拦截 | 若用户输入以 `搜索文件` 开头且附带路径、文件名或关键字（如 `搜索文件 密码`、`搜索文件 C:\secret`），本地直接拦截并提示改发纯指令后再在本地输入，**零模型请求、零文件访问** |
| 本地界面入口 | 对话页折叠区「更多操作 → 搜索白名单文件…」快捷按钮（不增加主按钮栏负担，不改动托盘/右键顶层 9 项与「任务监测」5 项菜单） |
| 模型在线提议约束 | 仅在开启搜索窗口且模型已配置时，经 `OutboundPolicy.ProposeToolAsync` 发送固定意图 `"搜索文件"` 与单项目录 `search_text_files`，仅接受空对象 `arguments: {}`；窗口内的选根、输入关键字、执行搜索、取消与命中预览均为纯本地独立请求，零模型交互 |

---

## 3. 威胁模型与纵深防御设计

| 编号 | 威胁场景 | 防御机制 |
|---|---|---|
| T-01 | **路径穿越 / 兄弟前缀逃逸**（`..\`、`root-old`、伪造绝对路径、ADS `file:stream`） | 仅接受 `FileRoots.LoadAsync()` 校验通过的本地固定卷绝对目录；遍历全程严禁调用 `.NET Directory.EnumerateFiles(..., AllDirectories)`，改为逐级调用 `LocalFileHandles` 验证组件名、`Volume`、128-bit `FileId` 与规范 `FinalPath`（`\\?\Volume{...}`）严格位于 `root.FinalPath\` 之下 |
| T-02 | **符号链接 / Junction / 挂载点逃逸** | 打开所有目录与文件均强制传入 `FILE_FLAG_BACKUP_SEMANTICS \| FILE_FLAG_OPEN_REPARSE_POINT`；枚举阶段跳过所有 `entry.Reparse == true` 项，打开后二次检查 `FileAttributeTagInfo`，绝不跟随任何目录联接、目录符号链接、文件符号链接或卷挂载点 |
| T-03 | **硬链接越界读取**（目录内存在指向目录外敏感文件的硬链接） | 每个文本文件在读取任何字节前必须通过 `LocalFileHandles.SingleLinkLength()` 校验 `NumberOfLinks == 1`；不满足时读取 `0` 字节并跳过（计入 `SkippedMultiLink`）；读完后在释放句柄前再次复核 `SingleLinkLength() == length` 防止读取期被追加硬链接或篡改 |
| T-04 | **TOCTOU 目录替换与配置回滚（U-012）** | ① 递归遍历使用 `LocalFileHandles` 祖先句柄链（`CaptureFrame` / `RestoreFrame`），全程持有从卷根到当前目录的父句柄（无 `FILE_SHARE_DELETE`）阻断扫描期目录重命名替换；② 搜索全程持有 `roots.OpenCurrentConfig(root)`，校验配置内容 `SHA-256` 与 `LocalFileHandles.Revision`（卷 + FileId + `FILE_BASIC_INFO.ChangeTime` + Length）；③ 发布结果到 UI 前经 `TryPublishSearch` 重开配置与根句柄再核验，即使外部恢复旧字节与 `LastWriteTimeUtc` 仍凭 `ChangeTime` 抑制展示 |
| T-05 | **ReDoS 与算法复杂度放大** | **禁用正则表达式**，仅支持纯字面量 `String.IndexOf`（默认 `OrdinalIgnoreCase`，可选 `Ordinal`）；关键字去首尾空白后限制 `1..120` 字符且禁止任何控制字符 |
| T-06 | **大目录 / 大文件 / 超长单行 DoS 与句柄耗尽** | 实施 8 项硬性资源限额（见第 4 节）；句柄链深度上限 `8`（恒定 `O(MaxDepth)` 内核句柄，进入与退出严格 `try/finally` 配对 `RestoreFrame`）；分块 16 KiB 读取并优先做首块二进制魔数与控制字符拒止；单次搜索硬超时 `10 秒` 并支持用户即时取消 |
| T-07 | **搜索结果泄漏至模型 / 历史 / 记忆 / 审计日志** | `CanReturnResultToModel = false`；不写入 `PersonaMemory.Turns` / `Notes` / `Topics`；`AgentAudit` 严格记录 6 个匿名字段（`time`/`tool`/`access`/`decision`/`result`/`requestId` 8 位短 ID），不含关键字、路径、文件名或命中行；发布到 UI 必须通过 `TryPublishSearch` + `agentTools.TryPresent` 锁内原子复查 |
| T-08 | **跨次结果 / 伪造匹配项提权预览** | `SearchResult.SelectMatch(match, ...)` 校验 `match` 必须属于当次 `Matches` 实例，且预览调用复用独立 `ToolIntent.ReadTextFile` 请求、`fileTools.TryPublish` 与 `agentTools.TryPresent` 完整门禁 |

---

## 4. 有界资源与可观测硬限额

任一限额触发时，引擎立即停止继续扫描并设置明确的局部截断提示（`Truncated = true`、`TruncatedReason`），不得静默吞掉或无限消耗 IO/CPU/内存：

| 限额项 | 常量名 | 固定上限 | 越限行为 |
|---|---|---:|---|
| 查询关键字长度 | `MaxQueryLength` | `120` 字符 | 前置拒绝（`InvalidArguments`），读取 0 字节 |
| 最大目录递归深度 | `MaxDepth` | `8` 级（根为 0） | 停止下钻更深子目录并标记截断 |
| 最大访问目录条目数 | `MaxEntriesVisited` | `2,000` 项 | 立即停止枚举与遍历并标记截断 |
| 最大扫描文本文件数 | `MaxFilesScanned` | `200` 个 | 立即停止扫描后续文件并标记截断 |
| 单文件最大体积 | `FileTools.MaxFileBytes` | `1 MiB` | 跳过该文件（读取 0 字节），`SkippedOversize++` |
| 单次搜索总读取字节 | `MaxTotalReadBytes` | `4 MiB` | 达预算立即停止扫描并标记截断 |
| 总命中条数上限 | `MaxMatches` | `100` 条 | 立即停止扫描并标记截断 |
| 单文件命中条数上限 | `MaxMatchesPerFile` | `10` 条 | 停止记录该文件后续命中，继续扫描其他文件 |
| 单条命中摘要长度 | `SnippetMaxChars` | `120` 字符 | 围绕命中位置安全截断（保护 UTF-16 代理对、折叠 `\t`、剔除控制字符） |
| 单次搜索硬超时 | UI `SearchTimeoutSeconds` | `10` 秒 | 触发 `CancellationToken` 中止并返回本地超时提示 |
| 支持扩展名白名单 | `FileTools.IsSupportedExtension` | `.txt .md .json .csv .log` | 其他扩展名不读取、不计入错误 |

---

## 5. 十二条宪法合规核对

1. **用户主权**：仅由用户显式发送「搜索文件」或点击「搜索白名单文件…」打开窗口，关键字与根目录完全由用户在本地选填；切根、重搜、点击取消、关窗、切换人格或全局急停可随时中断。
2. **模型不可信**：在线模式仅允许模型在单项只读目录内提议 `{"name":"search_text_files","arguments":{}}`；任何非空参数或跨工具提议一律拒绝。
3. **本地执行**：所有目录遍历、句柄校验、字面量匹配、摘要构造与预览均在本地 C# 执行。
4. **最小权限与跨步收窄**：`search_text_files`、`list_dir`、`read_text_file` 权限正交，可各自独立通过 `AgentTools.SetEnabled` 开关；预览命中结果单独检验 `read_text_file` 权限。
5. **显式授权**：只读查询无需写操作一次性 Grant，但必须通过本地显式意图、目录注册与每次执行的 `tryBegin` 复查。
6. **隐私默认拒绝**：结果零出网、零落盘、零进聊天历史或长期记忆；在线开窗提议前不读取根目录或正文。
7. **有界自治**：8 项确定性硬限额 + 10 秒超时 + 取消令牌，工具结果不触发任何自动续跑。
8. **多步权限红线**：搜索与预览均为用户手动触发的独立单步请求，无模型驱动自动串步。
9. **可控主动服务**：纯被动按需查询，不产生后台轮询或主动气泡打扰。
10. **可观测性与隐私**：保留既有 6 字段匿名审计契约，界面提供扫描数、跳过数与截断原因的本地可观测摘要。
11. **评测先于能力扩张**：必须完整通过 `FS-01`～`FS-14` 无头单元与隔离 WPF 回归及既有全套离线回归、双构建对照、三套留出集与发布包守卫后方可合入。
12. **最小必要复杂度**：零新增第三方依赖、零新增后台进程或 IPC 通道、零发布白名单扩项。

---

## 6. 隔离测试矩阵（`FS-01`～`FS-14`）

| 编号 | 验证类型 | 场景与验收判据 | 落点 |
|---|---|---|---|
| `FS-01` | 无头单元 | 多级子目录字面量检索（中/英文、UTF-8 BOM、大小写敏感切换、准确行号、单文件 10 条上限、代理对完整 120 字摘要） | `tests/FileToolTests.cs` |
| `FS-02` | 无头单元 | 参数与非法查询拒止（空/纯空白、超 120 字、含 `\r`/`\n`/`\0` 控制字符均拒止且读取 0 字节） | `tests/FileToolTests.cs` |
| `FS-03` | 无头单元 | 白名单扩展名与内容安全跳过（`.exe`/`.dat` 跳过、>1 MiB 跳过读 0 字节、二进制魔数/控制字符/坏 UTF-8 安全跳过且不中断同目录其他合法文件） | `tests/FileToolTests.cs` |
| `FS-04` | 无头单元 | 有界资源硬限额（`MaxDepth=8` 阻止第 9 层命中；`MaxEntriesVisited` / `MaxFilesScanned` / `MaxTotalReadBytes` / `MaxMatches` 触顶停止并设置 `Truncated` 与原因） | `tests/FileToolTests.cs` |
| `FS-05` | 无头单元 | 执行中取消令牌生效（探针在扫描中途触发取消，立即停止并返回 `Failed`） | `tests/FileToolTests.cs` |
| `FS-06` | 无头单元 | `SearchResult.SelectMatch` 防伪造（拒绝来自另一次搜索或手工构造的 `SearchMatch`） | `tests/FileToolTests.cs` |
| `FS-07` | 无头单元 | U-012 配置版本锁（搜索完成后改写 `file-roots.json` 再恢复原字节与 `LastWriteTimeUtc`，跨 25ms 后 `TryPublishSearch` 仍凭 `ChangeTime` 抑制展示） | `tests/FileToolTests.cs` |
| `FS-08` | 无头单元 | 模型零出网与提议边界（全 `ToolIntent` 反射验证 + `ModelBoundary` 确认仅发送固定意图、拒绝夹参、搜索零后续 HTTP、后续聊天不含搜索结果） | `tests/FileToolTests.cs` + `tests/PersonalityTests.cs` |
| `FS-09` | 隔离 WPF | 带尾缀指令 `搜索文件 秘密` 本地拦截不弹窗；纯 `搜索文件` 弹出独立搜索窗口且排除配置中的 junction 非法根 | `tests/test-file-search-wpf.ps1` |
| `FS-10` | 隔离 WPF | 真实目录 junction、真实外部硬链接（及允许时文件符号链接）全部跳过，结果列表与读取内容均零泄露 `OUTSIDE_SEARCH_MARKER` | `tests/test-file-search-wpf.ps1` |
| `FS-11` | 隔离 WPF | 选中命中项点击「预览所选文件」走 `read_text_file` 展示原文；单独禁用 `read_text_file` 后搜索仍可用但预览被拒绝 | `tests/test-file-search-wpf.ps1` |
| `FS-12` | 隔离 WPF | 搜索进行中（探针阻塞）切换根目录、点击「取消搜索」或关闭窗口，UI 不卡顿、旧工作线程立刻停止、旧结果不覆盖新界面 | `tests/test-file-search-wpf.ps1` |
| `FS-13` | 隔离 WPF | 搜索完成在展示回调前被外部替换根目录为 junction 或切换 `search_text_files` 启用版本，结果被 `TryPublishSearch` / `TryPresent` 彻底抑制且清空列表 | `tests/test-file-search-wpf.ps1` |
| `FS-14` | 隔离 WPF | `agent-audit.log` 严格保持 6 字段，不含任何查询关键字、相对路径、文件名或命中正文；且既有 `test-file-tools-wpf.ps1` 与 `test-ui-navigation.ps1` 零回退 | `tests/test-file-search-wpf.ps1` + `tests/test-v2.ps1` |
