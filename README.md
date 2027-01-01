<div align="center">
  <img src="docs/images/icon.png" alt="GlassDock Icon" width="116" height="116" />
  <h1>GlassDock</h1>
  <p><strong>Windows 原生 macOS 风格透明扁平悬浮工具栏 &amp; 多方案工作区启动器</strong></p>
  <p>
    <a href="https://github.com/zhch1233/GlassDock/releases/latest">
      <img src="https://img.shields.io/github/v/release/zhch1233/GlassDock?style=flat-square&color=4DA3FF&label=Latest%20Release" alt="Latest Release" />
    </a>
    <a href="https://github.com/zhch1233/GlassDock/actions/workflows/build.yml">
      <img src="https://img.shields.io/github/actions/workflow/status/zhch1233/GlassDock/build.yml?style=flat-square&label=Windows%20CI" alt="Build Status" />
    </a>
    <img src="https://img.shields.io/badge/.NET-8.0%20WPF%20Native-512BD4?style=flat-square" alt=".NET 8 WPF" />
    <img src="https://img.shields.io/badge/Platform-Windows%2010%20%2F%2011-0078D4?style=flat-square" alt="Windows 10/11" />
  </p>
</div>

**GlassDock** 是一款基于 `.NET 8 WPF + Win32 原生 API` 打造的 Windows 10 / Windows 11 原生悬浮工具栏与多方案工作区启动器。拥有 macOS 风格的透明扁平玻璃边框、智能避让原生任务栏、灵活的多工具栏与自适应边缘唤出、严格静默的游戏模式、标准化自定义主题工坊、常用项目自动读取、开机自启非系统程序扫描、支持窗口悬浮优先级排序的多方案有序启动，以及基于 GitHub Releases 的应用内检查更新。

---

## 界面预览 (Previews)

### 悬浮工具栏与任务栏智能避让
> 透明扁平玻璃胶囊自动浮在 Windows 原生任务栏外侧（兼容底部/顶部/左侧/右侧及副屏任务栏），悬停详细信息自动弹出至工具栏外侧且永不遮挡。

![GlassDock Floating Dock Preview](docs/images/preview-dock.jpg)

### 图形化配置中心 · 屏幕示意图与主题工坊
> 交互式四边停靠示意图（实时识别原生任务栏位置）、实时迷你工具栏预览舞台、5 套标准化预设主题及 `.gtheme.json` 自定义调色/导入/导出。

![GlassDock Settings Preview](docs/images/preview-settings.png)

### GitHub 在线检查更新与关于页面
> 自动对接 GitHub Releases 最新版本，展示完整版本说明并由用户自主决定是否下载并一键自动更新。

![GlassDock Updates Preview](docs/images/preview-updates.png)

---

## 核心特性

### 1. macOS 风格透明扁平边框与标准化美术主题格式 (`.gtheme.json`)
- 透明圆角胶囊 + 1px 扁平玻璃边框 + 柔和外阴影，内置 **5 套标准化主题预设**（macOS 深色透明玻璃 / 浅色磨砂玻璃 / 午夜冰蓝极简 / 暖雾樱琥珀 / 极简高透线框）。
- 提供完整的 **标准化主题规范**（见 [docs/THEME_FORMAT.md](docs/THEME_FORMAT.md)），可在图形化主题工坊中实时预览、调色、保存为自定义主题，或自由导入/导出 `.gtheme.json` 文件分享。
- 实时调节 **图标尺寸、工具栏整体缩放、整体透明度、玻璃背景不透明度、边框颜色与线宽、圆角弧度、边缘间距**，支持悬停放大动效与标签显隐开关。
- 原生 Windows Shell 高清图标提取（`SHGetImageList` / `SHGetFileInfo`），支持自定义 `.ico` / `.png` 图标，支持直接将文件、应用或文件夹拖放到工具栏上。

### 2. 自动避开原生任务栏、常态显示、自适应唤出与多工具栏并行
- **智能避开 Windows 原生任务栏**：自动读取每个显示器的 `WorkingArea` 并识别原生任务栏所在边缘（顶部 / 底部 / 左侧 / 右侧及副屏任务栏，兼容自动隐藏任务栏），确保工具栏与原生任务栏永不重合，并支持调节额外间距。
- **常态显示工具栏 & 按键控制持久化显示**：
  - 支持在设置面板、托盘右键菜单、工具栏 📌 按钮或**自定义独立快捷键**随时一键切换常态显示 / 自动隐藏；
  - 支持开启**“按键主动唤出时自动触发持久化常驻显示”**，按唤出键即可常驻显示，再次按下即取消常驻并隐藏；
  - 游戏模式下依然严格禁用钩子并隐藏至托盘。
- **出现地区自适应**：开启后，鼠标悬停在屏幕任意上/下/左/右边缘或任意显示器时，工具栏自动跟随光标所在边缘与位置动态唤出（可选沿边缘对齐到光标附近或居中停靠）。
- **多工具栏并行 & 全局项目多套显示方案**：
  - 可在屏幕各处同时启用多个工具栏（如底部主栏 + 右侧工具栏 + 顶部方案栏），并可为每个工具栏独立选择 **同步全局内容与排序** 或 **独立自定义内容与排序**；
  - 全局工具栏项目支持配置**多套不同场景的显示方案**（如日常 / 开发 / 影音），支持通过**自定义快捷键 / 鼠标连点**、工具栏 `⇄` 按钮、右键菜单或托盘菜单一键循环切换。

