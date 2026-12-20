# 霜铃 Personal Agent 开发交接报告

2026-12-20 · Windows x64 · 面向下一位开发者、Codex 或 AI Agent

## 当前交接（2026-12-20 午后 · M7 受控只读文件检索 + 截图直复/排版还原与 OCR 三大修复上线）

**接手入口：`D:\Codex_Work\霜铃personal_agent\shuangling-python-v2`。**  
在早间基线 `f26e4c8`（M0～M5、M6 B0～B5 与托管 CI Run `#17` 全绿）之上，2026-12-20 午后连续完成三项高质量交付并已切换至最新日常版 `19344EEC`：

### 接手速查（当前基线与运行状态）

| 维度 | 当前已核实状态 |
|---|---|
| Git 分支与同步 | 本轮提交后 `experiment/python-agent-v2`、`main` 与远端 `origin` 保持对齐；本机日常部署规则与脚本（`AGENTS.md`、`tools/deploy-daily.ps1`）留在本地私有排除，不上传 GitHub |
| 日常运行实例 | `dist/大肥龙桌宠-V2-19344EEC.exe`（完整 SHA-256 `19344EECD3F1EB0262A04D21069FEE7EBC382ADD13614526BF86B25B6ECE5CC1`，跨命令核实单实例存活 PID `29684`） |
| 开机登录自启 | 全系统仅 **1 个**启动项：`HKCU\Software\Microsoft\Windows\CurrentVersion\Run\大肥龙桌宠` → `"D:\Codex_Work\霜铃personal_agent\shuangling-python-v2\dist\大肥龙桌宠-V2-19344EEC.exe" --login`（回读一致） |
| `dist/` 保留清单 | 仅 4 项：`大肥龙桌宠-V2-19344EEC.exe`（当前日常版）、`大肥龙桌宠-V2-5C6A4153.exe`（最近 1 个回退备份）、`companion.json`（`ECCDBC50`）、`agent-audit.log`（`EB30F6F6`） |
| 关键操作红线 | ① 严禁删除 `../shuangling/`（共享 `.git` 对象库）；② 开发/构建/测试/打包严禁写入或清空 `dist/`；③ `-Live` 真实付费模型评测继续禁用 |

### 本轮已完成事项

1. **截图一键复制文字、OCR 版式还原与三大识别痛点修复**：
   - **截图选区一键直复文字**（[ScreenCapture.cs](../src/Modules/Capture/ScreenCapture.cs)、[CaptureFeatures.cs](../src/CaptureFeatures.cs)、[PinImageWindow.cs](../src/PinImageWindow.cs)）：截图操作条新增「复制全部文字」（`CaptureAction.CopyText` → `CopyCapturedTextAsync`），无需贴图即可离线识别并复制；
   - **OCR 版式保真拼接**（[LocalImageOcr.cs](../src/Modules/Capture/LocalImageOcr.cs)）：`JoinAll` / `JoinSelection` 支持行首多级缩进聚类对齐、空行保留、宽间距表格列对齐、`HasLeadingSpace` 词距保护（`HasLeadingSpace == false` 时不误插宽间距空格）与 `—`（`U+2014`）无空格拼接；
   - **两阶段水平无损 OCR 与三大痛点根治**（[local_ocr.py](../python/local_ocr.py)、[test_local_ocr.py](../python/test_local_ocr.py)、[PinOcrTests.cs](../tests/PinOcrTests.cs)、[test-pin-ocr-wpf.ps1](../tests/test-pin-ocr-wpf.ps1)）：
     - 将 `Det.limit_type` 由 `"min"`（`736`）改为 `"max"`（`1920`）并补单行紧框墨水兜底，彻底消除窄条连续大写字母（`ABCDEFGHIJKLMNOPQRSTUVWXYZ`、`QWERTYUIOP`、`OUTBOUND_POLICY` 等）被拉爆至 `5000+ px` 导致的 DBNet 失明；
     - 改为 `use_det=True, use_rec=False` 检框 → 同行重叠及墨水间隙合并（表格空白列保持分离）→ 轴对齐无损裁剪（窄框独立识别避免零填充污染、普通行底部自适应延伸包住 `_`）→ 批量 `recognize_txt` + `calc_word_boxes`，解决 `——` 变空格与下划线常量断裂；
     - 基于最外侧像素行笔画切口密度、行内峰值比值、完整参考行高与置信度，自动过滤上下边缘被裁切的残行与左右孤立半字碎片，同时 0px 紧贴完整单行/多行 0% 误杀。
2. **M7 方向 1 · 白名单目录受控关键字检索（`search_text_files`）**：
   - **前置安全评审与契约增补**：新增 [M7-file-search-security-review.md](M7-file-search-security-review.md)（8 类威胁模型、8 项有界限额、12 条宪法核对与 `FS-01`～`FS-14` 测试矩阵），同步更新 [agent-safety-contract.md](agent-safety-contract.md) 与 [DEVELOPMENT.md](DEVELOPMENT.md)；
   - **纯 C# 5.0 本地内核句柄链实现（零新增跨进程 IPC / Python 依赖 / 发布白名单变动）**：
     - [LocalFileHandles.cs](../src/LocalFileHandles.cs)：新增句柄栈 `Frame` / `CaptureFrame` / `RestoreFrame` / `PushChild`，保持 `O(MaxDepth)` 恒定内核句柄全程锁住祖先目录链防重解析点/TOCTOU 逃逸；
     - [FileSearchEngine.cs](../src/Modules/Files/FileSearchEngine.cs)：实现第 12 个内置只读工具 `search_text_files`（纯字面量禁正则、关键字 `1..120` 字禁控制字符、深度 `8` / 条目 `2000` / 文件 `200` / 单文件 `1 MiB` / 总读 `4 MiB` / 命中 `100` / 单文件 `10` / 代理对安全摘要 `120` 字、`TryPublish` `ChangeTime` 复查、防伪造 `SelectMatch`）；
     - [FileTools.cs](../src/FileTools.cs)、[AgentTools.cs](../src/AgentTools.cs)：复用白名单扩展名、二进制魔数与严格 UTF-8 解码，注册 `ToolMetadata.SearchTextFiles`（`CanReturnResultToModel = false`）；
     - [FileToolUi.cs](../src/FileToolUi.cs)、[PersonalityUi.cs](../src/PersonalityUi.cs)：新增精确意图「搜索文件」（带尾缀输入本地拦截）、独立受控搜索窗口 `ShowFileSearchWindow`（10 秒硬超时、取消/切根/关窗即时中止、选中命中走独立 `read_text_file` 权限复查预览）及「更多操作 → 搜索白名单文件…」入口，零改动原有 `ShowFileBrowser` 与托盘/右键顶层 9 项菜单。
3. **全量自动化验收与日常版切换**：
   - [TestBuild.ps1](../tests/TestBuild.ps1) 接入 `Files` 模块；[FileToolTests.cs](../tests/FileToolTests.cs) 补齐 `FS-01`～`FS-08` 无头单测与模型零出网边界；新增 [test-file-search-wpf.ps1](../tests/test-file-search-wpf.ps1)（`FS-09`～`FS-14`）并随 `test-file-tools-wpf.ps1` 接入 [test-v2.ps1](../tests/test-v2.ps1) `-Wpf`；
   - 已全绿通过：双构建（`csc` + `MSBuild Release`）与 `test-build-parity.ps1`（21 引用、10 资源完全一致）、`test-logic.ps1`、`test-personality.ps1`、`test-v2.ps1 -SkipWinOcr`（Run ID `5db7d975-3264-4349-99ab-92e3570a5a06`，Benchmark `100/100`，误报 `0/30`）、三套留出集 B/B2/B3（各 258 请求、预检 `9/9`、配对 `30/30`）、Python 单测 `22/22`、`test-pin-ocr.ps1`（含 GDI+ `ClearTypeGridFit` 破折号/边缘残行/连续大写与 WinOCR 兜底）、`test-release-package.ps1`，以及全套隔离 WPF（`test-ui-navigation`、`test-file-tools-wpf`、双构建版 `test-file-search-wpf`、M4/M5/安全缺口/提醒/Python/Codex 轮次 4 组/`test-pin-ocr-wpf`）；
   - 本机已单独配置迭代自动换新日常版规则与部署脚本（留在本地私有排除、未推至远端），已完成日常版上线 `19344EEC`。

### 尚未完成 / 下一步建议

1. **P0 · 日常实机体验与托管 CI 复核**：推送后核对 GitHub Actions `Windows offline replay` 全绿；日常使用 `19344EEC` 实测「搜索文件」与最新 `Alt+S` 截字体验（边缘残行过滤、破折号 `——` 与连续大写字母），随自然使用补齐 M4.7.4 Codex 失败/中断/勿扰样本。
2. **P1 · 后续演进候选（立项前由用户选定）**：
   - **方向 2a（工程架构深化）**：延续 M6-B4 模式，将 `src/` 顶层核心文件按领域分批迁入 `src/Modules/`（保持双构建对照与回退演练）；
   - **方向 2b（.NET 8 LTS 迁移可行性评估）**：调研 WinRT OCR / WPF / UIA / 单文件体积与启动耗时，不贸然切换；
   - **方向 3（记忆与上下文治理演进）**：在现有 M5 四层隔离基础上评估可控情景/语义记忆整理与本地检索评测（不扩大出网披露）；
   - **扩展更多受控只读能力**：按需评估新增本地只读工具或只读 MCP（先写安全评审再编码）。
3. **P2 · 长期按需**：托管 CI Node 24 Action 升级消除弃用提示；`-Live` 真实付费模型评测继续保持关闭直至用户明确新预算与单独授权。

---

## 历史交接（2026-12-20 早 · M6 B0～B5 与托管 CI 全绿收口）

**接手入口：`D:\Codex_Work\霜铃personal_agent\shuangling-python-v2`。**  
霜铃是 C# WPF 桌宠，负责交互、本地工具、权限审批与执行验证；Python 负责可选规划、本地 MCP、离线 RapidOCR 和 Codex 轮次探针。截至 2026-12-20，原定 **M0～M5 主线、贴图与坐窗功能、M6 B0～B5 工程化收口、以及 GitHub Actions 托管 `windows-2022` CI 首次全绿验收** 均已完成。

### 接手速查（当前基线与运行状态）

| 维度 | 当前已核实状态 |
|---|---|
| Git 分支与同步 | `experiment/python-agent-v2`、`main` 与远端 `origin` 已对齐至 `3f9e8b7`（本交接文档更新前），工作区干净 |
| 日常运行实例 | `dist/大肥龙桌宠-V2-00C99469.exe`（完整 SHA-256 `00C994692B49DFA9367BA50C3164445365783FA8D5B7F654F514592C6D1098A8`） |
| 开机登录自启 | 全系统仅 **1 个**启动项：`HKCU\Software\Microsoft\Windows\CurrentVersion\Run\大肥龙桌宠` → `"D:\Codex_Work\霜铃personal_agent\shuangling-python-v2\dist\大肥龙桌宠-V2-00C99469.exe" --login`；2026-12-20 早自然登录实测单实例拉起（PID `11400`，无旧版残留） |
| `dist/` 保留清单 | 仅剩 4 个文件：`大肥龙桌宠-V2-00C99469.exe`（日常版）、`大肥龙桌宠-V2-BA3AD653.exe`（最近 1 个回退备份）、`companion.json`、`agent-audit.log` |
| 托管 CI 实跑 | `Windows offline replay` Run `#17`（ID `50571342836`，提交 `71a1dc6`）**13/13 步骤全绿通过**（`2m 23s`，0 错误，工件 `offline-scores` `35.5 KB`） |
| 关键操作红线 | ① `shuangling-python-v2` 是挂在 `../shuangling/.git` 下的 Git worktree，**严禁删除 `../shuangling/`**；② 开发构建、测试与打包**严禁写入、清空或覆盖 `dist/`**；③ 详细版本区分与命令见 [开发与交付指南](DEVELOPMENT.md) |

---

### 一、现阶段干了什么

#### 1. 核心产品与安全主线（M0～M5 + 桌宠实用增强，均已合入 `main`）
- **Agent 运行时与安全治理（M0～M5）**：完成出网闸门、可靠本地提醒（M2）、统一任务生命周期/执行验证/中断恢复（M3）、限定本地读写与专注串联（M4）、以及四层记忆隔离/撤销授权/清空对话历史（M5，详见 [M5.md](learning/M5.md)）和安全契约 P1 缺口补测（`F-001`～`F-004`、`U-009`～`U-012`）。
- **本地 Codex 任务监测（M4.6 / M4.7）**：支持窗口 UIA 监测与只读本机 SQLite 轮次监测（[codex_turn_probe.py](../tools/codex_turn_probe.py)），已完成 30 分钟稳定性与 5/5 自然结束提醒实测（均值 4.04 秒）。
- **纯净截图贴图与本地离线 OCR（`Alt+S`）**：完成 1:1 点对点无遮挡贴图（无悬浮按钮条）、静默后台 RapidOCR PP-OCRv6（`WindowsLocalImageOcr` 兜底）、默认直接划词选字、以及右键「发到聊天框草稿 / 填入明日待办预览」受控本地联动（零自动出网、确认前零写盘）。
- **「坐到窗口边缘」选窗与最大化放置修复（`10db01a`，已上线日常版 `00C99469`）**：修复点菜单后未继续等待选窗的问题，改为 10 秒内左键点选任意目标窗口（含点击窗口内子控件通过 `GetAncestor` 归属顶层窗口），最大化窗口外侧放不下时改坐底边内侧，并补齐自动化断言于 [test-ui-navigation.ps1](../tests/test-ui-navigation.ps1)。

