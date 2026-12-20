# 霜铃 V2 开发与交付指南

面向接手开发者与维护者。本文档说明如何区分三个版本、组织源码与构建入口、分层执行离线测试、生成受控发布包，以及理解托管 CI 与本机交互桌面的覆盖边界。

## 先区分三个版本

| 版本 | 位置 / 来源 | 包含能力 | 数据与操作边界 |
|---|---|---|---|
| **旧便携版** | GitHub Releases、`release/大肥龙桌宠.exe`、原版目录 `../shuangling/` | 原版桌宠、学习陪伴与基础感知；**不含** V2 Python 规划、M5 记忆治理与贴图联动 | `../shuangling/` 存放共享 Git 对象库（`shuangling-python-v2` 是其 worktree），**严禁删除** |
| **V2 源码候选版** | `shuangling-python-v2` 源码构建输出：`artifacts/大肥龙桌宠.exe`（`csc`）、`artifacts-msbuild-Release/大肥龙桌宠.exe`（`MSBuild`）或 `tools/prepare-release.ps1` 产出的发布目录 | M0～M5、纯净截图贴图与本地离线 RapidOCR、坐窗选边修复、M6 B0～B5 工程化 | 按 EXE 同目录读写数据，报告与测试程序统一隔离在 `artifacts/`；**禁止**指向或覆盖 `dist/` |
| **本机日常版** | `dist/大肥龙桌宠-V2-<SHA8>.exe`（当前运行与自启为 `dist/大肥龙桌宠-V2-19344EEC.exe`） | 已完成本地验证并投入日常使用的个人实例 | 同目录存放 `companion.json`、`agent-audit.log` 等个人数据；开发、测试与打包脚本均不得写入、清空或打包此目录 |

## 目录与模块归属

- `src/`：WPF 主界面、伴侣/待办/人格/Agent 运行时与桌面工具；
  - `src/Modules/Infrastructure/RuntimePaths.cs`：EXE 位置、数据目录与 Python worker 定位（仅接受受支持的目录布局，禁止向上搜索或穿过重解析点）；
  - `src/Modules/Capture/`：截屏（`ScreenCapture.cs`）与本地离线 OCR（`LocalImageOcr.cs`）；
  - `src/Modules/CodexWatch/`：Codex 窗口状态与 UIA 监测（`CodexWatch.cs`）；
  - `src/Modules/Files/`：白名单目录受控关键字检索引擎（`FileSearchEngine.cs`）；
  - `src/BuildInputs.ps1`：脚本构建与组件测试共享的源码收集和桌面引用；
  - `src/Shuangling.Desktop.csproj`（配合根目录 `Shuangling.sln`）：.NET Framework 4.8 标准工程。
- `python/`：可选 Python 规划器、本地 MCP（`clock_server.py`）、常驻 RapidOCR worker（`local_ocr.py`）、依赖清单（`requirements.in` / `requirements.txt`）与只读环境检查（`check_environment.py`）。
- `tools/`：Codex 轮次只读探针（`codex_turn_probe.py`）、受控发布打包与校验（`prepare-release.ps1`）、CI 结果汇总（`summarize-ci.ps1`）。
- `tests/`：统一目录定义（`ArtifactPaths.ps1`）、编译分组（`TestBuild.ps1`）、独立逻辑入口、组件/协议/Agent/留出集评测、隔离 WPF 测试、双构建对照（`test-build-parity.ps1`）与发布包校验测试（`test-release-package.ps1`）。
- `evaluations/`：离线回放与留出集数据集、`score.py` 评分器。

## 环境与 PowerShell 执行提示

- 目标环境：Windows x64、.NET Framework 4.8（本机无需 SDK 时自动回退 Framework64 运行时程序集）、Python 3.13（`.venv`）。
- **PowerShell 5.1 与 PowerShell 7 差异**：
  - 托管 CI 与推荐开发环境使用 `pwsh`（PowerShell 7）；
  - 若本机仅安装了 Windows PowerShell 5.1 且默认执行策略禁止直接运行 `.ps1`，请统一使用：
    `powershell.exe -NoProfile -ExecutionPolicy Bypass -File "<脚本路径>" <参数>`
  - 所有含中文字符的 `.ps1` 文件必须以 **UTF-8 with BOM** 保存，否则 Windows PowerShell 5.1 会误判编码导致语法解析错误。
  - `tests/test-build-parity.ps1`、`tools/prepare-release.ps1` 与 `tools/summarize-ci.ps1` 均已兼容 PowerShell 5.1 与 PowerShell 7+。

