# OK-Manager

基于 **C# (.NET 10, x64) + Avalonia UI 12 (MVVM / Fluent2)** 构建的 Windows 自动化脚本管理工具，支持统一安装、更新与运行各类自动化脚本（如 OK-WW、MAA），并可在**主桌面**或隔离的 **Windows 子会话（Child Session）** 中执行。

## 核心特性

- **声明式脚本配置（`scripts/*.json`）**：通过 JSON 配置脚本仓库来源（GitHub Releases 或直链）、资源匹配规则（`.zip` / `.7z` / `.exe` / `.msi`）、安装目录、启动参数、管理员权限及子会话支持情况；内置 `MAA` 与 `OK-WW` 示例配置。
- **安装与更新管理**：对接 GitHub Releases API 自动检测最新版本，支持带进度的流式下载、`.zip`/`.7z` 自动解压（支持防路径穿越与单层目录展平）以及 Inno Setup / NSIS / MSI 静默安装。
- **执行引擎与任务队列**：支持单脚本运行与顺序队列执行，内置实时日志流与按天本地日志持久化；所有子进程均绑定 Windows Job Object（`JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE`），停止时彻底清理整个进程树。
- **Windows 子会话隔离运行**：
  - 一键检测并修复 Windows 64 位、子会话功能（`WTSEnableChildSessions`）及系统服务（`TermService`、`Schedule`）。
  - 通过独立 STA 线程承载本地回环 RDP（`ConnectToChildSession = true`），支持分辨率预设与无节流「显示/隐藏预览」。
  - 通过轻量级子会话运行代理（`ScriptManager.Agent`）与主程序经本地命名管道通信，无需常驻 Windows 服务。
- **纯简体中文界面与 UAC 权限**：默认以管理员权限（`requireAdministrator`）启动，支持深色 / 浅色 / 跟随系统主题切换。

## 项目结构

```text
ScriptManager.sln
├── scripts/                    # 声明式脚本清单（maa.json, ok-ww.json）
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