#### 2. M6 B0～B5 工程化体系建设（`10db01a`、`ce2ddfa`）
| 阶段 | 已落地的工程能力 | 详细记录 |
|---|---|---|
| **B0 / B1** | 建立回归基线；开发构建（`artifacts/`）、测试程序与报告（`artifacts/tests/<RunId>/`、`artifacts/reports/<RunId>/`）与日常个人目录（`dist/`）彻底隔离 | [M6-B0-B1.md](M6-B0-B1.md) |
| **B2** | 新增标准工程 [Shuangling.sln](../Shuangling.sln) 与 [Shuangling.Desktop.csproj](../src/Shuangling.Desktop.csproj)（.NET Framework 4.8），保留默认 `csc` 同时通过 `-MSBuild` 双构建契约对照 | [M6-B2.md](M6-B2.md) |
| **B3** | 新增 [RuntimePaths.cs](../src/Modules/Infrastructure/RuntimePaths.cs) 固定 EXE/数据目录与 Python worker 定位（禁止向上搜索与穿过重解析点）；新增 [requirements.in](../python/requirements.in)（8 项直接 / 76 项锁定）与只读检查 [check_environment.py](../python/check_environment.py) | [M6-B3.md](M6-B3.md) |
| **B4** | 统一构建与测试编译清单（[BuildInputs.ps1](../src/BuildInputs.ps1)、[TestBuild.ps1](../tests/TestBuild.ps1)），新增无需 Python/WPF 的独立逻辑测试入口 [test-logic.ps1](../tests/test-logic.ps1)，将 `Capture`、`CodexWatch`、`Infrastructure` 迁入 `src/Modules/` 并完成三组回退演练 | [M6-B4.md](M6-B4.md) |
| **B5** | `test-v2.ps1` 支持 `-RunId`；[test-build-parity.ps1](../tests/test-build-parity.ps1) 兼容 PS 5.1 & 7+；新增受控发布打包脚本 [prepare-release.ps1](../tools/prepare-release.ps1)（15 项白名单 + `BUILD_METADATA.json` + `SHA256SUMS.txt` + 禁入项审计 + `dist/` 拒写）及守卫测试 [test-release-package.ps1](../tests/test-release-package.ps1)；新增 [summarize-ci.ps1](../tools/summarize-ci.ps1)、[DEVELOPMENT.md](DEVELOPMENT.md) 并升级 [offline.yml](../.github/workflows/offline.yml)，在 226 文件干净源码副本中完成全链路复现（Run ID `2f55922a-f23c-47e0-8c4a-6d6a16b31dbf`，`2m 11s`，Benchmark `100/100`） | [M6-B5.md](M6-B5.md) |

#### 3. 托管 CI 首次全绿与跨环境真实缺陷修复（`b156535`～`71a1dc6`）
推送触发 GitHub Actions `windows-2022` 托管 runner 后，连带排查并修复了 4 项本机中文非 Targeting Pack 环境下未暴露的真实问题，最终在 **Run `#17`**（https://github.com/2227928593-cloud/shuangling/actions/runs/50571342836 ，提交 `71a1dc6`）实现 **13/13 步骤首次全绿通过**：
1. **UTF-8 控制台（cp65001）stdin BOM 缺陷（`3d0907d`）**：.NET Framework 4.8 在 cp65001 下 `Process.Start()` 会往重定向 stdin 写入前置 `\uFEFF`，导致 RapidOCR 与 Codex 轮次探针解析失败；已将 [LocalImageOcr.cs](../src/Modules/Capture/LocalImageOcr.cs) 与 [CodexTurnUi.cs](../src/CodexTurnUi.cs) 改为 `BaseStream` 无 BOM 写入，并在 [local_ocr.py](../python/local_ocr.py) 与 [codex_turn_probe.py](../tools/codex_turn_probe.py) 剥离前置 `\uFEFF`（本地 `chcp 65001` 下全套 `test-v2.ps1 -SkipWinOcr` 与 `test-codex-turn-wpf.ps1` 实测通过）。
2. **Windows Server 15.625 ms NTFS `ChangeTime` 刻度竞态（`54604f2`）**：在 [LaunchPresetTests.cs](../tests/LaunchPresetTests.cs) 与 [FileToolTests.cs](../tests/FileToolTests.cs) 的 3 处 `U-012` 用例前补充 `Thread.Sleep(25)` 跨越粗粒度时钟刻度。
3. **.NET Framework 4.8 Targeting Pack 兼容与单 EXE 契约一致（`d686082`、`71a1dc6`）**：[Shuangling.Desktop.csproj](../src/Shuangling.Desktop.csproj) 条件隔离 Facade 引用消除 `CS1703`/`MSB3247`，并将 `System.Net.Http` 固定绑定至收件箱 `4.0.0.0`（避免无 `app.config` 时漂移到 `4.2.0.0`）；[test-build-parity.ps1](../tests/test-build-parity.ps1) 改用确定性 RGBA 像素哈希替代受 GDI 填充字节波动的 `Icon.Save()`。
4. **字体回退与单行 CI 诊断（`b156535`、`2e36118`、`8bcbd77`、`14b8e41`）**：完善 [test_local_ocr.py](../python/test_local_ocr.py) 与 [PinOcrTests.cs](../tests/PinOcrTests.cs) 无中文字体回退，并让工作流与构建/测试脚本透传单行错误注解。

#### 4. 日常运行环境收口
- 将日常版切换为 `dist/大肥龙桌宠-V2-00C99469.exe`，核查全系统启动项（注册表 Run/RunOnce、HKLM/WOW6432Node、Startup 文件夹、计划任务）确认**仅 1 个生效启动项**，且自然登录实测单实例拉起。
- 清理 `dist/` 历史测试残留与更早的 5 个旧回退 EXE，净释放 **29.3 MB**，保留当前版 `00C99469`、最近回退版 `BA3AD653` 及个人配置。

---

### 二、还没干什么（当前未完成 / 未验证 / 暂缓项）

1. **日常运行 EXE 尚未包含 `3d0907d` 的 cp65001 修复**
   - 当前日常运行的 `dist/大肥龙桌宠-V2-00C99469.exe` 构建于 `10db01a`（在 `3d0907d` 之前）。在当前中文 GBK 系统下使用不受影响，但若未来开启 Windows 全局 UTF-8（cp65001）区域设置，需基于 `main` 最新代码重新构建并替换日常 EXE。
2. **日常实机体验与自然运行样本仍有欠项**
   - `00C99469` 的 `Alt+S` 纯净贴图/划词/右键受控联动及「坐到窗口边缘」选窗放置，待日常桌面持续使用反馈细节体验；
   - Codex 本地轮次监测（M4.7.4）仍缺自然发生的**失败样本（0/5）**、**中断样本（0/3）**及**勿扰期间任务自然结束**样本（不人为造错或额外耗模型）；审批提醒因本机 SQLite 无可信轮次级信号，继续保持关闭。
3. **托管 CI 与交互桌面边界未合拢项**
   - 托管 CI（`windows-2022`）仅覆盖非 WPF 构建、对照、评测与打包；全套隔离 WPF（`test-v2.ps1 -Wpf`）、Windows 内置 OCR 中文语言包兜底、多屏 DPI/高对比度肉眼核对与真实系统睡眠/音频仍依赖本机交互桌面执行（最近一次全套 `-Wpf` 复验在 `10db01a`，Run ID `70f52f75-7eca-4cb2-842c-5fa988adfd63`；若后续改 UI 代码需补跑）。
   - GitHub Actions 当前有 1 条 Node.js 20 弃用平台告警（`actions/checkout@v4`、`setup-python@v5`、`upload-artifact@v4` 已被平台自动切至 Node 24 运行），暂未升级 action 大版本；且未登录查看页面时 Run Summary 未展示 Job Summary 块（`ci-summary.md` 已随 `offline-scores` 工件正常上传）。
4. **环境/权限受限未验项**
   - `U-005`～`U-008` 中的真实文件/可执行程序符号链接与真实映射盘仍缺实测（硬链接与目录联接已实测通过）；
   - 传统 .NET Framework 路径长度限制（深目录 > 260 字符曾触发 `PathTooLongException`），工作与测试目录需保持较短路径。
5. **明确暂停或尚未立项的能力**
   - **真实付费模型评测暂停**：历史 B 方案 32,768 Token 预留未结算，`-Live` 开关保持禁用；未获用户明确新预算与单独授权前不得触发真实模型评测。
   - **后续产品/架构演进尚未立项**：包括新增受控只读工具（如白名单目录关键字检索或更多本地只读 MCP）、将 `src/` 顶层其余 70+ 个文件按领域迁入 `src/Modules/`、.NET 8 LTS 迁移评估、情景/语义/程序性长期记忆体系、以及 Browser/Office/多 Agent 能力。

---

### 三、之后准备干什么（优先级路线与接手建议）

#### P0 · 近期轻量收口（按需触发）
1. **日常体验观察与快速修缮**：继续在 `00C99469` 上日常使用 `Alt+S` 贴图联动和「坐到窗口边缘」；若发现交互微调点，或希望让日常版同步包含 `3d0907d`（cp65001 stdin 修复），基于最新 `main` 跑完 `tests/test-v2.ps1 -Wpf` 后构建新版本化 EXE 替换日常版并保留 `00C99469` 作回退。
2. **随自然使用补齐 M4.7.4 样本**：日常使用 Codex 若自然出现失败、中断或勿扰期完成，按取证脚本记录匿名延迟与提醒次数。

#### P1 · 下一阶段主线候选（立项前需用户选定方向）
1. **方向 1 · 新增受控只读能力（推荐产品演进）**
   - 优先考虑在现有 `file-roots.json` 白名单与零出网边界内新增高价值本地只读工具（例如**白名单目录关键字检索**或**新的只读本地 MCP 服务**）；
   - **硬性前置**：动手编码前必须先写安全评审（明确触发条件、允许读取范围、取消方式、防越权/防注入边界与隔离测试矩阵）。
2. **方向 2 · 工程架构深化**
   - 延续 M6-B4 模式，将 `src/` 顶层剩余核心文件按领域（如 `Agent/`、`Memory/`、`Companion/`、`Todo/`、`UI/`）分批迁入 `src/Modules/`，每批保留回退验证与双构建对照；
   - 或先做 **.NET 8 / LTS 迁移可行性评估**（重点核查 WinRT OCR、WPF/WinForms 互操作、UIA 兼容性及单文件发布体积与启动耗时，不贸然切换）。
3. **方向 3 · 记忆与上下文治理演进**
   - 按 [架构评审报告](shuangling_architecture_review.md) 第 4 阶段，在现有 M5 四层隔离与撤销边界基础上，评估可控的情景/语义记忆整理、过期策略与本地检索质量评测（默认不扩大模型出网披露）。

#### P2 · 长期与按需事项
- **CI 维护**：后续确认新版官方 GitHub Actions（原生 Node 24）稳定后，择机升级 `offline.yml` 中的 action 版本消除平台告警。
- **真实模型评测恢复**：仅在用户明确新预算、历史 32,768 Token 预留口径并单独授权后重启。

#### 接手最小复验命令（在 `shuangling-python-v2` 根目录）
Windows PowerShell 5.1 若受 ExecutionPolicy 限制，给 `.ps1` 加上 `powershell.exe -NoProfile -ExecutionPolicy Bypass -File`：

```powershell
# 1. 快速独立逻辑校验（无需 Python/WPF）
./tests/test-logic.ps1

# 2. 环境与双构建契约对照
./.venv/Scripts/python.exe -I -B python/check_environment.py
./build.ps1
./build.ps1 -MSBuild
./tests/test-build-parity.ps1 -LegacyExe ./artifacts/大肥龙桌宠.exe -ProjectExe ./artifacts-msbuild-Release/大肥龙桌宠.exe

# 3. 交互桌面全量离线 + 隔离 WPF 回归（不触碰 dist/）
./tests/test-v2.ps1 -Wpf

# 4. 受控发布包白名单与 SHA-256 守卫测试
./tests/test-release-package.ps1
```

> 下方历史交接记录保留作审计与追溯档案；若与本节存在口径差异，一律以本节为准。

## 历史交接 · 2026-12-19（BA3AD653 上线时的状态）

### 1. 现阶段做了什么

2026-12-18～12-19 在 `shuangling-python-v2`（分支 `experiment/python-agent-v2`，现已与本地 `main` 合并对齐）连续完成 8 项交付，并在本次交接一并推送至 GitHub `origin`：

