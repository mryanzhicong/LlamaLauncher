# LlamaLauncher（Windows 原生 `llama.cpp` 图形化启动器）开发与部署计划

## 1. 项目目标

在 Windows 11 上构建一个轻量、优雅、原生的 **`llama-server` 图形化启动与管理器**，替代手动编辑 `.bat` 脚本与 WSL2 端口转发，核心面向**本地多模态聊天 + 识图 + 手机局域网便捷访问**场景。

### 目标硬件与运行前提
- **系统**：Windows 11 x64（原生运行，免 WSL2 虚拟化内存切分与端口转发）
- **硬件参考**：Intel Core i5-13500H（16 线程，集成 Intel Iris Xe 核显，支持 Vulkan 加速）+ 32 GB 物理内存
- **推理后端**：官方预编译 Windows 版 `llama.cpp`（优先 `win-vulkan-x64`，同时兼容纯 CPU `-ngl 0` 与核显混合加速）

---

## 2. 技术方案选型（Windows 原生）

- **框架**：**C# + .NET 9 WPF**（若本机已安装 .NET 8 SDK 亦可降级目标框架为 `net8.0-windows`）
- **选型理由**：
  1. **纯 Windows 原生体验**：.NET 9 WPF 原生内置 **Windows 11 Fluent 主题**（`ThemeMode="System"`），自动跟随系统浅色/深色模式与原生圆角控件，无需 Electron / WebView 重型运行时。
  2. **轻量且启动快**：编译发布后内存占用仅 ~30–50 MB，冷启动瞬间打开；相比 WinUI 3 省去 MSIX / Windows App SDK 打包复杂度。
  3. **进程管控能力强**：可直接调用 Win32 Job Object 绑定 `llama-server.exe`，杜绝异常退出产生占满内存的孤儿进程。
- **最小化 NuGet 依赖**（仅 2 个纯托管库）：
  - `CommunityToolkit.Mvvm`：简化 MVVM 数据绑定与命令管理
  - `QRCoder`：离线生成本机局域网访问二维码（供手机扫码直接打开 Web UI）

---

## 3. 目录结构规划

项目与运行时统一放在 `D:\llama.cpp\` 下，结构清晰、便于整体备份或迁移：

```text
D:\llama.cpp\
├── PLAN.md                      # 本项目开发与部署计划
├── LlamaLauncher.lnk            # 外层快捷方式（指向编译产物目录中的发布版 exe）
├── bin\                         # 官方预编译 Windows 版 llama.cpp（llama-server.exe 及相关 DLL）
├── models\                      # 按厂家分目录存放 GGUF 主模型与 mmproj 视觉投影文件
│   ├── google\                  # 示例：Google / Gemma 系列
│   └── qwen\                    # 示例：Qwen 系列
├── config\                      # 运行时持久化配置（由启动器自动生成）
│   ├── settings.json            # 全局设置（llama-server 路径、最后使用的预设、托盘行为等）
│   └── presets.json             # 多套模型与参数预设列表
└── launcher\                    # C# WPF 启动器源码与一键构建脚本目录
    ├── build.bat                # 一键构建入口（双击即可编译发布并更新外层快捷方式）
    ├── build.ps1                # PowerShell 构建发布脚本（支持 -SelfContained / -Clean）
    ├── LlamaLauncher.sln
    └── LlamaLauncher\
        ├── LlamaLauncher.csproj
        ├── Assets\app.ico       # 多分辨率应用与快捷方式图标
        ├── App.xaml / App.xaml.cs
        ├── Models\
        │   ├── ServerPreset.cs          # 单套启动预设数据模型
        │   ├── AppSettings.cs           # 全局应用设置模型
        │   └── ServerStatus.cs          # 运行状态枚举（Stopped / Loading / Running / Error）
        ├── Services\
        │   ├── ConfigService.cs         # JSON 配置与预设读写
        │   ├── ModelScannerService.cs   # 递归扫描 models\<厂家>\ 子目录，按厂家分组并自动关联同目录 mmproj
        │   ├── CommandBuilder.cs        # 将 UI 参数安全拼装为 llama-server 参数列表与预览字符串
        │   ├── JobObject.cs             # Win32 Job Object 封装（主程序退出自动清理子进程）
        │   ├── LlamaProcessService.cs   # 启停控制、异步日志流读取、/health 健康检查、内存监控
        │   ├── NetworkService.cs        # 获取宿主机真实局域网 IPv4 + 生成二维码 BitmapSource
        │   └── FirewallService.cs       # 一键放行 Windows 防火墙入站端口（按需提权）
        ├── ViewModels\
        │   └── MainViewModel.cs         # 主界面状态、命令绑定、日志缓冲区管理
        └── Views\
            └── MainWindow.xaml(.cs)     # 原生 Fluent 风格主界面 + 系统托盘管理
