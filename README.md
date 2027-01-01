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

### 1. macOS 风格透明扁平边框、交互动效与标准化美术主题格式 (`.gtheme.json`)
- 透明圆角胶囊 + 1px 扁平玻璃边框 + 柔和外阴影，内置 **5 套标准化主题预设**（macOS 深色透明玻璃 / 浅色磨砂玻璃 / 午夜冰蓝极简 / 暖雾樱琥珀 / 极简高透线框），可选开启 **Windows 11 原生亚克力背景模糊**。
- **macOS 波浪邻域放大动效**：悬停图标时自动以波浪曲线平滑放大相邻图标；支持**运行中状态指示点**（点击已运行应用直接聚焦激活窗口，右键支持新建窗口或关闭窗口）、**栏内拖拽图标排序**、**自定义视觉分隔线**及**空白区域右键快捷菜单**。
- 提供完整的 **标准化主题规范**（见 [docs/THEME_FORMAT.md](docs/THEME_FORMAT.md)），可在图形化主题工坊中实时预览、调色、保存为自定义主题，或自由导入/导出 `.gtheme.json` 文件分享。
- 实时调节 **图标尺寸、工具栏整体缩放、整体透明度、玻璃背景不透明度、边框颜色与线宽、圆角弧度、边缘间距**，支持悬停放大动效与标签显隐开关。
- 原生 Windows Shell 高清图标提取（`SHGetImageList` / `SHGetFileInfo`），支持自定义 `.ico` / `.png` 图标，支持直接将文件、应用、文件夹、**网页 URL (`https://`)** 及**内置系统快捷动作**（回收站、任务管理器、系统设置、截图工具、静音、锁屏、睡眠）添加到工具栏上。

### 2. Windows 原生系统托盘隐藏 & 工具栏托盘集成 (v2.0.0 新增)
- **接管 Windows 原生任务栏系统托盘**：可一键隐藏 Windows 10/11 原生任务栏右侧的通知与系统托盘区域（`^` 溢出图标、后台托盘应用、输入法、网络、音量、电池电量、时间日期），并在 GlassDock 工具栏上无缝集成显示。
- **自由选择显示位置与组件**：托盘模块可放置在工具栏的**开头 / 紧跟固定项目之后 / 末尾**，每个子项均可独立开关，并可选显示紧凑 **CPU / RAM 实时性能胶囊**。
- **丰富原生交互**：
  - 点击 `^` 弹出毛玻璃后台托盘应用抽屉，一键唤出隐藏在后台的托盘软件；
  - 音量图标支持**左键静音切换、鼠标滚轮上下直接调节系统主音量（Core Audio）**、右键打开音量合成器；
  - **三重安全还原保障**：程序退出、异常崩溃、进入游戏模式或点击「立即恢复原生托盘」按钮时，自动无痕恢复 Windows 原生任务栏托盘显示。

### 3. 自动避开原生任务栏、常态显示、自适应唤出与多工具栏并行
- **智能避开 Windows 原生任务栏**：自动读取每个显示器的 `WorkingArea` 并识别原生任务栏所在边缘（顶部 / 底部 / 左侧 / 右侧及副屏任务栏，兼容自动隐藏任务栏），确保工具栏与原生任务栏永不重合，并支持调节额外间距。
- **常态显示工具栏 & 按键控制持久化显示**：
  - 支持在设置面板、托盘右键菜单、工具栏 📌 按钮或**自定义独立快捷键**随时一键切换常态显示 / 自动隐藏；
  - 支持开启**“按键主动唤出时自动触发持久化常驻显示”**，按唤出键即可常驻显示，再次按下即取消常驻并隐藏；
  - 游戏模式下依然严格禁用钩子并隐藏至托盘。
- **出现地区自适应**：开启后，鼠标悬停在屏幕任意上/下/左/右边缘或任意显示器时，工具栏自动跟随光标所在边缘与位置动态唤出（可选沿边缘对齐到光标附近或居中停靠）。
- **多工具栏并行 & 全局项目多套显示方案**：
  - 可在屏幕各处同时启用多个工具栏（如底部主栏 + 右侧工具栏 + 顶部方案栏），并可为每个工具栏独立选择 **同步全局内容与排序** 或 **独立自定义内容与排序**；
  - 全局工具栏项目支持配置**多套不同场景的显示方案**（如日常 / 开发 / 影音），支持通过**自定义快捷键 / 鼠标连点**、工具栏 `⇄` 按钮、右键菜单或托盘菜单一键循环切换。

