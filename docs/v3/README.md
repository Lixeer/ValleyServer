# 3.x — Decompiled / Mock Protocol Server (Experimental)

**English** | [简体中文](README_zh.md)

Instead of launching the real game client, 3.x loads decompiled game assemblies directly, uses reflection and mocks to construct a GUI-less native headless server, and implements Stardew Valley's multiplayer messaging layer directly over `Lidgren.Network`.

> [!WARNING]
> 3.x is experimental and **not recommended for production use**. It relies on internal game implementation details that can easily break across game updates, and it lacks complete gameplay logic (farming, seasons, NPCs, quests, festivals, etc.). See the [Version Guide](../version-guide.md) to compare mainlines.

## How It Works

- Mocks graphical assets such as `Texture2D` and `SpriteFont` via `HeadlessContentManager`
- Bypasses constructors and XNA graphics-context checks using `FormatterServices.GetUninitializedObject`
- Injects `Game1` static fields, `Multiplayer`, `NullSDKHelper`, and other internals via reflection
- Implements Stardew Valley's messaging protocol (handshakes, warps, broadcasts, etc.) directly on top of `Lidgren.Network`
- Runs completely without a GUI and fits comfortably on a 1 vCPU / 512 MB machine

## Quick Start

Download the archive for your platform from [Releases](https://github.com/Lixeer/ValleyServer/releases), extract it, and run the executable directly — the .NET runtime is bundled, so nothing needs to be installed on the target machine:

| Platform | Archive |
| :--- | :--- |
| Windows x64 | `ValleyServer-win-x64.zip` |
| Linux x64 | `ValleyServer-linux-x64.zip` |

- A `config.json` file is generated beside the executable on first run and can be edited as needed; specify the game assets folder via `VALLEY_CONTENT_PATH`.
- Listens on `24642/udp` by default; override with `--port`.
- Type `help` in the console to list commands. `stop` (aliases: `shutdown`, `quit`) saves all farmhands, disconnects clients, and exits gracefully.

## Building from Source

Requires the [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0). Game assets are not stored in this repository, so download the `Content` archive matching the target game version (currently `1.6.15`):

```sh
mkdir -p src/ValleyServer/Content
curl -L -o content.zip https://github.com/Lixeer/ValleyContent/releases/download/G1.6.15/Content.zip
unzip -q content.zip -d src/ValleyServer/Content
rm content.zip
```

Publish a self-contained build (bundles the .NET runtime so the target machine needs no separate installation):

```sh
# Windows x64
dotnet publish src/ValleyServer/ValleyServer.csproj -c Release -r win-x64 --self-contained true -o publish/win-x64

# Linux x64
dotnet publish src/ValleyServer/ValleyServer.csproj -c Release -r linux-x64 --self-contained true -o publish/linux-x64
```

The `.csproj` copies native dependencies from `deps/` into the output directory, so published builds do not depend on a local game installation path. See [`.github/workflows/build-server.yml`](../../.github/workflows/build-server.yml) for the exact CI build steps.

## Source Structure

Source code lives in [`src/ValleyServer`](../../src/ValleyServer) alongside the headless automated test client [`src/ValleyClient`](../../src/ValleyClient):

| File / Directory | Purpose |
| :--- | :--- |
| `Program.cs` | Minimal entry point: configuration loading, environment initialization, world selection, server startup, and shutdown hooks |
| `HeadlessRuntime.cs` | Centralized reflection bridge (`GameInternals`) and GUI-less `Game1` host initialization (audio / input / fade / LZ4 native library) |
| `WorldManager.cs` | Authoritative world construction (initializes all maps, farmhouse, 4 pre-allocated cabins with starter furniture gift boxes in vanilla order) and debris pickup tests |
| `SaveManager.cs` | Single-track atomic Stardew Valley standard XML save read/write (saved directly to local server `saves/` without polluting `%APPDATA%`) |
| `SaveSelection.cs` | Enumerates or interactively selects a world save from `Paths.SavesDirectory` at startup |
| `HeadlessGameServer.cs` | Authenticated session-registry `GameServer` implementation (lobby isolation, concurrent slot-claim protection, standard handshake sequence, chat, cross-map warping, `FarmerTeam` sync) |
| `SimulationLoop.cs` | Deterministic single-threaded 60Hz main simulation loop (including `FarmerTeam.Update()` mutex arbitration and instant warp completion for the headless host) |
| `OvernightCoordinator.cs` | Single-threaded lock-free overnight settlement (pumps the network directly inside the `NewDaySynchronizer` barrier with zero background-thread races) |
| `Protocol.cs` | Multiplayer protocol message type constants and packet diagnostic descriptions |
| `ServerConfig.cs`, `ConfigLoader.cs` | Hierarchical config model and `config.json` / CLI / environment variable parsing |
| `Program.Commands.cs`, `ConsoleCommandReader.cs`, `ServerCommand.cs` | Console command framework and built-in commands (`help`, `status`, `saves`, `save`, `world`, `resync`, `stop`) |
| `Program.Shutdown.cs` | Graceful shutdown and auto-save sequence |
| `HeadlessContentManager.cs`, `HeadlessDisplayDevice.cs` | GUI-less texture / font mocks and `xTile` display device implementation |
| `MockLidgrenMessageUtils.cs` | Network message construction helpers |
| `../ValleyClient/` | Real-protocol-stack multi-process headless automated client and 9-stage regression test suite |
| `deps/` | Core game assemblies and native compression libraries (`Stardew Valley.dll`, `MonoGame.Framework.dll`, `Lidgren.Network.dll`, `xTile.dll`, `liblwjgl_lz4`, etc.) |
| `Content/` | Game data assets, **not tracked in git**; download via the steps above or set via environment variable |

## Configuration

Any omitted fields in `config.json` fall back to built-in defaults, so you only need to specify values you want to change. See [`ServerConfig.cs`](../../src/ValleyServer/ServerConfig.cs) for the full list of defaults:

| Section | Key Options | Default |
| :--- | :--- | :--- |
| `Network` | `Port` / `MaxConnections` / `ConnectionTimeoutSeconds` | `24642` / `16` / `30` |
| `World` | `FarmType` / `FarmName` / `HostName` / `StartingCabins` / `MaxFarmhands` | `0` / `HeadlessFarm` / `Host` / `4` / `4` |
| `Simulation` | `MillisecondsPerTenMinutes`: real-world milliseconds per 10 in-game minutes | `7000` |
| `Paths` | `ContentPath`: game assets directory (auto-detected if empty); `SavesDirectory`: root directory for server world saves; `WorldSave`: save folder name to load at startup (or `new`) | empty / `saves` / empty |

CLI flags and environment variables:

- `--port <1024-65535>`: overrides the listening port (invalid values are ignored and fall back to config).
- `--save <folder|new>`: specifies the save directory name to load on startup, or `new` to create a new world.
- `--saves-dir <path>` / `VALLEY_SAVES_PATH`: overrides the root server saves directory (default `./saves`).
- `VALLEY_CONTENT_PATH`: specifies the `Content` assets directory, taking precedence over `config.json`.
- `VALLEY_GAME_PATH`: specifies a local Stardew Valley installation directory as a fallback for native dependencies and asset detection.

## Automated Headless Client Tests

The repository includes [`src/ValleyClient`](../../src/ValleyClient) to run a 9-stage multi-client end-to-end regression suite (covering concurrent lobby slot-claim protection, handshake ordering, lobby broadcast isolation, cabin furniture & indoor chest sync, public/private chat, `FarmerTeam` mutex & global inventory sync, cross-map warping, overnight shipping-bin earnings settlement, and shutdown save/reload):

```sh
dotnet run --project src/ValleyClient/ValleyClient.csproj -- test
```

## Current Progress

Features already working include client discovery / connection / handshake, farmhand listing and creation, player introductions (`ServerIntroduction` / `PlayerIntroduction` / `LocationIntroduction`), warping and location-root sync, partial message broadcast forwarding, day/night transitions via `NewDaySync` / `NetReady`, and farmhand save persistence.

Not yet complete: full gameplay simulation (farming, seasonal progression, NPCs, quests, festivals, etc.). Refer to the codebase for the latest status, and feel free to get involved via the QQ group or `issues` — we are also building an `agent` to analyze Stardew Valley's source and document its protocol.

## Known Limitations

- Still requires `Content` assets downloaded from [Lixeer/ValleyContent](https://github.com/Lixeer/ValleyContent).
- Lacks full gameplay logic, so many in-game mechanics are not yet functional.
- Relies heavily on reflection and mocking to bypass constructors and graphics checks, meaning **game updates can easily break compatibility**.
- Contains hardcoded fallback paths in code (e.g., `D:\app\steam\...` in `Program.cs`); override them on other machines via `VALLEY_CONTENT_PATH` / `VALLEY_GAME_PATH`.

## FAQ

**Why does 3.x lack farming, seasons, NPCs, and festivals?**
3.x currently mocks only the minimal game state required to run the server; full gameplay logic is not implemented yet. See "Current Progress" above for what works today.

**Why does 3.x still need `Content` assets downloaded?**
This repository does not ship the game's textures or data assets, so at runtime (and during build) you must obtain `Content.zip` for the matching game version from [Lixeer/ValleyContent](https://github.com/Lixeer/ValleyContent).

**Do I need a Steam account or an owned copy of the game?**
No. Neither building nor running 3.x requires a game account or the Steam client.

**How heavy is the server resource usage?**
Even with all map coordinate states loaded, memory stays under 1 GB; in testing it runs smoothly on a 1-core N150 with 500 MB of RAM.

**Can it load SMAPI MODs?**
Architecturally `SMAPI` could serve as an entry point for modifications, but embracing the full SMAPI ecosystem isn't realistic — fortunately many MODs are client-only (`Only Client`). If you need full MOD support, use [2.x](../v2/README.md).

## Related Documentation

- [Version Guide](../version-guide.md): choosing between 2.x and 3.x
- [2.x Documentation](../v2/README.md): MOD-based unattended hosting + Docker (maintenance mode)
