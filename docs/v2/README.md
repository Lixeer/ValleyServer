# 2.x — MOD-Based Unattended Hosting + Docker

**English** | [简体中文](README_zh.md)

Runs automation MODs on top of a real `Stardew Valley` + `SMAPI` client so the farm host runs automatically, packaged with Docker for out-of-the-box containerized deployment.

> [!IMPORTANT]
> 2.x is in **maintenance mode**: no new features are being added, and pull requests for feature enhancements or container-management setups are no longer accepted — only crash and compatibility fixes. Existing deployments keep working, and the container image, [Docker Cookbook](cookbook.md), and this document remain available. **New deployments are discouraged from starting with 2.x**; please check whether [3.x](../v3/README.md) meets your needs first.

## How It Works

At its core, 2.x is a "virtual display + `SMAPI` + game client" container:

- Real game client + `SMAPI`, able to load other MODs just like a normal game
- `ALOS` and companion MODs take over the farm host: auto-sleep, auto-skip cutscenes, and auto-close dialogs
- Automatically pauses when nobody is online, and patches the vanilla pause bug
- Executes control commands in a headless environment via `ChatCommand` / `ServerCMD` / `CommandWebUI`
- Containerized with Docker, including a WebUI / WebVNC interface so you can view the game screen in your browser

## When to Use It

| | Notes |
| :--- | :--- |
| Good fit | Existing 2.x servers already in production; setups that explicitly require a real client + `SMAPI` MODs |
| Not a good fit | New projects; workloads expecting active feature development; teams that don't want to maintain both a container and a full game client |

Because 2.x is frozen, if you want an actively maintained alternative in the same niche, consider evaluating [JunimoServer](https://github.com/stardew-valley-dedicated-server/server).

## Quick Start

```sh
cd oneclick-script
bash ./run.sh
```

After startup, visit `http://<server-ip>:5800` to open the web interface, switch to the VNC page, and enter the password (`041041` by default) to see the game's title screen. The MOD directory is empty on first launch — add `ALOS` and any other desired MODs yourself to enable unattended operation.

For full details on ports, volume mounts, and the compose file, see the [Docker Cookbook](cookbook.md).

## MODs Maintained in This Repository

The following MODs belong to the 2.x mainline. Their source code lives under `Mods/` and can also be used standalone:

| MOD | Purpose | Docs |
| :--- | :--- | :--- |
| `ALOS` (Always On Server) | Unattended server operation: auto-sleep, skip cutscenes, automated host actions | [Docs](../../Mods/ALOS/README.md) |
| `ServerCMD` | Run control commands in a headless server environment | [Docs](../../Mods/ServerCMD/README.md) |
| `ChatCommand` | Execute console commands from the in-game chat box | [Docs](../../Mods/ChatCommand/README.md) |
| `CommandWebUI` | Access the `SMAPI` console from a web browser | [Docs](../../Mods/CommandWebUI/README.md) |
| `ChangeServerPort` | Change the server listening port | [Docs](../../Mods/ChangeServerPort/README.md) |

> [!NOTE]
> GitHub Releases also bundle third-party MODs from other authors that pair well with this project. Copyright remains with their respective authors — you can find their repository URLs in each MOD's `manifest.json` and support them directly.

## Ports

| Port | Purpose |
| :--- | :--- |
| `24642/udp` | Game traffic port |
| `5800` | WebVNC for controlling the game in a browser |
| `5900` | VNC for direct connections via clients like TigerVNC (better performance) |
| `29103` | Reserved |

## FAQ

**Will 2.x receive new updates?**
No new features will be added. Only crash and compatibility fixes are accepted; PRs for feature enhancements or container-management tooling are no longer accepted.

**Can I load other SMAPI MODs?**
Yes — 2.x runs a real game client with `SMAPI`. However, multiplayer compatibility for third-party MODs must be tested on your own.

**Why do I see a blank screen / no game window on first start?**
Check in order: is port `5800` reachable -> did you enter the default VNC password `041041` -> is the MOD directory empty (an empty MOD directory on first launch is normal; you need to place `ALOS` and other MODs into it yourself).

**Where is the Docker image, and can I still pull it?**
The image and deployment workflow remain unchanged; see the [Docker Cookbook](cookbook.md). If pulling is slow, the cookbook explains acceleration options.

## Related Documentation

- [Version Guide](../version-guide.md): choosing between 2.x and 3.x
- [Docker Cookbook](cookbook.md): container deployment and compose file walkthrough
- [3.x Documentation](../v3/README.md): decompiled / mock protocol server