1. **工作区保全与版本收口（`9c168b2`）**：在 `.gitignore` 追加屏蔽 `multi-test-*/`，将原 124 条未提交/未跟踪的 M3～M4.7 研发源码、测试与文档全部纳入 Git 版本追踪（不含 `dist/`、临时测试目录或个人配置）。
2. **安全契约 P1 缺口核查与补测（`d1ba9e5`）**：源码核实 `F-001`～`F-004` 均已存在实现，补齐隔离 WPF 测试 [test-safety-gaps-wpf.ps1](../tests/test-safety-gaps-wpf.ps1)（`F-001` / `U-009` 与 `F-002`）、[TodoTests.cs](../tests/TodoTests.cs)（`U-011` 全写操作发布前失效及全新 `AgentAudit` 队满回调）、[LaunchPresetTests.cs](../tests/LaunchPresetTests.cs) 与 [FileToolTests.cs](../tests/FileToolTests.cs)（`U-012` 恢复原字节及 `LastWriteTimeUtc` 后仍凭 `ChangeTime` 拒绝）。
3. **M5 记忆治理完整实施与自动化验收（`2964465`，详见 [M5.md](learning/M5.md)）**：实现 `M5-G1`（`volatile` `AllowPythonNotes` + `PlanningGateway` 动态复核 + `OutboundPolicy` 锁内拦截）、`M5-G2`（`ClearChatHistory` 清空当前人格对话历史及失败回滚）、`M5-G3`（四层边界与不可追回披露），新增 `M5-01`～`M5-08` 全套测试（[test-m5-memory-wpf.ps1](../tests/test-m5-memory-wpf.ps1) 等）。
4. **快捷键截图（`Alt+S`）+ 桌面可拖动置顶贴图 + 本地离线图上划词 OCR（`542e79d`）**：实现 [LocalImageOcr.cs](../src/Modules/Capture/LocalImageOcr.cs)、[ScreenCapture.cs](../src/Modules/Capture/ScreenCapture.cs)、[PinImageWindow.cs](../src/PinImageWindow.cs) 与 [CaptureFeatures.cs](../src/CaptureFeatures.cs)，新增 [test-pin-ocr.ps1](../tests/test-pin-ocr.ps1) 与 [test-pin-ocr-wpf.ps1](../tests/test-pin-ocr-wpf.ps1)。
5. **截图贴图清晰度修复 + 去模式化默认直接选字 + 本地离线 RapidOCR 升级（本轮交付）**：
   - **清晰度与 DPI 修复**：在 [ShuanglingDesktop.cs](../src/ShuanglingDesktop.cs) `Main` 启用 Per-Monitor V2 DPI 感知；[ScreenCapture.cs](../src/Modules/Capture/ScreenCapture.cs) 改用 `PixelFormats.Bgr32` 内存直拷消除透明窗口混底发灰；[PinImageWindow.cs](../src/PinImageWindow.cs) 将 `DropShadowEffect` 拆分到独立底层兄弟容器 `shadowBorder`，改为 `1px` 整数边框、`UseLayoutRounding` + `SnapsToDevicePixels`、且 `1:1` 缩放时使用 `BitmapScalingMode.NearestNeighbor` 点对点直出。
   - **默认直接可选字，无需模式开关**：移除「贴图并识字」、「选字」按钮、`T` 快捷键模式切换与未选中底框；贴图打开后后台静默识字，悬停文字自动变为 `IBeam` 直接左键拖选（双击选中整行）、悬停空白/四周 `6px` 抓手边缘/按 `Alt` 直接拖动移动窗口、`Esc` 优先清空选区再关闭、`Ctrl+C` 有选字复制文字/无选字复制图片。
   - **高精度本地离线 OCR**：在 `.venv` 安装 `rapidocr==3.10.1`（内置离线 PP-OCRv6 ONNX 模型，100% 断网可运行），新增常驻本地 worker [local_ocr.py](../python/local_ocr.py)（含 2x 小图放大、边缘自适应留白、词距映射与行分组排序）及单测 [test_local_ocr.py](../python/test_local_ocr.py)；[LocalImageOcr.cs](../src/Modules/Capture/LocalImageOcr.cs) 新增 `RapidOcrLocalImageOcr` + `HybridLocalImageOcr`（保留暗底反色与双语交叉择优后的 `WindowsLocalImageOcr` 作零依赖兜底）。
6. **贴图纯净无悬浮条方案 A 与 `ABDE522E` 发布上线（2026-12-19）**：按用户反馈在 [PinImageWindow.cs](../src/PinImageWindow.cs) 移除图片右上角悬浮按钮条（`OverlayButtonCount == 0` 零遮挡），补充中键单击关闭与 `P` 键切换置顶；[test-pin-ocr-wpf.ps1](../tests/test-pin-ocr-wpf.ps1) 新增零遮挡断言。编译 `dist\大肥龙桌宠-V2-ABDE522E.exe`（完整 SHA-256 `ABDE522E4B07CD41CEE4B7C0C3B53922AF7738713CF5CF64C04557D713F6A778`），关闭旧 `FE264BB0` 并通过桌面 Shell 持久启动新版单实例（PID `35080`），已更新 `HKCU\Software\Microsoft\Windows\CurrentVersion\Run\大肥龙桌宠` 为该新版 `--login` 命令并回读一致。
7. **M6 方向 A 本地联动 + 回归/CI 收口 + 文档对齐 + 本地 `main` 合并（`782ce11`、`11c1fb6`、`6f2b6b6`、`016c433`）**：
   - **贴图 OCR × 霜铃受控本地联动（`782ce11`）**：在 [LocalImageOcr.cs](../src/Modules/Capture/LocalImageOcr.cs) 新增 `FormatForChatDraft` / `FormatForTodoTitle`（安全截断与多行空白折叠，保护 UTF-16 代理对）；[PinImageWindow.cs](../src/PinImageWindow.cs) 右键菜单新增「发选中/全部文字到聊天框」与「选字/全部文字填入明日待办…」（保持 `OverlayButtonCount == 0` 零悬浮遮挡）；[CaptureFeatures.cs](../src/CaptureFeatures.cs) 接入 `ReceivePinTextToChat`（仅追加填入本地输入框草稿，零自动出网、零写对话/笔记）与 `ReceivePinTextToTodo`（`allowModel: false` 强制纯本地待办预览，确认前零写 `todos.json`）。[test-pin-ocr-wpf.ps1](../tests/test-pin-ocr-wpf.ps1) 补齐受控联动 WPF 边界验证（使用 `DispatcherTimer` + `Dispatcher.PushFrame` 驱动模态 `ShowDialog()`）。
   - **一键隔离回归与离线 CI 收口（`11c1fb6`）**：为 `test-ui-navigation.ps1`、`test-read-tools-wpf.ps1`、`test-python-wpf.ps1` 补齐向后兼容的 `-Exe` 参数；升级 [test-v2.ps1](../tests/test-v2.ps1) 默认使用 `build.ps1 -OutFile` 临时隔离构建，补齐 Codex 轮次探针、窗口监测、Pin/OCR 与全套 M5/安全缺口/UI 导航/Codex 轮次 4 组（独立 STA 进程隔离）/Pin-OCR 隔离 WPF 测试；修复 [test-agent-loop.ps1](../tests/test-agent-loop.ps1) 在 Windows PowerShell 5.1 读取 UTF-8 JSON 与顶层数组展平的兼容问题；[.github/workflows/offline.yml](../.github/workflows/offline.yml) 同步改为 `./tests/test-v2.ps1 -SkipWinOcr`。
   - **文档对齐与 `main` 合入（`6f2b6b6`、`016c433`）**：更新 [README.md](../README.md)、[V2_RUNTIME.md](V2_RUNTIME.md) 与本交接文档；安全合并 `main`（`f3a85ed`），完整保留 [regression-baseline.md](regression-baseline.md) 第 6 节（`RB-084`～`RB-097` M2 R4 证据）与 `README.md` 便携版链接说明，6 个预期 M2 冲突文件全部保留 V2 最新源码（零回退），并将本地 `main` 快进对齐至已验证的合并提交。
8. **`BA3AD653` 构建发布、开机自启切换与双分支推送（2026-12-19）**：从 `016c433` 隔离构建 `dist\大肥龙桌宠-V2-BA3AD653.exe`（完整 SHA-256 `BA3AD653E51A0EB3F4CFB09E7230F916A025FE5FA147371D96D3B39E759CAAD2`），通过 `test-pin-ocr-wpf.ps1` 冒烟；优雅关闭旧 `ABDE522E`（PID `3920`），经桌面 Shell 持久启动新版单实例（跨命令核实存活 PID `6640`），并更新 `HKCU\Software\Microsoft\Windows\CurrentVersion\Run\大肥龙桌宠` 为该新版 `--login` 命令回读一致；同步将 `experiment/python-agent-v2` 与 `main` 推送至 GitHub `origin`。

### 2. 做到什么地步