## 常用构建与验证命令

以下命令在 `shuangling-python-v2` 根目录执行（PowerShell 5.1 请加上 `powershell.exe -NoProfile -ExecutionPolicy Bypass -File`）。

### 1. 环境检查（只读，不安装依赖）

```powershell
# 新环境首次创建（需联网或离线 wheel 缓存）
python -m venv .venv
./.venv/Scripts/python.exe -m pip install -r python/requirements.txt

# 已有环境完整性检查
./.venv/Scripts/python.exe -I -B python/check_environment.py
./.venv/Scripts/python.exe -m pip check
```

### 2. 双构建与二进制契约对照

```powershell
./build.ps1                # 默认 Framework64 csc -> artifacts/大肥龙桌宠.exe
./build.ps1 -MSBuild       # 标准工程 Release -> artifacts-msbuild-Release/大肥龙桌宠.exe
./tests/test-build-parity.ps1 -LegacyExe ./artifacts/大肥龙桌宠.exe -ProjectExe ./artifacts-msbuild-Release/大肥龙桌宠.exe
```

### 3. 分层测试与评测

| 层次 | 命令 | 说明 |
|---|---|---|
| 独立逻辑（无需 Python/WPF） | `./tests/test-logic.ps1` | 路径隔离、Codex 状态、待办与提醒存储边界 |
| 非 WPF 离线综合回归 | `./tests/test-v2.ps1 -RunId $id -SkipWinOcr` | 托管 CI 同款，覆盖 Python 环境/单测、探针、窗口监测、RapidOCR、AgentLoop、M3 与 Benchmark 100 |
| 全量离线 + 隔离 WPF | `./tests/test-v2.ps1 -Wpf`（可加 `-MSBuild`） | 需要交互式 Windows 桌面，追加 M4/M4Restart、读写工具、Python WPF、提醒、M5、安全缺口、Codex 轮次 4 组、UI 导航、文件浏览/搜索（`test-file-tools-wpf.ps1`、`test-file-search-wpf.ps1`）与贴图联动 |
| 模拟留出集 | `'b','b2','b3' \| ForEach-Object { ./tests/test-holdout.ps1 -RunId $id -Dataset $_ }` | 三路离线模拟与冻结清单校验，真实付费评测保持关闭 |
| 发布包白名单校验 | `./tests/test-release-package.ps1` | 覆盖正常打包、`dist/` 拒写、禁入文件拦截与篡改检测 |

### 4. 生成受控发布包与构建元数据

```powershell
./tools/prepare-release.ps1 -MSBuild -OutDir artifacts/release/candidate
./tools/prepare-release.ps1 -OutDir artifacts/release/candidate -VerifyOnly
```

输出目录仅允许包含白名单交付文件、`BUILD_METADATA.json`（构建时间、模式、版本、Git 提交/脏状态或 `archive`、EXE SHA-256、Python 锁定依赖计数）与 `SHA256SUMS.txt`；严禁指向 `dist/`，也不会包含个人配置、凭据、日志、SQLite 状态、`.venv` 或旧便携版 EXE。

## 托管 CI 与本机交互桌面边界

- **托管 CI（`.github/workflows/offline.yml`，`windows-2022`）**：自动完成 Python 锁定依赖安装与检查、`test-v2.ps1 -SkipWinOcr`、MSBuild 构建与双构建契约对照、Holdout B/B2/B3、`prepare-release.ps1` 与 `test-release-package.ps1`、`dist/` 零写入检查，并生成 `ci-summary.md` 上传工件。
- **仍需本机交互桌面复验**：`test-v2.ps1 -Wpf` 全套隔离 WPF、Windows 内置 OCR 语言包兜底、多显示器 DPI / `Alt+S` 框选 / 托盘外观手测、真实登录自启及 Codex 自然运行样本。

更多工程化阶段记录见 [M6-B0-B1](M6-B0-B1.md)、[M6-B2](M6-B2.md)、[M6-B3](M6-B3.md)、[M6-B4](M6-B4.md)、[M6-B5](M6-B5.md) 与 [开发交接报告](PROJECT_HANDOFF.md)。