```

---

## 4. 核心功能规格

### 4.1 模型与预设管理
- **递归扫描与厂家分组**：启动时（及点击“刷新”时）递归扫描 `D:\llama.cpp\models\` 下所有子目录（`SearchOption.AllDirectories`）中的 `*.gguf` 文件：
  - 自动取 `models\` 下的第一级子目录名作为**厂家 / 分组**（如 `google`、`qwen`；直接放在 `models\` 根目录的归入 `未分组`），在下拉列表中按厂家分组展示（如 `[google] gemma-4-...Q4_K_M.gguf (15.6 GB)`）；
  - 文件名包含 `mmproj`（不区分大小写）自动归入**视觉模块（mmproj）**列表；
  - 遇到多片拆分模型（如 `*-00001-of-00002.gguf`、`*-00002-of-00002.gguf`），仅展示 `00001-of-` 作为加载入口，避免下拉框冗余；
  - **同目录智能联动 `mmproj`**：选择某个主模型时，自动优先查找**同一目录**下的 `mmproj` 文件（若唯一则自动选中并可自动勾选“启用视觉识图”，避免跨厂家误配导致启动失败；若同目录无 `mmproj` 则自动取消绑定，也支持手动挑选）。
- **手动浏览**：主模型、视觉模块、`llama-server.exe` 均提供“浏览...”按钮，支持选择任意路径（预设中优先保存相对 `D:\llama.cpp\` 的路径或完整路径）。
- **预设管理**：支持新建、保存、另存为、删除预设；首次启动自动创建默认预设 **`Gemma-4-26B-A4B 聊天识图`**。

### 4.2 参数配置面板
按使用频率分组展示，并支持保存进预设：
- **基础与网络**：
  - 监听地址：`0.0.0.0`（允许手机局域网访问，默认）/ `127.0.0.1`（仅本机）
  - 端口：`8080`（默认，可自定义）
  - API Key（可选）：填入后自动附加 `--api-key <key>`，保护局域网访问安全
- **硬件与性能**：
  - GPU / 核显加速层数（`-ngl`）：支持手填或快捷选择（`0` 纯 CPU / `20` 混合 / `99` 全部卸载至 Vulkan 核显）
  - 上下文长度（`-c`）：默认 `8192`（快捷选项 `2048` / `4096` / `8192` / `16384` / `32768`）
  - 生成线程（`-t`）：默认 `12`；批处理线程（`-tb`）：默认 `16`
  - 并发槽位（`-np`）：默认 `1`
- **对话与识图**：
  - 启用视觉识图（Checkbox）：勾选时附加 `--mmproj <路径>`，取消勾选时附加 `--no-mmproj`
  - 思考模式（`--reasoning`）：下拉选择 `off`（默认，聊天响应更快）/ `on` / `auto`
  - Jinja 模板（`--jinja`）：默认勾选
  - 采样参数：`--temp`（默认 `1.0`）、`--top-p`（默认 `0.95`）、`--top-k`（默认 `64`）
  - 额外参数（单行文本框）：原样透传给 `llama-server.exe`（如 `--load-mode mmap --lazy-mode on`、`--flash-attn on`）
- **实时命令预览**：底部只读文本框实时展示最终启动命令，支持一键复制。

### 4.3 进程生命周期与日志控制台
- **启停控制**：`启动`、`停止`、`重启` 按钮，根据状态自动启用/禁用；启动前校验可执行文件、模型路径和端口占用。
- **状态识别**：
  - `已停止`（灰色）
  - `模型加载中...`（琥珀色，轮询 `http://127.0.0.1:<port>/health` 返回 503 时显示）
  - `运行中`（绿色，`/health` 返回 200 时显示）
  - `异常退出`（红色，非主动停止且退出码非 0 时提示）
