# LlamaLauncher

一个轻量、原生的 Windows 11 图形化 **`llama-server` 启动与管理器**（C# / .NET 10 WPF），替代手动维护 `.bat` 脚本与 WSL2 端口转发，面向本地大语言模型聊天、多模态识图以及手机局域网 / 热点扫码直连场景。

## 核心特性

- **原生 Windows 11 Fluent 体验**：基于 .NET 10 WPF `ThemeMode="System"`，自动跟随系统浅色/深色主题，无 Electron 重型运行时。
- **递归模型扫描与同目录 `mmproj` 自动联动**：
  - 递归扫描 `models\<厂家>\` 子目录中的 `*.gguf` 文件并按厂家分组展示（如 `[google] gemma-4-... (15.64 GB)`）；
  - 自动折叠多片拆分模型（仅保留 `00001-of-xxxxx.gguf` 入口并汇总总大小）；
  - 选中主模型时自动查找并关联**同一目录**下的 `mmproj` 视觉模块，避免跨模型误配。
- **多套预设管理**：支持保存、另存为、新建、查看配置文件（`config\presets.json`）与删除预设，自动恢复上次配置。
- **可靠的进程管控与实时监控**：
  - 通过 Win32 Job Object（`JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE`）绑定 `llama-server.exe`，主程序意外关闭时由系统内核自动回收子进程，杜绝内存残留；
  - `/health` 健康检查识别加载中 / 运行中 / 异常退出状态，顶部实时展示**运行时长、内存占用与每秒生成速率（`t/s`）**；
  - 2000 行环形缓冲 UTF-8 实时日志控制台，支持自动滚动、一键复制与清空。
- **手机局域网 / 热点扫码直连**：
  - 自动筛选真实局域网与 Windows 移动热点 IPv4（排除 WSL / Hyper-V / APIPA 等虚拟网卡），离线生成访问二维码；
  - 支持监听 `0.0.0.0`、`127.0.0.1` 或**绑定单一网卡 IP**（如仅绑定热点 IP 实现隔离），并支持 `--api-key` 鉴权与一键配置专用/域网络防火墙入站端口。
- **系统托盘驻留**：可选关闭窗口时最小化到系统托盘，右键托盘图标快速打开 Web UI、停止服务或完全退出。

## 目录结构

```text
llama.cpp/
├── README.md
├── .gitignore
├── LlamaLauncher.lnk            # 一键构建自动生成的外层快捷方式（不入库）
├── bin/                         # 放置官方预编译 Windows 版 llama.cpp（不入库）
├── models/                      # 按厂家分目录存放 GGUF 主模型与 mmproj（不入库）
│   ├── google/                  # 示例目录
│   └── qwen/                    # 示例目录
├── config/                      # 运行时自动生成 settings.json / presets.json（不入库）
│   ├── presets.example.json     # 预设配置模板（可复制改名为 presets.json 参考）
│   └── settings.example.json    # 全局设置模板
└── launcher/                    # C# WPF 启动器源码与一键构建脚本
    ├── Directory.Build.props    # 统一将编译缓存重定向至 .build/，保持 src/ 纯净
    ├── build.bat                # 双击一键编译发布并更新外层快捷方式
    ├── build.ps1                # PowerShell 构建脚本（支持 -Version / -Clean / -SelfContained）
    ├── LlamaLauncher.sln
    ├── src/                     # 纯净源码目录（不含 bin/ 与 obj/）
    │   └── LlamaLauncher.csproj
    ├── dist/                    # 发布产物目录（不入库）
    │   └── LlamaLauncher-v1.0.0-win-x64.exe
    └── .build/                  # 编译中间缓存（不入库）
```

## 快速开始

### 1. 环境要求
- Windows 11 x64（或 Windows 10 x64）
- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)（编译与默认框架依赖发布需要）

### 2. 准备 `llama.cpp` 二进制
1. 前往 [ggml-org/llama.cpp Releases](https://github.com/ggml-org/llama.cpp/releases) 下载对应硬件的 Windows 预编译包（如 `llama-bXXXX-bin-win-vulkan-x64.zip`、`win-cuda` 或 `win-cpu`）。
2. 将压缩包内的 `llama-server.exe` 及全部 `.dll` 解压到本仓库的 `bin\` 目录中。

### 3. 准备 GGUF 模型
按厂家建子目录放入 `models\`，例如：

```text
models/
└── google/
    ├── gemma-4-26B-A4B-it-Q4_K_M.gguf
    └── gemma-4-26B-A4B-it-mmproj-BF16.gguf
```

### 4. 一键构建与启动
直接双击 `launcher\build.bat`，或在 PowerShell 中运行：

```powershell
# 默认发布（单文件 ~570 KB，版本号自动读取 .csproj 中的 <Version>）
.\launcher\build.ps1

# 指定版本号发布（输出 LlamaLauncher-v1.0.1-win-x64.exe）
.\launcher\build.ps1 -Version 1.0.1

# 清理后重新编译
.\launcher\build.ps1 -Clean

# 自包含发布（单文件包含运行时，可在未安装 .NET 的 Windows 机器运行）
.\launcher\build.ps1 -SelfContained
```

构建脚本会自动：
1. 将带版本号的单文件产物输出到 `launcher\dist\LlamaLauncher-v1.0.0-win-x64.exe`；
2. 在根目录创建/更新快捷方式 `LlamaLauncher.lnk`。

完成后直接双击根目录的 **`LlamaLauncher.lnk`** 即可启动。

## 使用说明

- **纯 CPU vs GPU / 核显加速**：
  - 当 `GPU / 核显层数 (-ngl)` 设为 `0` 时，启动器会自动附加 `--device none`，确保在使用 Vulkan/CUDA 预编译包时彻底走纯 CPU、不触发核显缓冲分配错误；
  - 若独显或核显显存充足，可将 `-ngl` 调整为 `20`、`99` 等按需卸载。
- **手机扫码与局域网安全**：
  - 将监听地址设为 `0.0.0.0`（或指定某张局域网/热点网卡 IP），点击启动并确认防火墙放行后，手机连入同一 Wi-Fi / 热点扫码即可直接打开 Web UI 聊天与上传图片识图；
  - 在共享网络环境下，建议填写 **API Key (`--api-key`)** 保护访问安全。
- **配置持久化**：
  - 界面修改参数后点击顶部 **保存** 会写入 `config\presets.json`；点击 **查看文件** 可直接打开该 JSON 文件查看或手动编辑。
