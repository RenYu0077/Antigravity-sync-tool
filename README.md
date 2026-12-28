# Antigravity Sync Tool（Antigravity 对话记录中转工具）

一个轻量级、单文件、免安装的 Windows 桌面小工具，用于通过 **OneDrive、U 盘、移动硬盘或任意文件夹** 在多台电脑之间安全中转同步 **Google Antigravity** 的本地对话记录，并支持**导入前自动备份与一键回退**。

A lightweight, single-file, zero-dependency Windows WPF utility for syncing local **Google Antigravity** conversation history across PCs via OneDrive, USB drives, or any folder—with automatic pre-import snapshots and one-click rollback.

---

## 核心特性 / Features

- **自动识别本机目录**：固定检测 `%USERPROFILE%\.gemini\antigravity`，实时显示对话文件数、Brain 产物目录数与索引数据库状态。
- **客户端进程防冲突检测与一键关闭**：实时监控 Antigravity 客户端是否正在运行，防止读写冲突或数据库损坏；状态灯下方提供 **【一键关闭客户端】** 按钮（先尝试正常关闭保存数据，超时再强制结束）。
- **任意中转站支持**：首次使用自由浏览选择中转目录（OneDrive、U 盘、移动硬盘、NAS 等），之后按本机自动记住路径。
- **增量镜像导出 / 导入与双向防呆**：
  - **导出到中转站**：支持**增量镜像同步**（2 秒时间戳容差，跳过未变化文件以减少 OneDrive 重复上传，并可选删除中转站里的多余文件）。
  - **从中转站导入本机**：支持 **增量导入本机（保留本机的对话）** 与 **完全覆盖本机（增量镜像）** 两种模式，可选同步对话列表索引 `conversation_summaries.db`。
  - **智能方向提示与防误操作保护**：基于真实文件差异对比提示推荐方向，并在逆向误导出/误导入时弹出勾选解锁警告框（默认推荐取消）。
- **备份点管理与一键回退**：每次导入或回退前都会自动创建本地快照（存储在 `%LOCALAPPDATA%\AntigravitySyncTool\backups`），导入后如有异常可随时一键退回。
- **单文件绿色版**：仅约 215 KB，基于 Windows 内置 .NET Framework 4.x WPF 编译，无需安装任何运行库，A/B 电脑直接拷贝单个 `.exe` 即可运行。
- **Win11 云母毛玻璃与丝滑动画**：支持 Windows 11 原生 DWM 亚克力/云母毛玻璃质感、高对比弹性滑动标签页、状态灯呼吸脉冲与按钮悬停微浮起动效。

---

## 更新日志 / Changelog

- **v1.2.0**：状态灯下方新增【一键关闭客户端】按钮；导出/导入拆分为左右双栏并优化选项文案与点击热区防误触；升级为真实增量镜像同步（2 秒时间戳容差，跳过未变化文件避免 OneDrive 重复上传，并支持删除多余文件）；新增实时智能同步方向提示（基于真实文件差异对比）及双向防误导出/防误导入勾选解锁警告弹窗；弱化本机统计、红框强化中转站最新导出时间与来源电脑信息，去掉多余副标题。
- **v1.1.0**：全新 Win11 云母冰晶毛玻璃界面（原生 DWM 透明模糊 + 流动光晕背景）、高对比弹性滑动双标签栏、标签切换淡入上浮过渡、状态呼吸灯与按钮悬停微动效。
- **v1.0.0**：首个正式版，支持本机目录自动识别、任意中转目录记忆、增量导出/导入、导入前自动备份与一键回退。

---

## 快速使用 / Quick Start

1. 前往右侧 **[Releases](https://github.com/RenYu0077/Antigravity-sync-tool/releases)** 页面下载最新的 `AntigravitySyncTool.exe`。
2. **完全关闭 Antigravity 客户端**（若正在运行，可直接点击工具右上角的 **【一键关闭客户端】**，确认状态变为绿色“客户端已关闭”）。
3. 首次运行点击 **【浏览...】** 选择你的中转目录（如 OneDrive 中的某个文件夹或 U 盘目录）。
4. 在电脑 A 点击 **【导出到中转站】**；等 OneDrive 同步完成（或插上 U 盘）后，在电脑 B 点击 **【从中转站导入本机】**。
5. 若导入后打开 Antigravity 发现异常，关闭客户端后切到 **【备份回退与日志】** 标签页，选中导入前的备份点点击 **【一键回退到此备份点】** 即可恢复。

---

## 从源码编译 / Build from Source

无需安装 Visual Studio 或 .NET SDK，在任意 Windows 10 / 11 电脑上直接双击运行 [`build.bat`](build.bat) 即可编译生成单文件 `AntigravitySyncTool.exe`：

```bat
build.bat
```

项目文件说明：
- `Program.cs`：完整 C# / WPF 源代码
- `app.ico`：多分辨率应用图标
- `build.bat`：一键编译脚本（调用系统自带 `.NET Framework 4.0 csc.exe`）

---

## 开源协议 / License

本项目基于 [MIT License](LICENSE) 开源。