- **防孤儿进程**：通过 Win32 `CreateJobObject` + `JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE` 绑定 `llama-server.exe`，主程序意外关闭时系统内核自动回收子进程。
- **实时日志面板**：
  - 异步重定向 `StandardOutput` 与 `StandardError`（强制 UTF-8 解码，避免中文乱码）
  - 支持自动滚动到底部、清空日志、一键复制日志
  - 环形缓冲区上限 2000 行，长时间运行不涨内存
- **状态栏指标**：实时显示子进程内存占用（GB）与连续运行时长。

### 4.4 手机局域网访问增强
- **本机一键打开**：服务就绪后，点击“打开 Web UI”直接调用默认浏览器访问 `http://127.0.0.1:<port>`。
- **局域网直连卡片**：
  - 自动筛选有效局域网 IPv4（优先 WLAN / 以太网物理网卡，自动排除 `vEthernet (WSL)`、Hyper-V、回环、APIPA `169.254.x.x` 地址；若有多张有效网卡提供下拉切换）
  - 显示 `http://<LAN_IP>:<port>` 与 OpenAI API 地址 `http://<LAN_IP>:<port>/v1`（支持一键复制）
  - **实时二维码**：当监听地址为 `0.0.0.0` 时显示可扫码的二维码，手机直接扫码打开聊天与识图界面
- **防火墙一键放行**：提供“放行端口防火墙”按钮，调用提权 `netsh advfirewall` / PowerShell 为当前端口添加入站规则，免手动配置。

### 4.5 系统托盘
- 点击窗口关闭按钮时可选“最小化到系统托盘”或“直接退出”（在设置中可切换，默认最小化到托盘）。
- 托盘图标右键菜单：`显示主界面` / `打开 Web UI` / `停止服务` / `退出并停止服务`。

---

## 5. 分阶段实施步骤（在 Windows 环境执行）

### Phase 0：准备 Windows 运行与开发环境
1. **安装 .NET SDK**（Windows PowerShell）：
   ```powershell
   winget install Microsoft.DotNet.SDK.9
   ```
   验证：`dotnet --version`