### 3. 工作模式 & 游戏模式 + 自由唤出触发器
- **工作模式 (Work Mode)**：
  - 可自由配置是否允许悬浮显示在非全屏应用上方，且支持**无边框全屏上方悬浮**（真正独占 Direct3D 全屏自动避让）。
  - 可选择多种唤出策略：**边缘悬停自动唤出 / 仅主动唤出 / 两者同时启用 / 常态显示**。
  - **主动唤出触发器** 与 **独立常驻控制键** 均支持 4 种模式自由录制与配置：
    1. 单次按下某个键位（如 `F9`、`CapsLock`）
    2. 按下组合键（如 `Ctrl + Alt + Space` / `Ctrl + Alt + P`）
    3. 某个键位双击（如双击 `Left Shift` / `Left Ctrl`，可调判定间隔）
    4. 鼠标多次点击（中键 / 侧键1 / 侧键2 / 右键 / 左键，2~5 次连点可调）
- **游戏模式 (Game Mode)**：
  - 切换后**彻底卸载低级键盘/鼠标钩子并停止边缘轮询**，无论任何操作都不会自由唤出，仅静默最小化在系统托盘中，零打扰、极低资源占用。

### 4. 智能读取、多方案有序启动与 GitHub 在线更新
- **自动读取最频繁的文件夹 / 工具 / 应用 / 文件**：结合 Windows 原生 `Recent` 快捷方式记录与本工具使用频次，按时间衰减与频次加权排序，支持分类筛选与一键固定到工具栏（可随时开启/关闭）。
- **多方案有序启动 & 悬浮优先级排列**：
  - 自定义创建、复制、保存多个工作/创作启动方案；编辑方案时支持**一键拉取本机已安装应用列表**与**直接多选最频繁的文件夹/工具/应用/文件**。
  - 点击方案后按 **启动顺序 (`LaunchOrder`)** 与设定延迟依次启动一系列文件夹/工具/应用/文件，并按用户配置的 **悬浮优先级 (`FloatingPriority`，1 = 最顶层)** 排列窗口 Z-Order 层级，支持单项勾选 `PinTopMost`（置顶悬浮）。
- **自动读取所有开机自启动的非系统程序应用**：
  - 自动扫描 `HKCU\...\Run`、`HKLM\...\Run`、`WOW6432Node\...\Run`、`StartupApproved` 启禁用状态、用户与公共启动文件夹（原生 COM `IShellLinkW` 解析 `.lnk`）以及登录触发的计划任务。
  - 智能过滤 Windows 系统内置组件（同时提供“显示系统组件”开关以供审阅），支持搜索并一键固定到工具栏或加入启动方案。
- **自定义开机自启动与工作方案自动运行**：
  - 首次启动 GlassDock 时会弹出友好的图形化确认窗口询问是否允许随 Windows 开机自启动，之后可随时在设置中修改。
  - 支持自由勾选任意一个或多个已保存的工作方案设为 **开机自动启动**（支持独立配置启动延迟秒数），开机登录后自动按序打开所有应用/文件夹并排列好窗口悬浮优先级。
- **内置 GitHub Releases 检查更新**：
  - 在设置界面的 **【检查更新与关于】**（或系统托盘菜单）中可随时一键检查 GitHub 最新 Release 版本，支持可选启动时静默提醒，查看完整更新日志后由用户自主选择立即下载并自动更新、手动下载或暂不更新。

---

## 环境要求与构建指南

- **运行环境**：Windows 10 / Windows 11 (x64)，已安装 [.NET 8 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/8.0)
- **构建环境**：.NET 8 SDK

```powershell
# 还原并构建
dotnet build GlassDock.sln -c Release

# 运行单元测试
dotnet test GlassDock.sln -c Release

# 发布单文件可执行程序 (win-x64)
dotnet publish src/GlassDock/GlassDock.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o publish/win-x64
```

### 命令行参数
- `GlassDock.exe`：正常启动（首次运行询问是否开启开机自启动）
- `GlassDock.exe --settings`：启动并直接打开图形化配置中心
- `GlassDock.exe --updates`：启动并直接进入检查更新与关于页面
- `GlassDock.exe --autostart`：开机自启静默启动模式

---

## 目录结构

```text
docs/
  ├── THEME_FORMAT.md  # .gtheme.json 标准化美术主题格式文档
  └── images/          # 应用图标与界面预览截图
src/GlassDock/
  ├── Assets/          # 透明应用图标 PNG 与多分辨率 Windows ICO
  ├── Models/          # 配置模型、主题规范、多工具栏、触发器、启动方案与自启模型
  ├── Native/          # Win32 P/Invoke、DWM 圆角/暗色/Mica 辅助、COM IShellLinkW 解析器
  ├── Services/        # 全局双触发器、全屏/无边框检测、任务栏避让几何、本机应用与自启扫描、GitHub 更新服务
  └── UI/              # macOS 风格透明扁平 DockWindow、8 页图形化 SettingsWindow 与交互式弹窗
tests/GlassDock.Tests/
  └── 覆盖触发器、全屏检测、四边任务栏避让、主题格式、更新比对、本机应用与自启分类的 40 项 xUnit 单元测试
```
