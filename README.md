# WinDesk — Windows 虚拟桌面窗口管理器

在**一个窗口里**看到所有虚拟桌面、每个桌面上开着哪些窗口，并直接把窗口**拖到另一个桌面**——全程不切换当前桌面，也不用去任务视图里一个个找。

![WinDesk 界面](docs/screenshot.png)

> 截图里窗口列表的标题做了马赛克处理，只保留分组结构。

## 下载

到 [Releases](https://github.com/gu-lang233/WinDesk/releases) 取现成的包：

| 文件 | 适用场景 | 大小 |
|---|---|---|
| `WinDesk-0.3.0-win-x64.exe` | 什么都没装，单文件自包含（WinForms 最快版），下载即跑 | 122.9 MiB |
| `WinDesk-0.3.0-win-x64.zip` | 已装 [.NET 10 桌面运行时](https://dotnet.microsoft.com/download/dotnet/10.0)，解压出多文件 | 约 169 KB |

自包含包就是单个 exe，没有再套压缩包。

0.3.0 起默认发布用 WinForms 自绘壳（`src/WinDesk.Shell`，启动最快）构建的版本；WPF 版源码仍保留在 `src/WinDesk.App`。

## 它解决什么

Windows 自带的任务视图会把桌面缩略成一张图，但你要找"那个放着的记事本到底在哪个桌面"，还是得逐个点进去看。WinDesk 反过来：**按桌面列出窗口标题**，你想把窗口搬去别的桌面，直接拖过去就行，当前桌面不受影响。

## 功能

- **按桌面分组列出全部窗口**（含非当前桌面的窗口），显示标题、进程名、最小化状态
- **拖动窗口行到任意桌面卡片 = 把窗口移到那个桌面**，当前桌面全程保持不变
- **新建 / 删除桌面**（删除时把该桌面的窗口迁移到第一个桌面）
- **重命名桌面**：点卡片上的 ✎ 或双击桌面名，回车保存、Esc 取消，清空则恢复系统默认名
- 双击窗口行 = 切到它所在的桌面并激活；右键菜单可激活 / 移到当前桌面 / 最小化 / 关闭
- 纯 COM 客户端：不注入、不挂钩子、不常驻后台

## 运行

需要 [.NET 10 桌面运行时](https://dotnet.microsoft.com/download/dotnet/10.0)（`win-x64`）。

```powershell
dotnet publish src\WinDesk.App\WinDesk.App.csproj -c Release -r win-x64 --self-contained false -o publish
.\publish\WinDesk.exe
```

也可以直接 `dotnet run --project src\WinDesk.App`。

更快启动的版本用 WinForms 壳（见下方「启动性能」）：

```powershell
dotnet publish src\WinDesk.Shell\WinDesk.Shell.csproj -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
  -p:EnableCompressionInSingleFile=false -p:PublishReadyToRun=true -p:DebugType=none -o publish-fast
.\publish-fast\WinDesk.exe
```

## 编译

```powershell
dotnet build src\WinDesk.App\WinDesk.App.csproj
dotnet build src\WinDesk.Shell\WinDesk.Shell.csproj
```

要求 .NET SDK 10（目标框架 `net10.0-windows`，仅 x64）。

## 启动性能

同一套 `WinDesk.Interop` 之上有两套界面：`WinDesk.App`（WPF）与 `WinDesk.Shell`（WinForms，自绘列表）。自绘列表绕开了 WPF 的启动开销，启动快 2 倍以上，功能与交互完全一致。

基准：`09-其他文件\bench_startup.ps1`，单文件自包含 R2R 不压缩，11 次取中位数，从进程启动计时（ms）：

| 版本 | 窗口出现 tWindow | 列表首帧 rows.frame | 内容就绪 contentRendered | 单文件体积 |
|---|---|---|---|---|
| WPF 优化版 | 554 | 667 | 729 | 148.7 MB |
| **WinForms 壳（最快）** | **236** | **281** | **282** | **122.9 MB** |

（发布前对 v0.3.0 最终 exe 复测 7 次：215 / 256 / 256 ms，本机每次会话有 ±30ms 波动。）

WinForms 版的做法：

- 去掉 XAML / WPF 初始化流程，Form 直接 `InitializeComponent` 等价代码（无 Designer 文件）创建，窗口先显示再在 `OnLoad` 里套用启动快照
- 启动时在独立 STA 线程预取桌面列表 + 枚举窗口（`StartupPrefetch`），与窗口创建并行
- 图标按进程名缓存，新图标放后台线程取（`SendMessageTimeout` 80ms 超时，避免被无响应窗口卡住）
- 单文件自包含 + `PublishReadyToRun=true`，**不开**单文件压缩（压缩会明显拖慢启动）
- 自绘列表（`DeskListView : ScrollableControl`，GDI+ 双缓冲），所有交互与 WPF 版一致：拖动移窗、双击激活、右键菜单、✎ 改名、新建/删除桌面

## 结构

| 项目 | 作用 |
|---|---|
| `src/WinDesk.Interop` | 未公开 COM 接口层：`VirtualDesktopService`（列 / 建 / 删 / 移 / 改名）、`WindowEnumerator`（枚举窗口 + 图标 / 激活 / 关闭）、`ComPtr`（vtable 调用） |
| `src/WinDesk.App` | WPF 界面：每个桌面一张卡片，卡片内是窗口行 |
| `src/WinDesk.Shell` | WinForms 自绘界面，启动最快；功能与 WPF 版一致，推荐用来发布单文件版 |
| `src/WinDesk.Probe` | 控制台自检程序：跑 7 步断言，确认当前 build 的接口还能用 |
| `src/WinDesk.RenameProbe` | 探测程序：在某个 build 上试出 `SetDesktopName` 的 vtable 下标（**新增支持时先跑它**） |

## 实现要点

- **读**：`IVirtualDesktopManager`（公开接口）→ `GetWindowDesktopId`；`IVirtualDesktopManagerInternal`（未公开，经 `ImmersiveShell` 的 `IServiceProvider::QueryService` 拿到）→ `GetDesktops` / `GetCurrentDesktop` / `GetName`。
- **写**：`MoveWindowToDesktop(hwnd, 目标 GUID)` 直接把窗口搬走，**不调 `SwitchDesktop`**，所以当前桌面纹丝不动。失败时回退到 `IApplicationViewCollection` + `MoveViewToDesktop`。
- **改名**：`IVirtualDesktopManagerInternal` 的 `SetDesktopName(desktop, HSTRING)`，名字由系统保存，任务视图里也会显示。
- **枚举**：`EnumWindows` 过滤掉不可见、无标题、`WS_EX_TOOLWINDOW`、系统壳类名，再按桌面 GUID 分组。非当前桌面的窗口 `IsWindowVisible` 仍为 True，所以照样列得出来。
- **不注入、不挂钩子**：进程内 `CoInitializeEx(STA)` + `CoCreateInstance`，全部是对外文档之外但稳定的 COM 虚表调用。

## 适配新版 Windows

接口定义在 `src/WinDesk.Interop/VirtualDesktopService.cs` 的 `VdVariant` 候选表里，每条是 `(IID, 方法下标)`。当前实测通过的组合：

| 操作 | vtable 下标 |
|---|---|
| `MoveViewToDesktop` | 4 |
| `GetCurrentDesktop` | 6 |
| `GetDesktops` | 7 |
| `SwitchDesktop` | 9 |
| `CreateDesktop` | 10 |
| `RemoveDesktop` | 12 |
| `SetDesktopName` | 15 |

Windows 大版本更新后若写操作报 `E_NOINTERFACE` / `RPC_E_*`，先跑 `WinDesk.Probe` 定位读接口，再用 `WinDesk.RenameProbe`（`--via internal --slot N`）试出写接口下标，然后把新 build 的 IID 与下标加进候选表。

> 打错下标的后果很直接：`IVirtualDesktopManagerInternal` 槽位错位会把 explorer 带崩。`SetName` 未适配的候选一律填 `-1`，调用时直接返回"不支持"，绝不盲调。

## 已知限制

- UWP / 打包应用（设置、计算器）不出现在顶层窗口枚举里。
- 不做缩略图预览。
- 图标按进程名缓存，换图标需重启程序。
- 只支持单一 Windows 会话内的桌面；已固定的虚拟桌面（persistent desktops）按系统当前状态显示。

## 测试过的环境

| 项目 | 值 |
|---|---|
| Windows | 11 22631.4037 |
| .NET | 10.0.14 桌面运行时 / 10.0.403 SDK |
| 实测 | 枚举、新建、删除、拖拽移窗、重命名均通过 |