2. **获取最新 Windows 版 `llama.cpp`（Vulkan 版）**：
   - 从 https://github.com/ggml-org/llama.cpp/releases 下载最新版 `llama-bXXXX-bin-win-vulkan-x64.zip`
   - 解压全部 `.exe` 和 `.dll` 到 `D:\llama.cpp\bin\`
   - 快速校验：`D:\llama.cpp\bin\llama-server.exe --version` 及 `--list-devices`（确认能否识别 Intel Iris Xe Vulkan 设备）
3. **迁移已下载的模型文件到厂家子目录 `D:\llama.cpp\models\google\`**（无需重新下载）：
   - 在 Windows 文件资源管理器打开 `\\wsl$\openEuler\root\codex\models\`（或在 WSL 中执行 `mkdir -p /mnt/d/llama.cpp/models/google && mv /root/codex/models/*.gguf /mnt/d/llama.cpp/models/google/`）
   - 确认以下两个文件已位于 `D:\llama.cpp\models\google\`：
     - `gemma-4-26B-A4B-it-ultra-uncensored-heretic-Q4_K_M.gguf`（16.80 GB）
     - `gemma-4-26B-A4B-it-mmproj-BF16.gguf`（1.19 GB）

### Phase 1：初始化 WPF 解决方案与核心服务层
1. 在 `D:\llama.cpp\launcher` 创建解决方案与 WPF 项目：
   ```powershell
   mkdir D:\llama.cpp\launcher
   cd D:\llama.cpp\launcher
   dotnet new sln -n LlamaLauncher
   dotnet new wpf -n LlamaLauncher -f net9.0-windows
   dotnet sln add LlamaLauncher\LlamaLauncher.csproj
   dotnet add LlamaLauncher package CommunityToolkit.Mvvm
   dotnet add LlamaLauncher package QRCoder
   ```
2. 在 `LlamaLauncher.csproj` 中启用 `<UseWindowsForms>true</UseWindowsForms>`（仅用于系统托盘 `NotifyIcon`），在 `App.xaml` 设置 `ThemeMode="System"` 开启 .NET 9 原生 Windows 11 Fluent 主题。
3. 依次实现核心服务模块：
   - `Models/ServerPreset.cs`、`AppSettings.cs`、`ServerStatus.cs`
   - `Services/ConfigService.cs`（默认预设写入 + JSON 持久化）
   - `Services/ModelScannerService.cs`（递归扫描 `D:\llama.cpp\models\<厂家>\`，按厂家分组、过滤分片非首片、自动关联同目录 `mmproj`）
   - `Services/CommandBuilder.cs`（使用 `ProcessStartInfo.ArgumentList` 安全传参，正确处理含空格路径）
   - `Services/JobObject.cs` + `Services/LlamaProcessService.cs`（进程启停、JobObject 绑定、UTF-8 日志流、`/health` 轮询、内存统计）
   - `Services/NetworkService.cs`（真实局域网 IPv4 筛选 + 二维码生成）
   - `Services/FirewallService.cs`（按端口添加 Windows 防火墙入站规则）

### Phase 2：构建主界面与交互联动
- **整体布局（推荐 1120×740，支持缩放）**：
  - **顶部标题与状态栏**：当前预设下拉选择 + 保存/新建/删除预设 + 运行状态徽章（停止 / 加载中 / 运行中）+ 内存与运行时长
  - **左侧面板（滚动区，约 460px）**：
    - 路径卡片（`llama-server.exe`、主模型下拉/浏览、视觉模块开关与下拉/浏览、刷新按钮）
    - 核心参数卡片（监听地址、端口、API Key、`-ngl`、上下文 `-c`、线程 `-t`/`-tb`、`-np`）
    - 对话与采样卡片（思考模式、`--jinja`、Temperature / Top-P / Top-K、额外参数）
  - **右侧面板（自适应宽度）**：
    - 上半部：**访问与手机扫码卡片**（打开本机 Web UI、局域网地址 + 复制、API 地址 + 复制、二维码预览、一键放行防火墙）
    - 下半部：**实时日志控制台**（等宽字体深色日志框、自动滚动开关、清空、复制）
  - **底部操作条**：命令行实时预览 + 复制按钮 + 醒目的 `启动` / `停止` / `重启` 主按钮
- **系统托盘集成**：最小化到托盘与退出时自动清理 `llama-server.exe`。

### Phase 3：联调与验收清单
- [ ] **递归扫描与联动**：能递归识别 `D:\llama.cpp\models\google\` 等多级厂家子目录并按厂家分组显示，选中 Gemma 4 主模型时自动关联同目录 `mmproj-BF16.gguf`
- [ ] **Vulkan vs CPU 实测**：
  - 先测试 `-ngl 0`（纯 CPU）能否正常加载并回复
  - 再测试 `-ngl 20` / `-ngl 99`（Intel Iris Xe Vulkan），对比识图编码与生成速度，记录最稳定的默认值并保存为默认预设
- [ ] **识图功能验证**：打开 `http://127.0.0.1:8080`，上传图片测试多模态问答正常
- [ ] **手机局域网访问验证**：点击“放行端口防火墙”，手机连接同一 Wi-Fi 扫描界面二维码，确认可正常打开 Web UI 并聊天识图
- [ ] **异常退出清理验证**：运行中直接任务管理器结束 `LlamaLauncher.exe`，确认 `llama-server.exe` 被 Job Object 自动回收、不残留内存占用
- [ ] **配置持久化验证**：修改参数保存后重启启动器，上次配置与预设完整保留

### Phase 4：一键构建发布与外层快捷方式
直接双击 `D:\llama.cpp\launcher\build.bat`，或在 PowerShell 中执行：
```powershell
D:\llama.cpp\launcher\build.ps1
# 如需清理重编：D:\llama.cpp\launcher\build.ps1 -Clean
# 如需自包含运行时（约 70 MB，免装 .NET Desktop Runtime）：D:\llama.cpp\launcher\build.ps1 -SelfContained
```
构建脚本会自动完成：
1. 将单文件发布产物输出到标准编译产物目录：`D:\llama.cpp\launcher\LlamaLauncher\bin\Release\net10.0-windows\win-x64\publish\LlamaLauncher.exe`
2. 在外层根目录自动创建/更新快捷方式：`D:\llama.cpp\LlamaLauncher.lnk`

最终直接双击外层的 `D:\llama.cpp\LlamaLauncher.lnk` 即可优雅使用。
