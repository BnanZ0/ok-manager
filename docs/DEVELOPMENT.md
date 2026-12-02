# 开发者文档

面向想要参与开发、自行编译或添加项目配置的用户。使用说明请看 [README](../README.md)。

基于 **C# (.NET 10, x64) + Avalonia UI 12 (MVVM / Fluent2)** 构建的 Windows 自动化脚本管理工具，支持统一安装、更新与运行各类自动化脚本（如 OK-WW、MAA、三月七小助手），并可在**主桌面**或隔离的 **Windows 子会话（Child Session）** 中执行。

## 核心特性

- **声明式脚本配置（`scripts/*.json`）**：通过 JSON 配置脚本仓库来源（GitHub Releases 或直链）、资源匹配规则（`.zip` / `.7z` / `.exe` / `.msi`）、安装目录、启动参数、管理员权限及子会话支持情况；内置项目配置均位于该目录；仅 ok-script 项目（`"isOkScript": true`）可从本地 Git Clone 源码添加，`queueExecutable` / `queueArguments` 可为队列指定单独的命令行程序。
- **安装与更新管理**：对接 GitHub Releases API 自动检测最新版本，支持带进度的流式下载、`.zip`/`.7z` 自动解压（支持防路径穿越与单层目录展平）以及 Inno Setup / NSIS / MSI 静默安装。
- **运行报告**：运行时按设置的间隔截取项目自身窗口（无界面运行时跳过）与 `gameWindow` 指定的游戏窗口（主桌面由 OK-Manager 截取，子会话由代理在会话内截取），检测画面长时间无变化、日志长时间无输出与报错，结束后在 `logs/reports/<项目>-<时间>/report.html` 生成报告；平稳时段的截图会被精简，卡住与报错前后的截图全部保留，每个项目保留最近 20 份。
- **执行引擎与任务队列**：支持单脚本运行与顺序队列执行，内置实时日志流与按天本地日志持久化；所有子进程均绑定 Windows Job Object（`JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE`），停止时彻底清理整个进程树。
- **Windows 子会话隔离运行**：
  - 一键检测并修复 Windows 64 位、子会话功能（`WTSEnableChildSessions`）及系统服务（`TermService`、`Schedule`）。
  - 通过独立 STA 线程承载本地回环 RDP（`ConnectToChildSession = true`），支持分辨率预设与无节流「显示/隐藏预览」。
  - 通过轻量级子会话运行代理（`ScriptManager.Agent`）与主程序经本地命名管道通信，无需常驻 Windows 服务。
- **多语言界面与 UAC 权限**：支持简体中文 / 繁体中文 / English（`ScriptManager.Core/Localization`）；默认以管理员权限（`requireAdministrator`）启动，支持深色 / 浅色 / 跟随系统主题切换。

## 项目结构

```text
ScriptManager.sln
├── scripts/                    # 声明式脚本清单（每个项目一个 JSON）与图标
├── src/
│   ├── ScriptManager.Core/     # 模型、配置加载、GitHub 更新、安装器、运行器与命名管道协议
│   ├── ScriptManager.Win32/    # Job Object、WTS 子会话检测修复、回环 RDP 宿主、子会话启动器
│   ├── ScriptManager.Agent/    # 运行在子会话内的轻量级命名管道代理
│   └── ScriptManager.App/      # Avalonia 12 MVVM 桌面应用
└── tests/
    └── ScriptManager.Tests/    # xUnit 单元测试与端到端管道测试
```

## 构建与测试

环境要求：Windows 10/11 (x64)、[.NET 10 SDK](https://dotnet.microsoft.com/)。

```powershell
# 编译解决方案
dotnet build ScriptManager.sln

# 运行测试
dotnet test ScriptManager.sln

# 运行应用（将弹出 UAC 提权确认）
dotnet run --project src/ScriptManager.App/ScriptManager.App.csproj
```

## 发布与更新

版本号统一在 `Directory.Build.props` 中维护，发布时由 git 标签覆盖。

1. 在 `CHANGELOG.zh-CN.md` 与 `CHANGELOG.md` 顶部新增 `## vX.Y.Z (YYYY-MM-DD)` 小节（格式与 ok-wuthering-waves 一致）。
2. 推送标签 `vX.Y.Z`，GitHub Actions（`.github/workflows/build.yml`）会测试、打包并发布 Release：
   - `OK-Manager-vX.Y.Z-setup.exe`：完整安装包（Inno Setup，`installer/ok-manager.iss`）
   - `OK-Manager-vX.Y.Z-update.7z`：更新包，只含相对上一个 Release 有变化的文件（通常仅几百 KB；.NET 运行时等未变化的文件不包含在内）及完整文件清单
   - `OK-Manager-vX.Y.Z-full.7z`：完整包（整个程序目录），更新包不够用时的后备，也可作绿色版使用
   - `OK-Manager-vX.Y.Z-files.json`：文件清单（含 SHA-256），下一个版本据此计算更新包
   - Release 说明由 `.github/scripts/generate_release_notes.py` 从两份更新日志中提取；标签缺少对应小节时发布会失败。
3. 用户在「设置 → OK-Manager 更新」中检查更新，界面会显示当前版本之后所有版本的更新日志；确认后下载更新包并校验 SHA-256，再按清单核对本地其余文件的哈希。若用户跳过了更改过其他文件的版本，则自动改为下载完整包。最后替换程序文件并自动重启。已安装的项目、`state.json`、日志与下载目录不会被改动。

.NET SDK 版本固定在 `global.json`，因此运行时只会在主动升级 SDK 的那个版本进入更新包。

本地打包（需要 7-Zip 与 [Inno Setup 6](https://jrsoftware.org/isinfo.php)，或加 `-SkipSetup` 跳过安装包；`-BaseManifest` 指向上一版本的 `-files.json` 才会生成更新包）：

```powershell
powershell -ExecutionPolicy Bypass -File tools\build-release.ps1 -Version 1.2.3 -BaseManifest .\OK-Manager-v1.2.2-files.json
```
