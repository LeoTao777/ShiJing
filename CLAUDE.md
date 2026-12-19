# CLAUDE.md

本文件为 Claude Code（及其他 AI 编程助手）在本仓库中工作时的指引文档。

## 项目概述

**ShiJing（拾境）** 是一款极简、轻量级的本地视频管理桌面应用。核心功能：

- 一键视频帧截图（视频画面快照）
- 本地截图保存
- 截图自动与其来源视频关联

目标平台：Windows 桌面。

## 技术栈

- **运行时 / 语言**：.NET 10 (`net10.0-windows`)，C#（启用 `Nullable` 与 `ImplicitUsings`）
- **UI 框架**：WPF（`UseWPF=true`），XAML + 代码后置（code-behind）
- **单元测试框架**：`xUnit`（测试通过反射注入内存目标实现纯内存断言，未引用 Mock 框架）
- **解决方案格式**：`.slnx`（新版 XML 解决方案格式）
- **输出类型**：`WinExe`（Windows 可执行程序）

## 构建与运行

```bash
# 还原依赖
dotnet restore

# 构建解决方案
dotnet build ShiJing.slnx

# 运行（WPF 应用，需在 Windows 上执行）
dotnet run --project ShiJing.csproj
```

> 说明：项目面向 `net10.0-windows`，需安装 .NET 10 SDK，且只能在 Windows 上构建/运行 WPF。

## 项目结构

```
ShiJing/
├── ShiJing.slnx                # 解决方案（新版 slnx 格式，包含主项目与测试项目）
├── ShiJing.csproj              # 主项目文件（SDK 风格，WPF 启用，排除 UnitTest/** 编译项）
├── Directory.Build.props       # 目录级 MSBuild 属性
├── Directory.Build.targets     # 目录级 MSBuild 目标
├── App.xaml / App.xaml.cs      # 应用入口与资源
├── MainWindow.xaml             # 主窗口 XAML
├── MainWindow.xaml.cs          # 主窗口代码后置
├── AssemblyInfo.cs             # 程序集信息（ThemeInfo 配置）
├── CLAUDE.md                   # AI 编程助手指引
├── docs/                       # 开发文档
│   ├── 01-日志系统开发文档.md   # 日志模块设计与开发说明
│   ├── 02-视频卡片控件使用说明.md # 视频卡片、缩略图来源与选择
│   ├── 03-分类模块使用说明.md   # 分类模块、SQLite 表结构与交互说明
│   └── 04-截图与多缩略图方案.md # 屏幕框选截图（参考 STranslate）、多缩略图与全局快捷键方案
├── Model/
│   ├── Categories/             # 分类模型、筛选选项、卡片分配请求
│   ├── Settings/               # 设置模型（含 HotkeyGesture 快捷键组合）
│   └── Video/                  # 视频卡片模型 VideoItem、截图模型 VideoSnapshot
├── Services/
│   ├── Categories/             # 分类 SQLite 仓储与 CategoryService 单例
│   ├── Hotkeys/                # 全局快捷键监听（Win32 RegisterHotKey）
│   ├── Snapshots/              # 屏幕框选截图（ScreenGrab）、截图仓储与 SnapshotService 单例
│   ├── Thumbnails/             # 缩略图绑定（SQLite）与 Windows 系统缩略图读取
│   ├── FFprobeService.cs       # 调用 ffprobe 读取视频时长
│   └── VideoFileService.cs     # 扫描文件夹、解析缩略图路径
├── ViewModels/
│   ├── Categorys/              # 分类页 ViewModel
│   ├── Settings/               # 设置页 ViewModel
│   └── Videos/                 # 视频页 ViewModel（筛选 / 排序 / 分配分类）与截图独立窗口 ViewModel
├── Views/                      # 主窗口、视频卡片、各子页面、截图独立窗口（Windows/VideoSnapshotsWindow）
├── Utils/
│   ├── Converters/             # 分类颜色等值转换器
│   ├── Logger/                 # Serilog 封装（AppLogger / LogConfig）
│   └── Settings/               # settings.json 读写
├── .gitignore
├── README.md
└── LICENSE
```

当前进度：脚手架、视频文件夹扫描、树形分类模块与卡片缩略图已落地。分类支持任意层级（一级 / 二级 / 三级……），分类定义与视频分类关系保存在本地 SQLite 数据库；视频页支持按分类筛选 / 排序，卡片右下角可分配分类。卡片缩略图按「用户绑定关键截图 → 配套封面图 → Windows 系统缩略图」依次回退，「更多」菜单可自选 / 恢复缩略图。截图功能已落地（参考 STranslate，底层用 ScreenGrab 包）：设置页可配置全局截图快捷键（默认 `Ctrl+Alt+S`）与框选辅助线，按下快捷键后框选屏幕区域保存为视频截图（SQLite `VideoSnapshots` 表）；卡片左上角「N 张」角标（或菜单「查看截图...」）直接打开独立的截图窗口（`VideoSnapshotsWindow`），可大图查看、设为缩略图 / 删除。其余业务功能（视频播放器、逐帧浏览等）尚未开发。

## 开发约定

- **命名空间**：统一使用 `ShiJing`。
- **XAML 风格**：保持与模板一致，使用 `mc:Ignorable="d"` 以支持设计时数据。
- **可空性**：项目启用 `Nullable`，新增代码需注意可空引用类型标注。
- **隐式 using**：已启用 `ImplicitUsings`，常见命名空间无需手动 `using`，但 WPF 相关命名空间（如 `System.Windows.*`）仍需显式引入。
- **解决方案**：使用 `.slnx` 而非传统 `.sln`，新增项目时通过 `dotnet sln ShiJing.slnx add <项目>` 管理。

