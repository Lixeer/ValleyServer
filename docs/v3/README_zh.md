# 3.x — 反编译 / mock 协议服务端（实验性）

[English](README.md) | **简体中文**

不启动真实游戏客户端，直接加载反编译得到的游戏程序集，通过反射与 mock 构造一个无 GUI 的原生无头服务器，并用 `Lidgren.Network` 直接实现星露谷的多人消息层。

> [!WARNING]
> 3.x 处于实验阶段，**不建议用于生产环境**。它依赖游戏内部实现，游戏更新后极易失效，并且缺少完整的游戏逻辑（农业、季节、NPC、任务、节日等）。选型对比见 [版本指南](../version-guide_zh.md)。

## 原理

- 通过 `HeadlessContentManager` mock 掉 `Texture2D` / `SpriteFont` 等图形资源
- 用 `FormatterServices.GetUninitializedObject` 绕过构造函数与 XNA 图形上下文检查
- 通过反射注入 `Game1` 静态字段、`Multiplayer`、`NullSDKHelper` 等
- 直接基于 `Lidgren.Network` 实现星露谷的信息层协议（握手、传送、广播等）
- 服务端本身没有 GUI，可以在 1 核 / 512 MB 级别的机器上运行

## 快速开始

从 [Releases](https://github.com/Lixeer/ValleyServer/releases) 下载对应平台的压缩包并解压，直接运行可执行文件即可——自带 .NET 运行时，目标机器无需安装：

| 平台 | 压缩包 |
| :--- | :--- |
| Windows x64 | `ValleyServer-win-x64.zip` |
| Linux x64 | `ValleyServer-linux-x64.zip` |

- 首次启动会在可执行文件旁生成 `config.json`，可按需修改；游戏资源目录可用 `VALLEY_CONTENT_PATH` 指定。
- 默认监听 `24642/udp`，可用 `--port` 覆盖。
- 控制台输入 `help` 查看指令，`stop`（别名 `shutdown`、`quit`）会保存所有 farmhand、断开客户端并优雅退出。

## 构建

需要 [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)。资源目录不在仓库里，先下载对应游戏版本（当前为 `1.6.15`）的 `Content`：

```sh
mkdir -p src/ValleyServer/Content
curl -L -o content.zip https://github.com/Lixeer/ValleyContent/releases/download/G1.6.15/Content.zip
unzip -q content.zip -d src/ValleyServer/Content
rm content.zip
```

发布独立运行版本（自带 .NET 运行时，目标机器无需安装）：

```sh
# Windows x64
dotnet publish src/ValleyServer/ValleyServer.csproj -c Release -r win-x64 --self-contained true -o publish/win-x64

# Linux x64
dotnet publish src/ValleyServer/ValleyServer.csproj -c Release -r linux-x64 --self-contained true -o publish/linux-x64
```

`csproj` 会把 `deps/` 下的原生依赖一并复制到输出目录，因此发布产物不依赖本机的游戏安装路径。CI 中相同的流程见 [`.github/workflows/build-server.yml`](../../.github/workflows/build-server.yml)。

## 源码结构

代码位于 [`src/ValleyServer`](../../src/ValleyServer) 与无头自动化测试客户端 [`src/ValleyClient`](../../src/ValleyClient)：

| 文件 / 目录 | 作用 |
| :--- | :--- |
| `Program.cs` | 精简启动入口：配置加载、环境初始化、世界选择、服务启动与退出钩子 |
| `HeadlessRuntime.cs` | 集中反射桥接（`GameInternals`）与无 GUI `Game1` 宿主环境（音频 / 输入 / 渐隐 / LZ4 原生库）初始化 |
| `WorldManager.cs` | 权威世界构建（按原版顺序初始化全地图、农舍与预分配 4 座农工小屋及初始家具礼盒）与掉落物测试 |
| `SaveManager.cs` | 单轨原子化星露谷标准 XML 存档读写（直接保存至服务端本地 `saves/`，不污染 `%APPDATA%`） |
| `SaveSelection.cs` | 启动时从 `Paths.SavesDirectory` 枚举或交互选择世界存档 |
| `HeadlessGameServer.cs` | 基于认证会话注册表的 `GameServer` 实现（大厅隔离、防槽位并发抢占、标准握手序、聊天、跨图传送、`FarmerTeam` 同步） |
| `SimulationLoop.cs` | 确定性单线程 60Hz 主模拟循环（含 `FarmerTeam.Update()` 互斥锁仲裁与无头宿主瞬时完成传送请求） |
| `OvernightCoordinator.cs` | 单线程无锁隔夜结算（`NewDaySynchronizer` 屏障内直接驱动网络泵，零后台线程竞态） |
| `Protocol.cs` | 多人协议消息类型常量与网络包诊断描述 |
| `ServerConfig.cs`、`ConfigLoader.cs` | 分层配置模型与 `config.json` / CLI / 环境变量解析 |
| `Program.Commands.cs`、`ConsoleCommandReader.cs`、`ServerCommand.cs` | 控制台指令框架与内置命令（`help`、`status`、`saves`、`save`、`world`、`resync`、`stop`） |
| `Program.Shutdown.cs` | 优雅停服与自动存档流程 |
| `HeadlessContentManager.cs`、`HeadlessDisplayDevice.cs` | 无 GUI 纹理 / 字体资源 Mock 与 `xTile` 显示设备实现 |
| `MockLidgrenMessageUtils.cs` | 网络消息构造辅助 |
| `../ValleyClient/` | 真实协议栈多进程无头自动化客户端与 9 阶段回归验收套件 |
| `deps/` | 游戏核心程序集与原生压缩依赖（`Stardew Valley.dll`、`MonoGame.Framework.dll`、`Lidgren.Network.dll`、`xTile.dll`、`liblwjgl_lz4` 等） |
| `Content/` | 游戏数据资源，**不在版本库中**，需按上方步骤下载或通过环境变量指定 |

## 配置项

`config.json` 的缺省值即当前的内置默认行为，只填写需要改动的字段也可以。完整默认值见 [`ServerConfig.cs`](../../src/ValleyServer/ServerConfig.cs)：

| 配置段 | 关键项 | 默认值 |
| :--- | :--- | :--- |
| `Network` | `Port` / `MaxConnections` / `ConnectionTimeoutSeconds` | `24642` / `16` / `30` |
| `World` | `FarmType` / `FarmName` / `HostName` / `StartingCabins` / `MaxFarmhands` | `0` / `HeadlessFarm` / `Host` / `4` / `4` |
| `Simulation` | `MillisecondsPerTenMinutes`：真实毫秒数与游戏内 10 分钟的换算 | `7000` |
| `Paths` | `ContentPath`：游戏资源目录（留空自动探测）；`SavesDirectory`：服务端世界存档根目录；`WorldSave`：启动加载的存档文件夹名（或 `new`） | 留空 / `saves` / 留空 |

命令行与环境变量：

- `--port <1024-65535>`：覆盖监听端口，非法值会被忽略并保留配置值。
- `--save <folder|new>`：指定启动加载的存档目录名，或传入 `new` 创建新世界。
- `--saves-dir <path>` / `VALLEY_SAVES_PATH`：覆盖服务端世界存档根目录（默认 `./saves`）。
- `VALLEY_CONTENT_PATH`：指定 `Content` 资源目录，优先级高于配置文件。
- `VALLEY_GAME_PATH`：指定本机星露谷安装目录，用于加载原生依赖与资源探测兜底。

## 自动化无头客户端测试

仓库内置 [`src/ValleyClient`](../../src/ValleyClient)，可直接运行 9 阶段多客户端端到端回归测试（涵盖大厅并发抢槽保护、握手时序、大厅广播隔离、小屋家具与室内箱子同步、公聊私聊、`FarmerTeam` 互斥锁与全局背包同步、跨图传送、隔夜出货箱收益结算及停服存档重载）：

```sh
dotnet run --project src/ValleyClient/ValleyClient.csproj -- test
```

## 当前进度

已经跑通的部分包括客户端发现 / 连接 / 握手、farmhand 列表与新建、玩家之间的介绍（`ServerIntroduction` / `PlayerIntroduction` / `LocationIntroduction`）、传送与位置根同步、部分消息的广播转发、昼夜切换的 `NewDaySync` / `NetReady` 同步，以及 farmhand 存档的落盘。

尚未完成的部分：完整的游戏逻辑（农业、季节推进、NPC、任务、节日等）。最新进展以代码为准，欢迎通过 QQ 群或 `issue` 参与——我们正在编写一个用于分析星露谷源码、整理协议文档的 `agent`。

## 已知限制

- 仍依赖从 [Lixeer/ValleyContent](https://github.com/Lixeer/ValleyContent) 下载的 `Content` 资源。
- 缺少完整的游戏逻辑支撑，很多玩法相关的行为尚不成立。
- 大量依赖反射与 mock 绕过构造函数与图形上下文检查，**游戏版本升级后极易失效**。
- 代码中保留了硬编码的兜底路径（例如 `Program.cs` 中的 `D:\app\steam\...`），在其他机器上请用 `VALLEY_CONTENT_PATH` / `VALLEY_GAME_PATH` 覆盖。

## 常见问题

**为什么 3.x 缺少农业、季节、NPC、节日这些内容？**
3.x 目前只 mock 了运行服务器所必需的最小游戏状态，完整的游戏逻辑尚未实现。当前进度见上方「当前进度」。

**3.x 为什么还要下载 `Content` 资源？**
本仓库不包含游戏的贴图与数据资源，因此运行时（以及构建时）需要从 [Lixeer/ValleyContent](https://github.com/Lixeer/ValleyContent) 获取对应游戏版本的 `Content.zip`。

**需要 Steam 账号或正版游戏吗？**
都不需要，3.x 的构建与运行都不依赖游戏账号，也不需要 Steam 客户端。

**服务器资源占用高吗？**
即使全量加载地图坐标状态也不会超过 1 GB 内存，实测在 1 核 N150 + 500 MB 内存的环境下可以流畅运行。

**可以加载 SMAPI MOD 吗？**
架构上可以把 `SMAPI` 当作修改入口，但完全拥抱 SMAPI 生态并不现实——好在很多 MOD 属于 `Only Client`。如果需要完整的 MOD 能力，请使用 [2.x](../v2/README_zh.md)。

## 相关文档

- [版本指南](../version-guide_zh.md)：2.x 与 3.x 的选型对比
- [2.x 文档](../v2/README_zh.md)：基于 MOD 的无人值守 + Docker（维护模式）
