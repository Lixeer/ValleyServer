# 2.x Docker Cookbook

**English** | [简体中文](cookbook_zh.md)

This page is the container deployment guide for the [2.x mainline](README.md), used together with the `oneclick-script/` directory in this repository.

## 1. Install Docker and Docker Compose

Make sure both `docker` and `docker compose` (Compose v2) are installed first.

`docker` packages the application along with its required system libraries, configuration, and runtime into a portable container image, so it behaves consistently on any Docker-capable host without manually installing the game or runtime dependencies. `docker compose` orchestrates the container and keeps the configuration structured.

## 2. Prepare the Script Directory

Download (or clone) the `oneclick-script/` directory from this repository onto your server. All subsequent commands run inside this directory.

## 3. Pull and Start in One Command

```sh
cd oneclick-script
bash ./run.sh
```

> [!NOTE]
> The initial image pull can be slow depending on your connection to Docker Hub (no Steam game download is required). You can configure a Docker registry mirror or proxy; alternatively, users in China can contact the author in the QQ group for mirror acceleration traffic (a symbolic 1 RMB per day).

## 4. Verify Startup

Open `http://<server-ip>:5800` in your browser to see the web interface. Switch to the `vnc` page and enter the connection password (`041041` by default) to view the game's main menu, then simply host a multiplayer game inside the game UI.

> [!NOTE]
> The MOD directory is empty at this point — this is expected. To run the server unattended, place `ALOS` and other desired MODs into it.

## 5. Compose File Walkthrough

Below is the contents of [`docker-compose.yml`](../../oneclick-script/docker/docker-compose.yml):

```yml
version: "3.8"

services:
  stardew:
    image: lixeer/valley-server:v26.5
    container_name: stardew_server
    restart: unless-stopped

    volumes:
      - ./Mods:/content/Stardew Valley/Mods     # Mount host MOD folder into the container: persists across container rebuilds/deletions; place MODs here to take effect
      - ./Saves:/root/.config/StardewValley/Saves # Same as above, for save files

    ports:
      - "24642:24642/udp"  # Game port
      - "5800:5800"        # WebVNC port
      - "5900:5900"        # VNC port; connect directly with TigerVNC etc. for better performance than WebVNC
      - "29103:29103"      # Reserved port
```

| Volume / Port | Description |
| :--- | :--- |
| `./Mods` | MOD directory mapped from the host so it persists across container recreation; MODs must be placed here to load |
| `./Saves` | Save data directory |
| `24642/udp` | Game port |
| `5800` | WebVNC |
| `5900` | VNC, for direct connections using clients like TigerVNC |
| `29103` | Reserved |

## 6. Troubleshooting

Feel free to ask in the QQ group or open an `issue`, and include container logs (`docker compose logs`) when reporting problems. Related docs: [2.x Documentation](README.md) · [Version Guide](../version-guide.md).