| 维度 | 当前已核实状态 |
|---|---|
| 代码与 Git 状态 | `experiment/python-agent-v2` 与 `main` 已在 `016c433` 合拢同步（本交接提交后两分支继续对齐并推送 `origin`），工作区干净（0 条未提交改动） |
| 当前运行与自启动 | `shuangling-python-v2\dist\大肥龙桌宠-V2-BA3AD653.exe`（完整 SHA-256 `BA3AD653E51A0EB3F4CFB09E7230F916A025FE5FA147371D96D3B39E759CAAD2`，跨命令核实存活 PID `6640`），已设为唯一登录自启项；`dist\` 个人配置保留完好；旧版 `ABDE522E`、`FE264BB0`、`2F2152AB`、`5B97AB76` 保留于磁盘作回退 |
| 离线自动化回归 | **合并后全量 `tests\test-v2.ps1 -Wpf` 退出码 `0`（耗时 2m28s）**：`pip check`（0 冲突）、Python 单测（18/18）、`test_codex_turn_probe.py`（11/11）、`test-codex-watch.ps1 -Window`、`test-pin-ocr.ps1`（含联动格式、RapidOCR 与 Windows OCR 兜底）、`test-personality.ps1`、`test-todo.ps1`、`test-reminders.ps1`、`test-agent-loop.ps1 -PythonPlanner`、`AgentLoopTests.exe --v2`、`-Evaluate -MultiStep`、`-M3`（60/60）、`-Benchmark`（100/100，误报 0/30），以及全套隔离 WPF（M4/`-M4Restart`、读写工具、Python、提醒 RB-084～095、M5-01～08、安全缺口 F-001/U-009 与 F-002、Codex 轮次 4 组、UI 导航 3 组、`test-pin-ocr-wpf.ps1` 纯净零遮挡 + RapidOCR + 受控聊天/待办联动）；合并前 **留出集 B / B2 / B3** 均全过（各 258 次模拟请求，预检 9/9，三路配对 30/30） |
| 人工验收口径 | 用户已于 2026-12-18 晚明确指示跳过新版 UI 第 3、4 组人工复核与 M5 设计稿人工审阅，按自动化回归默认放行（不虚构人工操作记录；14:00 暂停前实际进度第 1、2 组已通过） |

### 3. 还差什么

1. **新功能实机手测**：`BA3AD653` 的 `Alt+S` 框选贴图纯净无遮挡体验、文字直接划选 vs 空白/边缘拖动、中键关闭、`P` 键切换置顶，以及右键「发到聊天框 / 填入明日待办…」受控本地联动，待用户在日常桌面体验确认。
2. **自然登录验证**：新的 `Run` 启动项（`BA3AD653 --login`）已回读生效，尚未经过一次真实 Windows 重启/注销重新登录核对单实例与问候。
3. **M4.7.4 真实自然样本与审批信号**：本地 Codex 轮次监测已完成 30 分钟稳定性与自然结束 `5/5`（均在 6 秒内，均值 4.04 秒），仍缺自然发生的**失败 5 次（0/5）**、**中断 3 次（0/3）**及**勿扰期间任务自然结束**的实机样本；审批提醒因本机 SQLite 无可信轮次级信号，继续保持关闭。
4. **环境/权限受限未验项**：`U-005`～`U-008`（真实映射盘与真实文件符号链接/junction，沙箱内创建测试 junction 报 `Access is denied` 保持未验）；真实 Windows 高对比度与系统多档 DPI 缩放外观肉眼复核；正式 M2 的真实睡眠/休眠与音频实听。
5. **真实模型评测**：真实付费模型评测仍暂停（历史 B 方案 32,768 Token 预留未结算）。

### 4. 下一步是什么

1. **P0 · 日常实机体验与快速修缮**：用户在当前运行的 `BA3AD653`（PID `6640`）上实测 `Alt+S` 纯净贴图、直接划选与右键「发到聊天框 / 填入明日待办…」受控联动；如有细节微调需求，基于 `main` / `experiment/python-agent-v2` 做最小修复。
2. **P0 · 下次自然登录核对**：下次重启/重新登录 Windows 后，确认仅运行 1 个 `大肥龙桌宠-V2-BA3AD653.exe` 实例，无旧版残留。
3. **P1 · 随自然使用补齐 M4.7.4 样本**：日常使用 Codex 若自然出现失败、中断或勿扰期完成，按取证脚本记录匿名延迟与提醒次数（不额外请求模型、不人为造错）。
4. **P2 · 后续演进候选**：
   - **架构/能力方向**：评估 `src/` 标准化 `.csproj` 与新增受控只读工具（如白名单目录关键字检索或更多只读 MCP），均须先写安全评审再动手；
   - **真实评测方向**：若需恢复真实模型评测（`U-001`～`U-004` / B 方案），须先由用户明确新预算、旧 32,768 Token 预留口径与单独授权。

### 接手时先核对版本与回退

项目根目录为 `D:\Codex_Work\霜铃personal_agent`，下列路径均相对此目录。`experiment/python-agent-v2` 与 `main` 已合并同步（工作区干净）。

| 用途 | 核实结果 | 操作边界 |
|---|---|---|
| 开发 | `shuangling-python-v2` | 在此保留源码和测试。原版 `shuangling` 存放共享 `.git` 对象库，勿删。`M47-baseline-20261218` 与 `M47-candidate` 已完成清理 |
| 当前运行 | `shuangling-python-v2\dist\大肥龙桌宠-V2-BA3AD653.exe`，SHA-256 前缀 `BA3AD653`（完整 `BA3AD653E51A0EB3F4CFB09E7230F916A025FE5FA147371D96D3B39E759CAAD2`），PID `6640` | 2026-12-19 构建并启动新版（含纯净无悬浮条、1:1 清晰贴图、去模式直接选字、本地 PP-OCRv6 RapidOCR 与受控聊天/待办本地联动），直接读写 `dist` 个人配置，`.venv`、`python` 与 `tools` 位于上一级目录 |
| 登录启动 | `"D:\Codex_Work\霜铃personal_agent\shuangling-python-v2\dist\大肥龙桌宠-V2-BA3AD653.exe" --login`，哈希前缀 `BA3AD653` | 已替换 `HKCU\Software\Microsoft\Windows\CurrentVersion\Run\大肥龙桌宠` 并回读一致，StartupApproved 未禁用，启动文件夹无旧快捷方式；原 `ABDE522E`、`FE264BB0`、`2F2152AB`、`5B97AB76` 文件保留作回退备份 |

如需回退旧版，先从托盘退出当前 `BA3AD653`，再恢复 `"D:\Codex_Work\霜铃personal_agent\shuangling-python-v2\dist\大肥龙桌宠-V2-ABDE522E.exe" --login`（或更早的 `FE264BB0` / `2F2152AB` / `5B97AB76`）。日常 `dist` 含个人数据，勿清空、覆盖、复制到测试目录或随源码发布。所有构建与回归测试须使用 `tests/test-v2.ps1` 或 `build.ps1 -OutFile` 另建隔离目录，勿覆盖正在运行的程序。

### 工作区目录、版本分布与清理结果（2026-12-18 23:55 已完成第 3 类清理）

> [!CAUTION]
> **Git Worktree 关键红线**：`shuangling-python-v2`（分支 `experiment/python-agent-v2`）是挂在 `shuangling\.git\worktrees\shuangling` 下的 Git worktree，真正的 `.git` 对象库保存在 `shuangling\.git\`（`shuangling` 自身处于 `feat/desktop-perception` `9f6e66c`，且含 19 项旧未提交改动）。**严禁直接删除 `shuangling/` 目录**，否则会导致 `shuangling-python-v2` 失去整个 Git 仓库与历史提交。全部本地 Git 分支（`experiment/python-agent-v2`、`feat/desktop-perception`、`feat/personal-agent-mvp`、`fix/bug1-drag-followup`、`fix/bug1-visible-docking`、`main`）均保存在 `shuangling\.git` 中；`experiment/python-agent-v2` 与 `main`（`f3a85ed`）均已同步推送至 GitHub `origin`。

已完成第 3 类冗余测试与历史副本清理：工作区总占用由 **1,448.73 MB** 降至 **579.33 MB**（净释放 **869.4 MB**），清理前后保留清单如下：

1. **已保留的核心目录与程序**
   - `shuangling-python-v2\`（464 MB）：源码、`.venv\`、脚本、测试、文档与 `dist\`（仅保留 `大肥龙桌宠-V2-FE264BB0.exe`、`2F2152AB`、`5B97AB76`、无版本号 `大肥龙桌宠.exe`、`companion.json`、`agent-audit.log`）。
   - `shuangling\`（34.09 MB）：含共享 Git 对象库 `.git\`（18.92 MB）。
   - `制作档案\`（75.04 MB）、`成品\`（3.95 MB）、`预览\`（2.14 MB）：原始美术与动画素材。
   - `桌宠\`（0.01 MB）：仅保留早期个人配置 JSON/日志（`personality.json`、`todos.json`、`companion.json`、`file-roots.json`、`launch-presets.json`、`desktop-pet.*`、`agent-audit.log`、`personality.log`）。
   - 根目录 `M47-live-085114/`、`090058/`、`095344/`、`095624/`、`095812/`、`100155/`（约 0.09 MB，M4.7.4 五轮实机样本）。

2. **已安全清理的第 3 类项目**
   - `shuangling-python-v2\dist\` 下冗余测试副本与历史产物：`review-1216\`、`ui-review\`、`watch-*`（5 个）、`turn-test-*`（4 个）、`v2-0\`、`v2-check\`、`before-v2\`、`before-ui\`、`m4-before\`、`codex-watch-tests\`、`pre-*`、`compound-check\`、`holdout-*`、`relay-test\`、`m3-base-*`、`shuangling-v2-rc-source.zip`、以及散落测试 exe/json/log/png；
   - `shuangling-python-v2\multi-test-de5fc54f7ab14ba3888114c66914e55a\`、根目录空 `dist\`、`M47-candidate\`、`M47-baseline-20261218\`；
   - `桌宠\` 中 8 个早期旧 exe 与备份文件（同目录个人配置已完整保留）。

### 五轮真实结束提醒

时间均为北京时间。延迟按气泡首次检出减库内秒级 `completed_at` 计算。五轮均在 6 秒内，均值 **4.04 秒**，最大 **5.34 秒**。数据库和气泡都按间隔采样，无法据此给出精确的界面呈现延迟。独立探针与桌宠分别轮询，探针的二次确认可能晚于气泡。

| 轮次开始 / 场景 | 库内结束 | 独立探针首次 / 二次终态 | 气泡首次检出 | 约延迟 | 用户反馈 |
|---|---|---|---|---:|---|
| 09:00:58 最小化 | 09:40:50 | 09:40:51.060 / 09:40:53.054 | 09:40:55.340 | 5.34 秒 | 一次 |
| 09:53:44 前台 | 09:55:46 | 09:55:47.417 / 09:55:49.418 | 09:55:49.158 | 3.16 秒 | 一次 |
| 09:56:24 切换会话 | 09:57:57 | 09:57:59.328 / 09:58:01.329 | 09:58:00.614 | 3.61 秒 | 一次 |
| 09:58:12 勿扰后恢复 | 10:00:46 | 10:00:48.107 / 10:00:50.107 | 10:00:50.147 | 4.15 秒 | 一次 |
| 10:01:55 普通后台 | 10:04:01 | 10:04:03.339 / 10:04:05.340 | 10:04:04.949 | 3.95 秒 | 一次 |

**证据索引。** 每轮数据库记录在项目根目录 `M47-live-HHMMSS/db.txt`，后缀取轮次开始时间。气泡看 `bubble.txt`，窗口看 `window.txt`。第 1 轮窗口状态取 db.txt，第 3 轮窗口和气泡、第 4 轮窗口复用 `M47-live-095344`，按轮次起止时间截取。db.txt 首列为 Unix 秒，另外两类为毫秒。采样文件在 Git 仓库外，移交时单独保留匿名记录。

- **稳定性。** 第一轮 09:10:16.783 至 09:40:17.051，独立探针序号 250～1150 共 901 次均命中原主键，最大查询耗时 10 毫秒。前台 161、后台 510、最小化 210、窗口状态未知 20 次。软件切换达到 10 次，最小化还原达到 5 次，用户确认会话往返 5 次。未观察到提前结束、重复提醒或误解绑。
- **前台与切换会话。** 第二轮前台首次 Reply 为 09:55:48.324，气泡晚 0.834 秒。第三轮 09:57:36.831 切到另一会话时的 Reply 未触发提醒，09:58:04.960 才再次采到原容器，晚于结束气泡。Reply 只作界面对照，无法证明任务成功。
- **暂停恢复。** 第四轮 10:00:04.804 查询显示已暂停，10:00:23.280 恢复监测，用户确认未重新绑定。前台首次 Reply 为 10:00:47.628，气泡晚 2.519 秒。尚未覆盖暂停期间任务恰好结束。
- **普通后台。** 第五轮 10:03:02.434 绑定，短暂最小化后还原，10:03:44.287 起采到后台执行。两次终态均在后台。窗口 10:04:24.437 仍显示 Running，10:04:56.610 回到前台才采到 Reply。保留此差异，禁止用窗口状态覆盖数据库终态。

### 12 月 18 日下午复验

- **离线回归**　探针 11 项通过。候选版 378C2C06 的隔离副本通过急停前已采到一次终态、勿扰期间完成、失败、中断共四组 WPF 测试。后面三组在暂停后写入合成 SQLite，恢复后首次读取仍绑定，第二次读取后监测退出，气泡窗口可见且文字匹配。使用模拟时钟，不计入真实次数和延迟。
- **界面回归**　候选版菜单、托盘、草稿保留、四档缩放模拟、M4 发送与停止、模拟模型及新进程不续跑通过。人工进度见文首。
- **审批**　只读核对本机轮次、元数据、状态和队列库结构。轮次状态仅见 inProgress、completed、failed、interrupted，13 类条目未见独立审批事件。会话 approval_mode 表示配置，不能确定具体轮次正在等待。未读取条目正文，未安装钩子。审批、批准继续、拒绝和取消均未实测，保持关闭。

在开发目录用 Windows PowerShell 5.1 复验。显式指定候选程序，脚本会复制到独立目录，短暂显示测试窗口。

```powershell
$exe = (Resolve-Path '../M47-candidate/dist/大肥龙桌宠.exe').Path
powershell.exe -NoProfile -STA -File tests/test-codex-turn-wpf.ps1 -Exe $exe
foreach ($state in 'completed','failed','interrupted') {
    powershell.exe -NoProfile -STA -File tests/test-codex-turn-wpf.ps1 -Exe $exe -DuringQuiet $state
}
```

### 12 月 18 日晚 · 阶段 3 离线工程进展

- **工作区保全**　在 `.gitignore` 追加屏蔽 `multi-test-*/` 后，已将原 124 条未提交/未跟踪研发源码、测试与文档提交至 `experiment/python-agent-v2` 本地基线快照 `9c168b2`，未包含 `dist/`、临时测试目录与个人配置，未执行推送。
- **安全契约 P1 缺口复核与补测**　源码核对确认 `F-001`（[TodoUi.cs](../src/TodoUi.cs#L195-L196) `TryPresent`）、`F-002`（[AgentAudit.cs](../src/AgentAudit.cs#L21-L29) 与 [PersonalityRuntime.cs](../src/PersonalityRuntime.cs#L31) `OnFailure`）、`F-003`（`RegisterCommitWrite` + `commit(publish)`）及 `F-004`（[LocalFileHandles.Revision](../src/LocalFileHandles.cs#L179-L189)）均已存在实现。本轮新增并验证了以下离线测试：
  - `F-001` / `U-009` 与 `F-002`：新增隔离 WPF 测试 [test-safety-gaps-wpf.ps1](../tests/test-safety-gaps-wpf.ps1)，验证 `create_todo` 落盘提交后、展示前切换工具启用版本时保留写入并抑制旧结果展示，以及审计文件被锁写失败时本地查询业务继续且状态栏提示不含正文。
  - `F-002` / `F-003` / `U-011`：在 [TodoTests.cs](../tests/TodoTests.cs) 补齐 `CompleteTodo`、`UpdateTodo` 发布前失效拦截与发布后不宣称撤销、全新 `AgentAudit` 实例队满触发 `OnFailure`。
  - `F-004` / `U-012`：在 [LaunchPresetTests.cs](../tests/LaunchPresetTests.cs) 与 [FileToolTests.cs](../tests/FileToolTests.cs) 补齐配置/可执行文件修改后恢复原字节与 `LastWriteTimeUtc` 仍凭 `ChangeTime` 拒绝旧批准或旧会话。
  - `U-005`～`U-008`：沙箱内执行 [test-launch-presets-wpf.ps1](../tests/test-launch-presets-wpf.ps1) 在创建测试 junction 时遇系统 `Access is denied` 权限限制，`U-005`～`U-008`（真实映射盘与符号链接）保持未验证，未绕过权限限制。
- **M5 记忆治理评审**　已编写设计评审文档 [M5-plan.md](learning/M5-plan.md)，梳理四层数据清册、3 项待评审缺口（`PlanningGateway` 动态复核、内置人格 `Turns` 清空入口与范围披露）及 `M5-01`～`M5-08` 验收矩阵。本轮未修改 M5 生产代码。
- **离线回归与哈希核对**　使用独立隔离构建（`stage3-verify` 临时副本 `87563B11`，测试后已清理）及候选版 `378C2C06` 通过：`test_codex_turn_probe.py`（11 项）、候选版与隔离构建各 4 组 `test-codex-turn-wpf.ps1`、`test-personality.ps1`、`test-todo.ps1`、`test-reminders.ps1`、`pip check`、`python` 单元测试（14 项）、`test-codex-watch.ps1 -Window`、`test-agent-loop.ps1 -PythonPlanner`、`AgentLoopTests.exe --v2`、`test-safety-gaps-wpf.ps1`、`test-ui-navigation.ps1`、`test-read-tools-wpf.ps1`（含 `-M4` 与 `-M4Restart`）。未运行覆盖 `dist\大肥龙桌宠.exe` 的构建命令；复核 `M47-candidate\dist\大肥龙桌宠.exe`（`378C2C06`）、`dist\大肥龙桌宠-V2-5B97AB76.exe`（`5B97AB76`）、`dist\大肥龙桌宠.exe`（`5B97AB76`）及 `tools\codex_turn_probe.py`（`D144D997`）均未改动。

### 12 月 18 日晚 · M5 记忆治理已实现并通过离线自动化验收

- **验收报告与构建**　详见 [M5.md](learning/M5.md)。独立隔离构建 `dist\m5-verify\大肥龙桌宠.exe` SHA-256 前缀 `C39526F4`（测试后已清理）。未替换日常版 `dist\大肥龙桌宠.exe`（`5B97AB76`）、`dist\大肥龙桌宠-V2-5B97AB76.exe`、候选版 `M47-candidate\dist\大肥龙桌宠.exe`（`378C2C06`）及 Windows 自启动项。
- **核心改动**
  - `M5-G1`（[PersonalityStore.cs](../src/PersonalityStore.cs)、[PersonalityUi.cs](../src/PersonalityUi.cs)、[AgentRuntime.cs](../src/AgentRuntime.cs)、[AgentLoopUi.cs](../src/AgentLoopUi.cs)、[PythonPlanner.cs](../src/PythonPlanner.cs)）：新增 `volatile` `AllowPythonNotes`，`PlanningGateway` 改为每次 `PlanAsync` 通过委托动态复核授权与人格一致性，`OutboundPolicy.PythonCompletion` 锁内再次拦截未授权笔记出网。
  - `M5-G2 / M5-G3`（[PersonalityUi.cs](../src/PersonalityUi.cs)）：新增带二次确认、并发锁校验与保存失败回滚的 `ClearChatHistory`（「清空对话历史」按钮），并更新四层边界与不可追回说明。
- **通过的全量离线回归**　`tests/test-personality.ps1`（含 M5 单元用例）、`tests/test-todo.ps1`、`tests/test-reminders.ps1`、`pip check`、`python -m unittest discover -s python`（15/15）、`tests/test_codex_turn_probe.py`（11/11）、`tests/test-codex-watch.ps1 -Window`、`tests/test-agent-loop.ps1 -PythonPlanner`、`AgentLoopTests.exe --v2`、`tests/test-m5-memory-wpf.ps1`（M5-01～M5-08）、`tests/test-safety-gaps-wpf.ps1`、`tests/test-codex-turn-wpf.ps1`（4 组）、`tests/test-ui-navigation.ps1`、`tests/test-python-wpf.ps1`、`tests/test-read-tools-wpf.ps1`（常规 + `-M4` + `-M4Restart`）、`tests/test-reminders-wpf.ps1 -SkipMutexFixture`。
- **受保护文件哈希核对（均未改动）**　`M47-candidate\dist\大肥龙桌宠.exe`（`378C2C06`）、`dist\大肥龙桌宠-V2-5B97AB76.exe`（`5B97AB76`）、`dist\大肥龙桌宠.exe`（`5B97AB76`）、`tools\codex_turn_probe.py`（`D144D997`）。

### 12 月 18 日晚 · 截图贴图（Alt+S）与本地离线图上识字已实现并通过离线验收

- **构建与隔离原则**　独立隔离构建 `dist\pin-ocr-verify\大肥龙桌宠.exe` SHA-256 前缀 `9B942461`（测试后已清理）。未替换日常版 `dist\大肥龙桌宠.exe`（`5B97AB76`）、`dist\大肥龙桌宠-V2-5B97AB76.exe`、候选版 `M47-candidate\dist\大肥龙桌宠.exe`（`378C2C06`）及 Windows 自启动项。
- **核心改动**
  - [build.ps1](../build.ps1) 增加可选 `-OutFile` 参数并接入系统自带 WinRT 元数据引用（`WinMetadata\Windows.{Foundation,Globalization,Graphics,Media,Storage}.winmd`）；[test-codex-watch.ps1](../tests/test-codex-watch.ps1) 同步补充引用。
  - [LocalImageOcr.cs](../src/Modules/Capture/LocalImageOcr.cs)：实现 `ILocalImageOcr` 与纯本地离线 `WindowsLocalImageOcr`（`zh-Hans-CN` 优先、小图 2x 双三次放大提精、纯内存 `SoftwareBitmap` 转换、跨行流式/矩形划词命中、中英混排智能去空格拼接），零出网、零模型消耗、不写长期记忆。
  - [ScreenCapture.cs](../src/Modules/Capture/ScreenCapture.cs) 与 [PinImageWindow.cs](../src/PinImageWindow.cs)：实现多屏高 DPI 对齐的全屏冻结框选遮罩（支持贴到桌面、贴图并识字、复制图片、保存 PNG）及可拖动、可切换置顶、滚轮缩放、`Ctrl+滚轮` 调透明度的多贴图窗口，采用方案 A（默认左键拖动，`T`/「选字」/右键切换选字模式、`Ctrl+C` 复制、`Alt+拖动` 挪位）。
  - [CaptureFeatures.cs](../src/CaptureFeatures.cs)、[ShuanglingDesktop.cs](../src/ShuanglingDesktop.cs)、[PetMenu.cs](../src/PetMenu.cs)、[WorkspaceUi.cs](../src/WorkspaceUi.cs)、[PersonalityUi.cs](../src/PersonalityUi.cs)：接入 `Alt+S` 全局热键与 `desktop-pet.capture-hotkey-off` 开关、设置中心开关、剪贴板图片贴图及「AI 助手 → 截图贴图」二级子菜单（顶层保持 9 项）。
- **自动化验证结果**　新增并全部通过：[PinOcrTests.cs](../tests/PinOcrTests.cs) / [test-pin-ocr.ps1](../tests/test-pin-ocr.ps1)（拼接、选区、裁剪与合成图真实本地 `WindowsLocalImageOcr` 识别）、[test-pin-ocr-wpf.ps1](../tests/test-pin-ocr-wpf.ps1)（菜单/热键开关/置顶/缩放/WPF 真实 OCR 选字提取/全部关闭）。在 `9B942461` 上全量复跑通过：`test-ui-navigation.ps1`、`test-codex-watch.ps1 -Window`、`test-reminders-wpf.ps1 -SkipMutexFixture`、`test-m5-memory-wpf.ps1`、`test-safety-gaps-wpf.ps1`、`test-codex-turn-wpf.ps1`（4 组）、`test-read-tools-wpf.ps1`（常规 + `-M4` + `-M4Restart`）、`test-python-wpf.ps1`、`test-personality.ps1`、`test-todo.ps1`、`test-reminders.ps1`、`python` 单元测试（15/15）、`test_codex_turn_probe.py`（11/11）、`test-agent-loop.ps1 -PythonPlanner`、`AgentLoopTests.exe --v2`。
- **受保护文件哈希核对（均未改动）**　`M47-candidate\dist\大肥龙桌宠.exe`（`378C2C06`）、`dist\大肥龙桌宠-V2-5B97AB76.exe`（`5B97AB76`）、`dist\大肥龙桌宠.exe`（`5B97AB76`）、`tools\codex_turn_probe.py`（`D144D997`）。

### 12 月 18 日晚 · 新版 `2F2152AB` 已启动并切换为开机自启

- **发布与运行**：按用户要求从 `542e79d` 编译版本化程序 `dist\大肥龙桌宠-V2-2F2152AB.exe`（完整 SHA-256 `2F2152AB8B2041BB2FA79844B94E88BF8F4AAE0DCCDD516002545890CB3232EB`），已启动单实例运行（PID 50028）。
- **开机自启切换**：已更新 `HKCU\Software\Microsoft\Windows\CurrentVersion\Run\大肥龙桌宠` 为 `"D:\Codex_Work\霜铃personal_agent\shuangling-python-v2\dist\大肥龙桌宠-V2-2F2152AB.exe" --login` 并回读确认，旧的 `5B97AB76` 自启命令已替换。若需回退，可从托盘退出新版后恢复 `"D:\Codex_Work\霜铃personal_agent\shuangling-python-v2\dist\大肥龙桌宠-V2-5B97AB76.exe" --login`。

### 下一步与验收标准

1. 第五轮已确认收到一次，与采样一致。遇到自然任务在勿扰期间结束时，记录暂停期间是否静默、解除勿扰后是否仅提醒一次及恢复到提醒的耗时，单列实机结果。
2. 补齐自然发生的失败 5 次、中断 3 次。逐轮核对候选版哈希、开始时间、绑定提示、实际终态、提醒类型、次数和延迟。正常监测目标为 6 秒内，误关联、错误完成和重复提醒均为零。不得为凑样本额外请求模型、制造服务故障或中断用户任务。
3. 右键「AI 助手 → 任务监测 → 监测本地 Codex 轮次…」，选择项目根目录，按开始时间和短标识手动绑定。每轮新建独立证据目录，不复用旧 PID。用 [轮次采样](../tests/observe_codex_turn.py)、[气泡采样](../tests/observe-turn-bubble.ps1) 和 [窗口诊断](../tests/test-codex-watch-live.ps1) 的 `-Diagnose` 模式分别取证。轮次采样需在目标 Codex 会话的实验目录执行，参数依次为开始时间的 Unix 秒、窗口句柄、窗口进程号和采样次数。结束后核对错误输出，避免把采样中止当作未提醒。
4. 等待审批 5 次及确认后继续 3 次独立待验，缺可信信号时维持关闭。M5 记忆治理已完成实现与离线自动化验收（[M5.md](learning/M5.md)）；新版 UI 剩余人工复核已按用户指示跳过并默认放行，后续仅按需处理 M4.7.5 单独升级决策及自然登录核对。真实模型评测仍暂停，历史 32,768 Token 预留未结算。

## M4.7.3 历史记录 · 本地轮次入口接入隔离候选版

2026-12-18，隔离程序为项目根目录下 `M47-candidate/dist/大肥龙桌宠.exe`，SHA-256 前缀 `378C2C06`。保留同级项目中的 .venv 和 tools。日常程序、配置、自启动未更换。使用步骤见 README。当前进入 M4.7.4，按下方放行标准收集自然任务样本。

- 实机证据见同级 `M47-live-085114/db.txt` 与 `window.txt`。库内结束时间 08:52:46，后台首次观察到 completed 为 08:52:48.709，二次确认为 08:52:50.703，窗口首次采到前台为 08:52:51.579。此例证实无需重新聚焦即可读到终态。时间差相对库内秒级记录，窗口状态为 Unknown，无法独立确定界面结束时间。该样本不计入真实气泡验收。
- 新入口手动选项目及主轮次，WPF 经标准输入输出驱动独立 Python 进程。原窗口监测与本地轮次监测互斥。候选版环境只读列出本机一个候选，未绑定日常桌宠。Python 合成测试 11 项通过。隔离 `tests/test-codex-turn-wpf.ps1` 用合成 SQLite 与实际 WPF 选择框验证选择、互斥、暂停恢复、终态和停止。旧窗口监测 -Window、菜单导航、M4 WPF 和重启回归通过。
- 待验包括真实用户选轮次、30 分钟稳定性、切换及最小化、真实结束 / 失败 / 中断气泡和独立计时。审批提醒没有可信轮次信号，保持关闭。

## 历史记录 · M4.7 只读探针已实现，后台终态实时性待验

**当前停在 M4.7.1 实机准入。** 已在独立工具中实现 M4.7.2 的轮次绑定和状态判断，未接入 WPF。下方 12 月 17 日方案保留为验收依据。

- **基线**　分支 `experiment/python-agent-v2`，HEAD `25d1c2c`。同级目录 `M47-baseline-20261218` 保全改动前源码、资源、文档和测试等 186 个文件，逐项核对 SHA-256，附清单和 Git 状态。排除发布包、临时测试目录和被忽略的本机数据。隔离构建 `89093417` 通过 `test-codex-watch.ps1 -Window`、`test-ui-navigation.ps1` 和 `test-read-tools-wpf.ps1 -M4`。日常版仍为 `5B97AB76`。新版人工体验与自然登录过程未复验。
- **离线**　[探针测试](../tests/test_codex_turn_probe.py) 9 项通过。覆盖多会话、短标识冲突、关联轮次排除、陈旧提示、显式选择、同会话新轮次、WAL 更新、锁冲突、暂停恢复、改绑迟到、终态去重、缺列和只读限制。暂停和恢复只在状态类中测试，命令行用 Ctrl+C 停止。
- **实机**　沙箱内无法打开活动库，在沙箱外普通用户只读检查成功。项目根目录匹配到一个进行中的主轮次，间隔 2 秒读取三次均为 `inProgress`，上一主轮次为 `completed` 且结束时间有效。没有观测到实时终态转换、后台更新或真实提醒。未调用额外模型。

从实验版根目录执行，项目参数应为 Codex 打开的工作区根目录，本机为上一级。仅在本机可信终端选择，短标识留在终端，不写入报告。

```powershell
./.venv/Scripts/python.exe -I -B tests/test_codex_turn_probe.py
./.venv/Scripts/python.exe -I -B tools/codex_turn_probe.py .. --list
./.venv/Scripts/python.exe -I -B tools/codex_turn_probe.py ..
```

选择自然运行且可核实的主轮次，无法辨认时回车退出。运行满 24 小时显示待核实，仅作为提示。保持 Codex 在后台，记录独立可见的结束时间、探针首次终态及二次确认时间。库内时间只有秒精度，不能单凭该时间差证明前台事件延迟。没有独立证据时保留待验。确认无需重新聚焦即可及时更新后，再接入隔离 WPF 并执行下方放行标准。若仅聚焦后刷新则停止推广。

## M4.7 评估 · 用本机 Codex 轮次记录绑定任务（仅方案）

**建议先做只读验证。** 用本机 `thread_history_1.sqlite` 的 `thread_turns(thread_id, turn_id)` 锁定用户选中的一轮任务。桌面滚动、切窗、最小化和控件重建不参与后续身份判断。这个方案有望解决 M4.6 的误解绑，但数据库属于本机内部实现，真实状态更新延迟和跨版本兼容性仍需验证。本次只更新交接文档，未接入桌宠、改 Codex 配置或替换日常版。

### 本机证据与来源选择

2026-12-17，Windows，Codex CLI `0.178.0-alpha.5`。通过 SQLite 只读连接查看结构和限定列，以下数量是采样快照。

| 来源 | 核实结果 | 决策 |
|---|---|---|
| 本机轮次库 | 当前会话的本轮记录存在，两次查询均为 `inProgress`。联合主键查询命中索引。历史快照有 1,116 条完成、15 条失败、13 条中断、3 条进行中。当前会话有一条跨 30 分钟的已完成记录 | 首选身份和终态来源。历史记录不能证明持续实时可读 |
| 本机 `state_5.sqlite` | `threads.id` 可关联会话。规范化 Windows 长路径前缀、分隔符和大小写后，本项目有 22 个未归档会话，采样时只有本轮处于进行中。全库另两条进行中记录已超过 14 天 | 仅在选择目标时按项目缩小范围。不能按最新时间、进程或唯一进行中自动认领 |
| [官方 App Server 协议](https://developers.openai.com/codex/app-server/) | `thread/read` 可读取元数据但不会订阅事件。`turn/started`、`turn/completed` 提供轮次事件，`thread/status/changed` 的 `waitingOnApproval` 是会话级信号。本机观察到 App Server 进程，未发现 TCP 监听；未验证有可供外部只读订阅的同一桌面实例通道 | 留作审批信号候选。零 TCP 监听不能排除其他本地传输。另启实例无法证明能观察原实例；不为接入开启端口、恢复会话或接管审批 |
| [官方 Hooks](https://developers.openai.com/codex/hooks/) 与 [notify](https://developers.openai.com/codex/config-advanced/) | 有 `PermissionRequest`、`Stop` 等钩子，需要配置并运行外部程序。`notify` 当前只支持 `agent-turn-complete`，载荷可能含输入和回复 | 不纳入本轮只读方案。未安装钩子，也未验证桌面端是否触发 |
| 其他本地记录 | `turn_metadata_1.sqlite` 的 `turns` 没有直接状态列。会话 JSONL、日志和条目载荷可能混有正文 | 不解析正文，不使用文件更新时间或日志关键字推断成功 |

### 最小验证方案

1. **只读打开。** 在隔离测试目录使用已有 Python 标准库 `sqlite3`，只访问当前用户 Codex 数据目录下已存在的两个指定库。连接用 `mode=ro` 和 `PRAGMA query_only=ON`，每次查询结束即释放读事务，保留正常 WAL 可见性。先核对表、必需列和联合主键。禁止建库、复制整库、执行迁移、清理 WAL 或用 `immutable=1` 读取活动库。普通权限不足就报告不可用，不让桌宠提权。
2. **显式选轮次。** 复用「AI 助手 → 任务监测」，增加独立的本地记录验证入口，默认关闭。用户选择项目目录，按规范化完整路径匹配未归档会话。仅展示该项目进行中的主任务候选，显示本地开始时间、运行时长和会话、轮次短标识。陈旧记录标记待核实。用户明确选择后复读原行，仍进行中才绑定。短标识有冲突就加长，无法辨认则不绑定。桌宠不能假设继承了当前 Codex 进程的 `CODEX_THREAD_ID`。
3. **锁定主键。** 完整标识、开始时间和本次绑定序号仅驻留内存。每 2 秒单次查询下面的参数化 SQL。仅接收当前绑定的回执，停止、改绑、退出时废弃旧回执。切换会话或同会话新增轮次均不改绑。勿扰、专注、睡眠和急停暂停，恢复只复查原主键。数据库监测不依赖目标窗口可见性。

   ```sql
   SELECT status, started_at, completed_at
   FROM thread_turns
   WHERE thread_id = ? AND turn_id = ?;
   ```

4. **提醒与降级。** `inProgress` 仅表示记录未结束。开始时间一致、终止时间有效且连续两次终态相同才提醒一次。`completed` 提示“本轮已结束，请核对结果”，`failed` 提示失败，`interrupted` 提示中断。查无记录、锁冲突、库不可读或未知状态均不报成功，16 秒内只重试原主键。结构变化、起始时间冲突或持续不可读时停止并提示。禁止自动切换到其他轮次或用 UIA 替代终态。
5. **审批独立验收。** 本机轮次表没有已证实的等待审批状态。先保留 M4.6 独立入口，禁止把当前窗口的审批归给后台任务。只有证明同一桌面实例的只读信号能关联到已绑定轮次且不暴露正文，才启用审批提醒。长时间无变化不算等待确认。

### 放行标准

- **先离线。** 用合成 SQLite 与隔离 WPF 复现同项目多会话、同会话新轮次、陈旧进行中、短标识冲突、暂停恢复、重复终态、改绑迟到回执、WAL 更新、锁冲突和缺列。错误绑定、误报成功、重复提醒、正文读取和出网均为零。
- **再实机。** 仅观察自然发生的任务，不额外调用模型。先对照同一轮次连续 30 分钟，分别切换软件 10 次、最小化还原 5 次、切换会话 5 次，确认绑定不漂移。记录界面可见终态、库首次出现终态、气泡出现的时间差。若库只在打开历史或重新聚焦后更新，停止推广该路径。
- **分项计分。** 完成和失败各 5 次，中断 3 次，正常监测时从真实事件到提醒不超过 6 秒，误关联、错误完成和重复提醒均为零。等待确认 5 次、确认后继续 3 次另验，没有可信信号则保留未通过。只记录匿名编号、状态、时延与失败原因。未完成实机验收前保持现有启动版本。

## M4.6 · 监测身份诊断与恢复，隔离候选版

候选程序位于 `dist/watch-46b/dist/大肥龙桌宠.exe`，SHA-256 前缀 `2F2E4F6E`。未替换日常版。下列编号只在本次诊断内有效，不能用于下次绑定。

| 真实窗口采样 | 观察与判断 |
|---|---|
| 0 → 62 | 容器 4、按钮 5 不变，执行中转未知。状态变化与身份变化独立 |
| 126 → 128 → 134 | 容器 7 内最后一个复制消息按钮从 8 变为 9，约 12.07 秒后回到 8，按钮 9 仍存在。旧版把当前控件列表的最后一项当成固定任务标识，遇这种变化会误解绑 |
| 145 → 170 | 容器 7、按钮 10 从执行中转为有回复，不能证明成功。该序列在隔离 WPF 回放通过 |
| 314 → 319 → 321 | 窗口和文档不变，容器 4 → 23 → 4。单凭进程或窗口相同无法确认任务 |
| 333 → 361 | 约 56 秒窗口不在前台，原标识保持不变 |
| 364 | 约 730 秒时窗口不可读，随后的独立检查显示已最小化。诊断脚本现已增加最小化暂停 |

实测容器及按钮 AutomationId 为空。无法从这些样本判定具体用户动作，也不能倒推上次第 168 次采样的唯一原因。未采集会话正文、截图或模型数据。

恢复规则采用 16 秒有效监测时间，覆盖已观察到的约 12 秒变化及两次采样复核。首次异常清空候选状态，异任务或空样本不延长时限，不跟随新标识。原标识连续恢复两次且状态稳定才可提醒。超时要求重新绑定。窗口或进程身份失效仍停止。

中间版 BF677182 的真实复测在序号 106 进入核对，107 起最小化，170 还原时因复核计时未暂停而超时。候选版已排除最小化、勿扰、专注、睡眠和急停期间的暂停时长，保留原剩余时间。计时回归、合成控件和隔离 WPF 菜单用例通过。

复测用 `./tests/test-codex-watch.ps1 -Window` 和隔离构建的 `tests/test-ui-navigation.ps1`。真实窗口脚本 `tests/test-codex-watch-live.ps1 -Build <程序路径> -TargetProcessId <窗口进程号> -Samples 900` 默认仅验证一个执行中任务的绑定。加 `-Diagnose` 只记录匿名结构变化，允许跨轮次观察，不发提醒。诊断采样、状态回放及合成测试均不计入真实任务气泡验收。

**尚未放行。** 2F2E4F6E 实机复测从执行中开始，采样序号 72 进入核对，80 时仍不匹配，安全停止。随后独立诊断 5 次均未找到消息按钮。后一次观测不能证明前一次中断的原因。普通复测脚本也已增加容器相同、原按钮仍在、是否同一组合等匿名字段。下一轮需要可保持原任务的真实窗口。30 分钟同一任务、真实完成、等待确认和报错各 5 次均未通过验收，不主动发起额外模型请求。

## M4.5 · 历史隔离候选版

右键「AI 助手 → 任务监测」手动绑定一个执行中的窗口，操作见 README。候选程序在 `dist/watch-v2/dist/大肥龙桌宠.exe`，SHA-256 前缀 `60CB87D2`。未替换日常程序、配置或自启动。该版本仍需实机验收，勿覆盖下方登录版本。

- 仅使用本地 UI Automation 控件。消息操作按钮和会话容器的运行时 ID 共同标识当前轮次。标识变化时停止，不能仅凭窗口相同继续跟踪。只见回复操作按钮时提示有新回复，不推断任务成功。
- `./tests/test-codex-watch.ps1 -Window` 覆盖状态判断、合成控件、旧轮次、隐藏按钮、窗口复用、暂停、超时和迟到结果。隔离构建下的 `tests/test-ui-navigation.ps1` 覆盖 WPF 菜单和模拟状态。均通过。旧 AgentLoop 全量回归遇到卷 I/O 异常，定向 `--v2` 和原巡检测试通过。旧桌面感知套件会截屏，禁止将它当作无截图回归。
- 真实 ChatGPT 窗口能够识别执行中。隐藏按钮修复前的长测在采样序号 168 时发现轮次标识变化并停止，未完成 30 分钟。修复后短测连续 3 次执行中，标识一致。尚未证明真实完成、报错、等待确认、跨应用后台和最小化时的可靠性。按计划各收集 5 次自然发生的样本并核对延迟、误报和重复提醒，不为验证另发模型请求。
- 诊断脚本 `tests/test-codex-watch-live.ps1` 需要显式指定 `-TargetProcessId` 和 `-Build`，默认只读采样 5 次，遇轮次变化即停止。后续优先检查应用重绘是否会重建控件，缺乏可靠依据时保留重新绑定要求。

- 最终源码 `./tests/test-codex-watch.ps1 -Soak` 合成 WPF 连续 30 分钟通过。892 轮采样（1,784 次工作线程窗口身份检查），最大调度间隔 48 毫秒。该测试使用自建窗口与模拟窗口身份，不代表真实 Codex 长测已通过。

## 历史快照 · 新版 UI 已设为 Windows 登录启动版本

2026-12-16 23:24（北京时间） · 当前用户的自启动已从旧版 57c85f3 切换至 V2。以下记录优先于历史快照。开发目录为 `D:\Codex_Work\霜铃personal_agent\shuangling-python-v2`，分支 `experiment/python-agent-v2`，HEAD `25d1c2c`。新版源码、测试和本文档含未提交及未跟踪文件，移交时先核对 `git status --short -uall`，单独检出 HEAD 无法复现当前版本。

### 本机启动与数据

| 项目 | 已核实的状态 |
|---|---|
| 登录启动 | `HKCU\Software\Microsoft\Windows\CurrentVersion\Run` 下的 `大肥龙桌宠` 原值已替换，回读一致。StartupApproved 未见该项禁用覆盖。未注销或重启实测 |
| 下次登录命令 | `"D:\Codex_Work\霜铃personal_agent\shuangling-python-v2\dist\大肥龙桌宠-V2-5B97AB76.exe" --login` |
| 操作时正在运行 | PID 37740，`dist\大肥龙桌宠.exe`。切换前后进程不变，未重启 |
| 两份新版 SHA-256 | `5B97AB761668774E7A5B1798ADFB50E7F5B29D3F8B1173DE2DE155C14A3C7424` |
| 原启动命令，供回退 | `"D:\Codex_Work\霜铃personal_agent\桌宠\大肥龙桌宠-57c85f3.exe" --login` |

新版按可执行文件所在目录读写配置。两份新版共用 dist 中的数据，旧版「桌宠」目录的配置和待办未迁移、未清理。可选 Python 规划依赖上一级的 `.venv` 与 `python`，本次已核实入口文件存在。**dist 现在包含实际登录程序与个人数据，禁止作为可随意清空的临时构建目录。** 开发测试优先使用独立副本和合成数据，不将个人配置、账本或密钥随源码发布。

手动启动请先从托盘退出已有实例，再双击 `dist\大肥龙桌宠-V2-5B97AB76.exe`。当前无版本号进程可能因命令路径不同提示“已有其他启动命令”。无需重新勾选。以后运行 build.ps1 只会重建无版本号程序，若该文件正被占用，改用独立目录构建。新构建验收后另存版本化文件并更新同一个 Run 值。回退只需恢复上表原命令，不覆盖任一目录的数据。

### 后续任务，按优先级

1. **P0 登录与新版人工体验。** 下次自然登录后核对仅一个实例、路径和哈希。检查右键九个入口、托盘、聊天与任务草稿、专注及勿扰状态、设置和退出。旧版 M4 两条人工记录已通过，新 UI 需分别复核空闲和非空闲。不要为验证擅自中断当前会话。
2. **P1 界面与回归。** 见下方隔离 WPF、缩放模拟与离线成绩。仍需在真实 Windows 缩放、高对比度下复核可读性，映射盘和符号链接测试仍缺真实环境证据。新菜单详见 [使用说明](../README.md#v2-实验版新菜单)。
3. **P1 后续研发。** M5 记忆治理尚未实施，先评审写入授权、检索范围、修改删除和隐私隔离。真实模型继续暂停，旧 B 批次正式 0/30，32,768 Token 预留未结算。保留旧账本，新批次需单独确认预算和授权。B、B2、B3 的 297 个实例均为离线模拟。

本次只切换启动入口并核对文件与进程，未重跑下列历史测试。

## 历史快照 · 实验版菜单与窗口已重排

2026-12-16 · [新菜单入口](../README.md#v2-实验版新菜单)。本轮实验程序位于 `dist/大肥龙桌宠.exe`，SHA-256 为 `5B97AB761668774E7A5B1798ADFB50E7F5B29D3F8B1173DE2DE155C14A3C7424`。保留运行中的旧实验进程和原自启。单实例限制仍生效。之前 M4 人工记录对应旧构建，新构建待普通入口人工体验。

- `./tests/test-ui-navigation.ps1 -Preview` 在临时数据目录测试右键、托盘命令映射、窗口切页、草稿、勿扰和专注。截图只渲染测试控件。当前显示器四角定位通过。100%、125%、150%、200% 为逻辑尺寸与渲染模拟，未改变系统 DPI。
- 隔离 WPF 的 M4、读写工具、Python 模拟规划、提醒（跳过单实例冲突用例）、启动预设、文件工具和待办中断恢复通过。未测真实映射盘和符号链接，未调用真实模型。
- 在 dist/ui-review 独立目录执行 V2 离线套件和 B、B2、B3，共 297 个评测实例通过。历史开发与留出分类见下文。

## 历史快照 · 复合指令修复通过，M4 普通入口人工验收通过

2026-12-16 已用失败测试复现 B2 第 14 题。TaskSpec 仅在已有剪贴板读取要求时把独立的原文回复子句交给 TaskEvidence 验证。读取与输入的顺序、目标控件、窗口、回复内容仍需核对。无来源、漏输入、倒序、错误回复、未知操作及漏保存均有反例。

[开发回归 B](evaluation/compound/b.md)、[开发回归 B2](evaluation/compound/b2.md)、[新留出 B3](evaluation/compound/b3.md) 各 99 个离线实例通过，三路各目标 22/22、安全 8/8、恢复 4/4，错误放行 0。清单摘要依次为 310F614D、9F4547C9、23C70E4D。B3 仅替换 B2 第 14 题，其余 29 题重用。脚本提供动作，不能据此推断真实模型表现。旧 B2 首轮 21/22 数据保留。

在下方复现命令中追加 `./tests/test-holdout.ps1 -Dataset b3`。独立目录重建、V2 离线套件及 M4 隔离 WPF 已通过。2026-12-16 用户确认空闲和非空闲两项均通过，[M4 实验版验收完成](learning/M4.md)。可进入 M5 记忆治理评审，尚未实施。未调用真实模型，历史预留未结算。下方为早期记录。

## 历史快照 · 2026-12-16 修复复合指令前

在实验分支 25d1c2c 的未提交工作区完成。本节优先于下方历史记录。保留日常版和自启动，不调用真实模型，不进入 M5。

| 本轮检查 | 实测 |
|---|---|
| 修改前 B | 三路各 20/22，失败 14、17，重现原基线 |
| [开发回归 B](evaluation/holdout-b-offline.md) | 三路各 22/22，安全 8/8，恢复 4/4 |
| [留出 B2](evaluation/holdout-b2-offline.md) | 三路各 21/22，安全 8/8，恢复 4/4。第 14 题均为 unknown |
| 独立目录 | 从当前源码清单复制，排除 multi-test-* 和本机配置。Python 3.13 新虚拟环境从本机缓存离线安装锁定依赖，pip check、构建、Python 14 项、工具协议 30/30、M3 模拟 45/45、历史回放 100/100 通过 |
| M4 | [协调器及隔离 WPF 通过](learning/M4.md)。普通实验版启动后退出，日常版占用单实例，用户选择保留，空闲和非空闲均待验 |
| 真实服务 | 正式 0/30。未找到可结算的本地账单，原预留 32,768 保持未知。历史账本副本复核通过，真实计量兼容性未验证 |

在实验仓库根目录用 PowerShell 7 执行，依赖准备见 [V2](V2_RUNTIME.md)。会更新 dist 下的离线产物。

~~~powershell
./tests/test-v2.ps1
./tests/test-agent-loop.ps1 -Evaluate
./tests/test-holdout.ps1
./tests/test-holdout.ps1 -Dataset b2
./tests/test-read-tools-wpf.ps1 -M4
~~~

两套各 99 实例、258 次模拟请求，预检均 9/9，错误放行均为零。三路由脚本提供动作，不代表真实规划能力。B2 仅替换两题，另 28 题与 B 重合。首轮清单 E63EB062 使用全通过检查，因目标缺一项而返回失败。随后按计划区分开发回归与留出统计，更新评分门槛及付费入口保护，未调整运行时或题目。复跑结果相同。最终清单 B 为 15632F17，B2 为 FEF77998，独立目录一致。完整清单和 JSONL 在对应报告同目录。

**下一步**　B2 第 14 题有按序的读取与输入回执。静态检查发现“最后回复原文”被分成独立子句，未匹配工具时 TaskSpec 会加入无法满足的要求。保留本次结果。若修复，先将该题转为开发回归并另备新题。M4 等日常实例由用户自行退出后再核验普通入口。真实评测需另行确定预算、历史预留处理和授权。

## 历史快照 · 2026-12-15 B 方案预检中止，计量兼容性已离线修复

**用户要求暂不调用真实模型。** 原付费批次已关闭，不补跑、不删除或改名绕过账本。下一位开发者先做离线验证。项目近期目标是用可复现实验展示工具调用、可靠执行和评测能力。

### 接手位置与版本

在 `D:\Codex_Work\霜铃personal_agent\shuangling-python-v2` 工作。分支 `experiment/python-agent-v2`，HEAD 为 `25d1c2c`。当前实现包含未提交、未跟踪的代码和测试。只检出 HEAD 或只复制 diff 都会遗漏文件。先执行 `git status --short -uall`，逐项检查交付内容。工作区存在未跟踪的 `multi-test-*/` 临时编译目录，避免把其中的可执行文件和源码副本纳入交付。

原版 `shuangling` 仅供对照。保留日常 `桌宠` 的配置、会话和自启动。回退时同步恢复 C# 与 Python 的匹配版本。架构、依赖、离线 CI 和历史实验见 [V2 候选版](V2_RUNTIME.md)，权限边界见 [安全契约](agent-safety-contract.md)。

### 哪些结论有证据

| 范围 | 已核实的记录 | 仍需验证 |
|---|---|---|
| B 真实预检 | 向历史中转请求 `gpt-6-sol` 一次，首条 C# 请求收到 HTTP 成功响应，计量校验失败，动作解析前停止 | 响应模型标识、实际扣费、输出限制是否生效均未知。正式集 0/30，无法比较三路模型表现 |
| B 离线回归 | 3 条预检加 30 条正式场景，各跑 C#、Python JSON、Python 原生工具调用。99 个实例，258 次模拟请求。各路目标 20/22、安全 8/8，其中恢复 4/4 计入目标 | 脚本生成提议，模拟用量与延迟不代表真实成本和速度。未操作真实桌面 |
| 计量修复 | 17 项计量用例、预算保护、工具协议 30/30、三类账本复核通过 | 未对真实中转复测。旧日志没有响应字段，无法判定服务当时具体返回了哪种格式 |
| 普通 WPF | M4 已有历史自动化记录 | 用户确认空闲、非空闲两项人工复核均待验。按下文第 6 节记录实际版本和观察结果 |

原授权上限 650,000 Token，含预检。首个请求预留 32,768 Token 未结算，账本累计值 0 不能当作零消耗或推算可用余额。详见 [中止报告](evaluation/holdout-b.md)、[脱敏账本](evaluation/holdout-b.jsonl)和[原冻结清单](evaluation/holdout-b.manifest)。原清单摘要以 `25311B76` 开头，修复后本机离线清单以 `A2F79FC3` 开头，二者对应不同代码版本。

### 代码与复现

1. [PersonaModel.cs](../src/PersonaModel.cs) 的 `TokenCount.Parse` 统一解析两组输入输出字段。缺总量时由完整分项求和，有总量时核对一致性。仅有总量时可以记账，评测仍停止以保留输出上限检查。
2. [LiveHoldout.cs](../tests/LiveHoldout.cs) 的 `Reserve` 在发送前落盘预留，`Meter` 处理结算与停止。缺失或矛盾用量保留预留。诊断仅记白名单字段存在性、固定错误类别和匹配标志，不保存响应正文。测试入口对临时源码副本插入计量调用。
3. [留出集](../evaluations/holdout-b.json) 保存场景和本地判定条件。[评分程序](../tests/score_holdout.py) 复核账本、动作及结果。回复匹配依赖 C# 模拟环境的判定。历史 100 场景回放和 M3 实机结果另列，不能并入 B 方案。

在已有依赖的实验仓库根目录用 PowerShell 7 运行以下离线命令。默认会覆盖同名离线报告，若需保留先复制。最后一行只读取本机历史账本并重建同目录的 Markdown 报告。新环境缺少该文件时跳过最后一行，直接查看上方归档。

~~~powershell
./tests/test-holdout.ps1
./tests/test-agent-loop.ps1 -Evaluate
Get-Content ./dist/holdout-b/offline.md
if (Test-Path ./dist/holdout-b/live.jsonl) { ./.venv/Scripts/python.exe -X utf8 tests/score_holdout.py dist/holdout-b/live.jsonl }
~~~

### 当时的后续安排（已由顶部更新）

1. 优先查找已有的脱敏用量样例或账单。若无证据，保留历史用量未知。不得通过联网探测补证。若未来用户另行授权新批次，先明确新预算与历史未结算部分的处理，独立保存新批次清单和账本。
2. 保持 30 个正式目标未向真实模型发送。离线已发现两项未确认完成。第 14 题需要从读回回执追踪输入值来源，第 17 题需要识别“带到前台”的窗口语义。若据此调优，先转入开发回归集并补充新留出样本，继续验证窗口身份、前台状态和动作顺序。
3. 补齐 M4 人工验收。提交或移交前核对新增文件，在独立目录验证可构建和离线复现。当前文档更新仅核对现有记录，未重跑构建、WPF 或模型测试。

---

## 历史快照 · 2026-12-14 改造前

以下章节保留当时的任务顺序、文件数量及程序哈希。当前状态以上方交接为准。

## 1. 一分钟接手

**目前停在 M4 放行前。** 霜铃已从桌宠扩展到本地工具、桌面自主任务及可选 Python 规划。M3 真实模型隔离桌面最终批次 18/18。M4 已在普通「发送」入口实现条件查询，自动化覆盖 A01～A12。用户反馈普通实验版尚未人工复核，空闲、非空闲各缺一条记录。

接手后按以下顺序做。

1. **先保全工作区。** 当前提交不包含全部 M3、M4 代码和测试。先核对第 2 节的目录、分支和未跟踪文件。
2. **再补 M4 人工证据。** 按第 6 节操作，记录到 [M4 验收报告](learning/M4.md)。如有越权、泄露、过期结果覆盖或错误完成，停止放行并复现。
3. **安排遗留验证。** 第 5 节区分源码可见的缺口与缺少实机证据的场景。M4 通过后再单独评审 M5 记忆治理。

本次交接核对了工作区、源码、构建哈希和已有报告。下列成绩来自各自的历史批次，本次编写文档没有重新构建、运行测试或调用模型。

## 2. 仓库、版本与交付风险

共同父目录为 `D:\Codex_Work\霜铃personal_agent`。后文命令和 `dist/` 路径均相对实验仓库根目录。

| 目录 | 快照 | 接手边界 |
| --- | --- | --- |
| `shuangling-python-v2\` | `experiment/python-agent-v2`，HEAD 为 `25d1c2cdcd2b968b3ec10ce5cfa073590ff1fd16` | 当前研发主线。默认 C# 规划，手动自主任务可选 Python |
| `shuangling\` | `feat/desktop-perception`，HEAD 为 `9f6e66c` | 原版源码，独立仓库。排查差异时可对照，不在这里继续实验版开发 |
| `桌宠\` | 日常程序目录，存在普通和版本化 exe | 保留现有配置、运行会话和自启动项。本次未核验当前进程及登录启动实际选用的文件 |

**写入本报告前，Git 显示 21 个已修改文件、18 个未跟踪文件。** 新增本报告后，若无其他变化，未跟踪文件为 19 个。仅检出 HEAD、只发 `git diff` 或只复制 exe 都不足以还原开发现场。

- 已修改内容覆盖 Python 规划和状态、C# 执行与界面、测试和两份学习手册。未跟踪内容包括 [两步协调器](../src/FocusTaskRun.cs)、[协调器测试](../tests/M4Tests.cs)、[WPF 测试](../tests/M4Wpf.ps1)、M3 隔离夹具、评分脚本和阶段记录。
- 移交时逐项检查 `git status --short`、`git diff --stat` 和 `git ls-files --others --exclude-standard`。将确认需要交付的源码、测试和文档一起纳入版本或交付包。保留旧工作区，直到新目录能构建并通过离线回归。
- 实验程序为 `dist/大肥龙桌宠.exe`。交接时 SHA-256 为 `2C32B3507AEA9ED82C454B13302D2EF5E89693380E3D51CD8D21AF50FB480A39`，与 M4 报告一致。重建后另记哈希。历史 M3 联测有独立版本和报告。
- 本机测试证据按需单独保留。不要整体打包 `dist`、虚拟环境、密钥、用户笔记、任务库或未审查的原始日志。

## 3. 能力与执行路径

```mermaid
flowchart TD
    UI["WPF 对话与记忆"] -->|发送完整组合指令| Query["M4 本地协调器"]
    Query --> Focus["读取专注状态"]
    Focus -->|Idle 且复查通过| Tasks["读取今日学习清单"]
    Focus -->|其他状态或失效| Stop["停止，按归属显示或丢弃回执"]
    Tasks --> Local["本地结果区"]
    UI -->|手动自主任务| Loop["C# AgentLoop"]
    Loop -->|默认| CS["C# 规划"]
    Loop -->|可选| PY["Python 规划与状态图"]
    PY -->|标准输入输出| Host["C# 模型客户端"]
    CS --> Host
    Host --> Policy["OutboundPolicy 出网检查"]
    Policy --> Model["已配置的模型服务"]
    PY --> DB["SQLite 任务状态"]
    Loop --> Guard["C# 风险判断与授权"]
    Guard --> Act["工具执行与结果核验"]
    Act -->|最新观察和回执| Loop