## 日志模块

日志系统位于 `Utils/Logger/`（命名空间 `ShiJing.Utils.Log`），为自研轻量组件，详见 [`doc/01-日志系统开发文档.md`](docs/01-日志系统开发文档.md)。

要点：

- **入口**：`LoggerService.Instance`（单例），通过 `GetLogger(string)` / `GetLogger(Type)` 获取 `ILogger`；相同来源复用同一实例。
- **分层**：`ILogger`(public) → `Logger`(internal) → `LoggerService`(public 单例) → `LogTarget` → `RollingFileWriter`(internal)。
- **配置**：`LoggerConfig`（最低等级、输出目标、文件目录、滚动策略、行尾），支持 `ReloadConfig` 运行期热加载。
- **输出目标**：控制台（`ConsoleLogTarget`，按等级着色）+ 文件（`FileLogTarget`，总文件 `all.log` 与分等级文件 `level-<level>.log`，按大小滚动）。
- **线程安全**：`Dispatch` 仅在锁内取目标快照后释放锁再写入，各目标内部自保证线程安全，单目标失败不影响其他目标。
- **测试**：`UnitTest/LoggerUnitTest/`，通过反射注入内存 `RecordingLogTarget` 做纯内存断言。

调用示例：

```csharp
using ShiJing.Utils.Log;

private static readonly ILogger _log = LoggerService.Instance.GetLogger(typeof(MainWindow));
_log.Info("应用启动");
_log.Error("处理失败", ex);
```

## 分类模块

分类模块详见 [`docs/03-分类模块使用说明.md`](docs/03-分类模块使用说明.md)。

要点：

- **数据库**：`%LOCALAPPDATA%\ShiJing\shijing.db`，应用启动时由 `CategoryService.Instance.Initialize()` 建库建表并迁移旧表结构。
- **数据表**：`Categories`（分类定义，`ParentId` 指向父分类，层级不限；同父分类内按 `SortOrder` 排序）、`VideoCategories`（视频路径与分类多对多关联，删除分类时级联删除）。
- **树结构**：`CategoryTreeBuilder` 将扁平分类构建成任意层级树，计算 `Level`、`Path`、`SortPath`、`DescendantCount`；分类页 TreeView 展示，选中节点查看层级详情。
- **入口**：`CategoryService.Instance` 单例；`GetCategories()` / `GetTree()` / `GetAssignments()` 每次都直接查询数据库，不做进程内缓存。
- **事件**：`CategoriesChanged`（分类定义变更）与 `VideoCategoriesChanged`（视频分配变更），分别驱动视频页筛选框与分类页数量刷新。
- **界面**：分类页支持任意层级的新增 / 编辑 / 移动父分类 / 删除；视频页的分类筛选以树形浮层展示，选中节点即按该分类过滤；卡片右下角分类胶囊打开树形浮层，可多选分配。

## 缩略图模块

视频卡片缩略图的来源、控件用法与菜单行为详见 [`docs/02-视频卡片控件使用说明.md`](docs/02-视频卡片控件使用说明.md)。

要点：

- **优先级**：`ThumbnailSource` → `Video.Thumbnail` → `ThumbnailPath` / `Video.ThumbnailPath`（用户绑定截图 → 配套封面图）→ Windows 系统缩略图。
- **用户绑定**：卡片「更多」菜单的「选择缩略图...」写入 `%LOCALAPPDATA%\ShiJing\shijing.db` 的 `VideoThumbnails` 表（`VideoPath` 主键、路径忽略大小写）；「恢复默认缩略图」删除绑定，回退到配套封面图 / 系统缩略图。
- **入口**：`VideoThumbnailService.Instance`；`GetThumbnailPath()` / `GetAssignments()` 每次都查询数据库，`ThumbnailChanged` 事件通知绑定变更。
- **系统缩略图**：`ShellThumbnailService` 通过 `IShellItemImageFactory` 在后台线程读取资源管理器展示的缩略图；先请求 `SIIGBF_THUMBNAILONLY`，失败后回退普通请求并与文件图标做像素比对，避免把通用图标当成缩略图。
- **加载时机**：`VideoFileService.ScanFolderAsync` 批量套用绑定路径；`LoadAsync` 在未指定路径时优先使用绑定。图片解码与系统缩略图均在后台线程完成并 `Freeze()`。

## 待开发功能（基于项目定位）

- [x] 视频导入与本地库管理（文件夹扫描）
- [x] 分类定义、筛选与排序（SQLite 持久化）
- [x] 卡片缩略图（用户选择关键截图 / 配套封面图 / Windows 系统缩略图回退）
- [ ] 视频播放与逐帧浏览
- [x] 一键帧截图（全局快捷键屏幕框选截图，多张截图入库）
- [x] 截图本地保存与目录组织（`snapshots\<视频名>_<路径Hash>`）
- [x] 截图与来源视频的关联记录（`VideoSnapshots` 表 + 多缩略图列表）

## Git 协作

- 主分支：`main`
- 开发分支命名示例：`feature/<作者>/<功能>`（如 `feature/liutao/log`）
- 提交信息约定：`Feat:` / `Fix:` / `Docs:` / `Refactor:` 等前缀（参考已有提交 `Feat:Init project`）

## 备注

- `.gitignore` 中已忽略 `bin/`、`obj/`、`.vs/`、`*.user` 等构建与 IDE 产物。
- 不要将 `.artifact/`、`.vs/` 等目录提交到仓库。