### 4. 工作模式 & 自动游戏模式、场景自动切换与 Spotlight 快捷搜索
- **Spotlight 快捷搜索指令栏**：通过自定义快捷键（默认 `Alt + Space`）或工具栏 `🔍` 按钮呼出居中透明毛玻璃指令栏，毫秒级模糊检索固定项目、全局项目方案、启动方案、常用推荐、本机应用与内置系统动作（支持 `↑↓` / `Enter` / `Esc` 全键盘操作）。
- **工作模式 (Work Mode) & 场景感知自动切换**：
  - 可自由配置是否允许悬浮显示在非全屏应用上方，且支持**无边框全屏上方悬浮**（真正独占 Direct3D 全屏自动避让）。
  - 支持配置**前台应用感知规则**（如切到 `Code` 自动切「开发方案」，切到 `Photoshop` 自动切「设计方案」）。
  - **触发器按键冲突实时检测**：跨主动唤出、常驻开关、方案切换与 Spotlight 四组触发器自动检测重复绑定并醒目提示。
  - 可选择多种唤出策略：**边缘悬停自动唤出 / 仅主动唤出 / 两者同时启用 / 常态显示**；所有触发器均支持单键、组合键、双击与鼠标连点 4 种模式。
- **游戏模式 & 自动游戏模式 (Auto Game Mode)**：
  - 切换后**彻底卸载低级键盘/鼠标钩子、停止边缘轮询并自动还原 Windows 原生托盘**，无论任何操作都不会自由唤出，零打扰、极低资源占用。
  - 支持开启**自动游戏模式**：配置监听的游戏进程名列表或检测任意独占 Direct3D 全屏，游戏启动自动进入游戏模式，游戏退出后自动恢复工作模式。

### 5. 窗口布局捕获恢复、智能读取、便携模式与 GitHub 在线更新
- **自动读取最频繁的文件夹 / 工具 / 应用 / 文件**：结合 Windows 原生 `Recent` 快捷方式记录与本工具使用频次，按时间衰减与频次加权排序，支持分类筛选与一键固定到工具栏（可随时开启/关闭）。
- **多方案有序启动 & 窗口布局捕获/恢复**：
  - 自定义创建、复制、保存多个工作/创作启动方案；支持**一键捕获当前桌面所有可见应用窗口的位置、尺寸、最大化状态与 Z 轴层级**直接写入方案！
  - 点击方案后按 **启动顺序 (`LaunchOrder`)** 依次启动并自动恢复各窗口的保存坐标/尺寸，再按 **悬浮优先级 (`FloatingPriority`，1 = 最顶层)** 排列窗口层级，支持单项勾选 `PinTopMost`。
- **自动读取所有开机自启动的非系统程序应用**：
  - 自动扫描 `HKCU\...\Run`、`HKLM\...\Run`、`WOW6432Node\...\Run`、`StartupApproved` 启禁用状态、用户与公共启动文件夹（原生 COM `IShellLinkW` 解析 `.lnk`）以及登录触发的计划任务。
  - 智能过滤 Windows 系统内置组件（同时提供“显示系统组件”开关以供审阅），支持搜索并一键固定到工具栏或加入启动方案。
- **自定义开机自启动、全量配置备份与绿色便携模式**：
  - 首次启动询问是否允许开机自启动，可自由勾选开机自动运行的工作方案与延迟秒数。
  - 设置页支持**一键导出/导入全量配置备份 (`.json`)**；在程序同目录创建 `portable.flag` 文件即自动切换为**绿色便携模式**（数据全部存放于同目录 `GlassDockData/`）。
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
  └── 覆盖触发器、冲突检测、托盘裁剪几何、全屏检测、四边任务栏避让、自动游戏/场景规则、主题格式、更新比对、备份导入导出与自启分类的 66 项 xUnit 单元测试
```