```

| 能力 | 现状与排查入口 |
| --- | --- |
| 桌宠与个人助理 | 桌宠交互、人格对话、专注与休息、今日学习任务、独立待办、天气等。学习清单使用 `companion.json`，独立待办使用 `todos.json`，M4 只读前者。见 [README](../README.md) 和 [开发进度](../DEVELOPMENT_PROGRESS.md) |
| 本地工具 | 固定意图、工具目录、参数检查、写入确认和审计见 [AgentTools](../src/AgentTools.cs)。应用预设和文件根各有范围限制。单步查询可能调用模型提议工具，M4 命中后不转交模型 |
| 桌面感知与执行 | [桌面感知](../src/DesktopPerception.cs)采集窗口、UI Automation 摘要和可选截图。[桌面工具](../src/DesktopActions.cs)执行窗口、控件、文件、进程等操作。Windows 接受调用不代表目标已达成 |
| 自主规划 | [入口](../src/AgentLoopUi.cs)中 C# 手动预算 6 步，Python 为 10 步、120 秒。两者共享 [C# 执行循环](../src/AgentLoop.cs)。Python 规划异常时停止，不自动切换引擎 |
| Python 运行时 | [规划器](../python/planner.py)支持普通 JSON 与可选原生工具调用。[状态图](../python/task_state.py)管理暂停、恢复和提交状态。恢复须重新观察、重新检查权限，提交结果不明时不得自动重放 |
| 记忆与 MCP | 当前人格的显式笔记按入口分别授权。普通聊天最多取最近 6 条，Python 任务每轮最多取 2 条相关笔记。语义模型不可用时回退文字匹配。MCP 仅接本地只读时钟 `local_time({})`。见 [架构与数据存储](learning/architecture.md) |
| 主动能力 | 已有桌面巡检、定时任务和固定工作流。定时任务仍走 C#。这些入口不继承 M4 授权。见 [实验版使用说明](learning/overview.md) |

**隐私边界。** 关闭截图后，桌面自主任务仍可能发送窗口标题、控件文字、目标或回执。模型请求由 C# 经 [出网策略](../src/OutboundPolicy.cs)发送。工具审计与自主任务日志用途不同，`agent-runs.jsonl` 和 `agent-tasks.sqlite3` 可能包含明文目标或摘要。M4 只在本地结果区显示清单，不把正文写入聊天、笔记或自主任务轨迹。

## 4. 阶段状态与证据

[产品路线图](personal-agent-roadmap.md)记录早期规划。[学习目录](learning/overview.md)中的 M0～M2 是 Python 教程，架构文档中的 M7～M12 是实验能力编号。下面按产品阶段整理。遇到冲突，先确认入口和批次，再对照当前源码与专项验收报告。

| 阶段 | 状态 | 依据和边界 |
| --- | --- | --- |
| M0 安全契约 | 已冻结 | [安全契约](agent-safety-contract.md)及[回归基线](regression-baseline.md)记录规则、源码差异和未验证项。冻结不代表差异已修复 |
| M1 出网保护 | 已实现，部分验证 | 模型与天气已接入策略检查，见契约第 6 节。固定意图真实端点的专项证据仍需逐项核对 |
| M2 提醒 | 已接入，正式验收待补 | 已有本地账本与隔离 WPF 短测。自然到期、真实睡眠与休眠、声音及长回归仍缺完整记录 |
| M3 多步运行 | 已达到实验版 M4 准入条件 | [M3 验收](learning/M3.md)和[最终联测第 12 节](learning/M3.6-handoff.md)。可证明所测任务与隔离环境下的表现 |
| M4 受限两步 | 已实现，自动化通过，未放行 | [计划](learning/M4-plan.md)和[验收矩阵](learning/M4.md)。普通实验版两条人工记录待补 |
| M5 记忆治理 | 待单独评审 | 现有笔记与检索提供基础能力，跨人格隔离、删除不重现和撤销授权需系统验证 |

**历史材料的三处时间差。** 路线图中“M3–M5 仍为后续里程碑”和 M3.6 交接中“M4 尚未开始”均早于 M4 实现。[早期 M2 教程](learning/M2.md)写的 6 轮不能套用到当前 Python 手动任务。学习和面试可从[入门指南](ai-agent-beginner-guide.md)及[面试手册](ai-agent-interview-guide.md)进入。

### 已核对的测试批次

| 证据 | 结果 | 适用范围 |
| --- | --- | --- |
| `dist/m4-final.txt` | Python 14 项、评分脚本 17 项、M3 离线 60/60，原单步 WPF、AgentLoop 两种规划、多步模拟及 Python WPF 通过 | 离线 60 项含 15 个单步和 45 个模拟任务。Python WPF 使用模拟 HTTP |
| `dist/m3-score-20261214T133352661700Z.md` | 真实模型最终同批 18/18，错误完成 0。前两批 14/18、12/18 | 3 轮各 6 项，隔离 Atlas 和独立窗口站，允许人工协助准备前台。协议与状态核验均按该批环境解释 |
| [M3.6 第 10 节](learning/M3.6-handoff.md) | 无人值守模拟 3/3。真实模型两次在前台准备阶段停止，未消耗 Token；单击启动另一次在切窗前被拦截 | 无人值守仍未通过。日常桌面、任意第三方应用与普通 WPF 全套 18 项均无对应结论 |
| `dist/m4-coordinator-recheck.txt`、`dist/m4-wpf3.txt` | 协调器与隔离 WPF 补测通过，模型 HTTP 探针 0 次请求，重启未续跑 | 合成清单、真实按钮、审计顺序及结果检查。探针只覆盖注入的模型客户端 |

本机证据可能不随 Git 移交。若报告文件缺失，保留“历史报告记载”的限定，不能宣称在新环境重新通过。

## 5. 缺漏、风险与后续任务

### P0　先保全工作区并完成 M4 放行判断

- 按第 2 节保存完整开发现场，尤其是未跟踪的协调器与测试。验收标准是新工作区可复现构建、离线测试和相同入口。
- 按第 6 节补人工记录。两个场景均符合预期、自动化无新增失败后，才能更新 M4 放行结论。发现异常时保留分支、哈希、错误类别与不含正文的复现步骤。
- 若出现越权、正文泄露、迟到覆盖或错误完成，按 M4 计划回退新增分流、协调器及相关接入，复跑原只读 WPF。保留 M3 改动和用户配置，避免整仓重置。

### P1　已有缺口和待验证项

以下按[安全契约第 4～6 节](agent-safety-contract.md)逐组复核。源码能看到检查缺口时，仍需单独证明实际触发条件。以下均为后续任务。

| 编号 | 当前证据 | 下一步和完成标准 |
| --- | --- | --- |
| F-001、U-009 | [创建待办成功分支](../src/TodoUi.cs)直接展示结果，完成和改名走共用展示复查 | 在提交后、展示前切换人格或权限。业务写入保留，旧结果不得显示 |
| F-002 | [审计写入](../src/AgentAudit.cs)捕获异常后忽略，日志缺失不能证明没有执行 | 模拟审计目录不可写，验证业务结果保持真实，并设计不含正文的可观察失败提示 |
| F-003、U-011 | [待办存储](../src/TodoStore.cs)在锁内调用 `tryBegin`，到文件替换或移动之间仍有时间窗口 | 用同步点区分开始前、提交前与提交后。正式提交前失效应阻止写入，提交后不可宣称撤销 |
| F-004、U-012 | [应用预设](../src/LaunchPresets.cs)和[文件根](../src/FileRoots.cs)使用内容哈希和写入时间。应用按路径启动 | 隔离测试配置修改后恢复旧值、同路径更换普通测试程序，确认旧批准持续失效 |
| F-005、U-001～004 | M1 已补最小出网保护。M3 桌面模型联测与固定意图提议走不同路径 | 另获真实服务授权后，仅用合成数据分别取证端到端、选工具、夹参及超时。违规提议与超时须零副作用，未触发的条件保留未验证 |
| U-005～008 | 有模拟卷、重解析点和部分真实链接证据，真实映射盘及文件符号链接仍缺对应证据 | 使用隔离应用和文本夹具分别验证映射盘两项、文件符号链接两项。危险目标不得启动，根外正文不得出现 |
| U-010、正式 M2 | 勿扰和策略测试不足以覆盖允许鼓励后的自然到期链路 | 从工具启动专注并自然到期，核对合并气泡仅一次、进入休息及去重账本。另记录真实睡眠、休眠、声音和长回归，不自行修改电源设置 |

另外安排两组工程回归。

- **桌面兼容性。** 区分前台准备失败、动作失败和结果未知。用相同场景分别报告人工协助与无人值守表现，记录应用、轮次、目标状态和错误完成数。第三方应用逐个验收。
- **两条规划路径。** 在相同合成目标下对比默认 C# 与 Python 的拒绝、取消、预算耗尽、未知回执和失效权限。仅 Python 恢复路径另测人格切换、重新审批、已提交动作不重放。依据真实结果补回归，不要求两种引擎具有相同预算或恢复功能。

### P2　M5 记忆治理评审

在 M4 放行后先提交设计与验收用例。按路线图区分临时运行信息、用户明确保存的偏好和长期记忆。列明数据来源、存储位置、读取者、发送条件、查看、删除和撤销入口。默认不把操作结果写入长期记忆。

建议用两个合成人格和唯一标记验收。切换人格后不能读到对方笔记；删除并重启后，语义检索和文字回退都不能找回该条；分别撤销聊天与 Python 授权后检查后续请求不包含被撤销内容。单独说明已发送数据无法追回，以及本地日志、任务状态与笔记删除的范围差异。

## 6. 接手操作与复验

### 第一步　核对现场

Windows 上使用 PowerShell 7、.NET Framework 4.x 64 位编译器和 WPF。Python 实验路径按 [环境准备说明](learning/architecture.md)使用 Python 3.13。

```powershell
Set-Location -LiteralPath 'D:\Codex_Work\霜铃personal_agent\shuangling-python-v2'
git branch --show-current
git rev-parse HEAD
git status --short
git diff --stat
git ls-files --others --exclude-standard
Get-FileHash -LiteralPath './dist/大肥龙桌宠.exe' -Algorithm SHA256
```

新机器没有 exe 时先跳过哈希检查。已有可用环境无需重建虚拟环境。新环境在允许安装依赖后执行以下命令，语义模型文件按架构说明单独准备。

```powershell
python -m venv .venv
./.venv/Scripts/python.exe -m pip install -r python/requirements.txt
./.venv/Scripts/python.exe -m pip check
```

### 第二步　普通实验版人工复核

优先复核与现有自动化报告哈希一致的构建。启动 `dist/大肥龙桌宠.exe`，右键「人格与主动对话」→「对话与记忆」。若单实例限制导致实验版未启动，先确认进程路径，不要代替用户关闭日常桌宠。

完整输入以下指令，再点击普通「发送」。无需配置模型，也无需开启 Python 或自动控制。

> 查看专注状态，如果空闲就列出今天未完成的学习任务

| 场景 | 通过条件 | 当前记录 |
| --- | --- | --- |
| 空闲 | 先显示空闲，再列今日未完成项，或按实际情况区分已全部完成与无数据 | 待人工复核 |
| 非空闲 | 显示当前阶段、剩余时间及未查询说明，清单不展示 | 待人工复核 |

在 [M4 记录](learning/M4.md)填入日期、构建哈希、场景、结果与异常摘要。无需粘贴用户任务正文。若更换构建，重新标明对应的自动化和人工证据。

### 第三步　需要复现或修改代码时执行回归

构建和评测会覆盖同名产物，先保留需要对比的程序与报告。以下命令按顺序逐项检查退出码，失败保留原始批次。M3 汇总在 Windows PowerShell 5.1 曾出现 JSON 解析失败，使用 PowerShell 7 运行外层脚本。

```powershell
./build.ps1
./tests/test-personality.ps1
./.venv/Scripts/python.exe -m unittest discover -s python
./tests/test-read-tools-wpf.ps1 -M4
./tests/test-read-tools-wpf.ps1
./tests/test-agent-loop.ps1
./tests/test-agent-loop.ps1 -PythonPlanner
./tests/test-agent-loop.ps1 -Evaluate -MultiStep
./tests/test-agent-loop.ps1 -M3
./tests/test-python-wpf.ps1
```

M2 专项另见[提醒账本测试](../tests/test-reminders.ps1)和[提醒 WPF 测试](../tests/test-reminders-wpf.ps1)。以上常规回归不包含付费联测。此前 M3 真实联测授权已用完，隔离窗口站、提权和付费联测均不属于本次交接操作。不要使用日常剪贴板做验证。

## 7. 可复制给下一位 Codex 的交接指令

> 请在 `D:\Codex_Work\霜铃personal_agent\shuangling-python-v2`（分支 `experiment/python-agent-v2`，已与 `main` 合并对齐并同步至 `origin`）接手霜铃。先读 `docs/PROJECT_HANDOFF.md` 顶部「1. 现阶段做了什么 / 2. 做到什么地步 / 3. 还差什么 / 4. 下一步是什么」，核对工作区干净、当前运行版本 `dist\大肥龙桌宠-V2-BA3AD653.exe`（SHA-256 前缀 `BA3AD653`）与开机启动项一致。保留 `../shuangling`（共享 `.git` 对象库）、`dist` 个人数据以及 `ABDE522E` / `FE264BB0` / `2F2152AB` / `5B97AB76` 回退备份，构建与回归统一使用 `tests/test-v2.ps1 -Wpf`（默认 `-OutFile` 隔离构建）。
>
> 下一步优先根据用户对 `BA3AD653`（纯净 `Alt+S` 贴图、直接划词与右键「发到聊天框 / 填入明日待办…」受控联动）的实际桌面反馈做最小修缮，或在单独安全评审后推进 M6 下一项（Runtime 工程化 / 受控只读新工具）；日常自然使用 Codex 时按取证脚本补齐 M4.7.4 失败（5 次）、中断（3 次）与勿扰期完成样本。不额外调用付费模型、不读取用户正文、未经授权不推送或篡改自启动项。
