## ServerCMD

**English** | [简体中文](README_zh.md)

A MOD for executing server control commands in a headless (no-GUI) server environment.

### Commands

| Command | Description |
| :--- | :--- |
| `ServerCMD.load_save <save_name>` | Load a save by name |
| `ServerCMD.set_multiplayermode <mode_id>` | Set multiplayer mode (`0`: off, `1`: LAN, `2`: online) |
| `ServerCMD.get_save_list` | List available saves |
| `ServerCMD.get_save_path` | Print the save directory path |
| `ServerCMD.new_save` | Create a new save |
| `ServerCMD.tp` | Teleport host (unfinished) |

### Usage

Enter any of the commands above in the SMAPI console, or pair with [ChatCommand](../ChatCommand/README.md) to run them from the in-game chat box with the `!cmd>` prefix.
