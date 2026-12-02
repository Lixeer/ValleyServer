# ValleyServer Version Guide (2.x vs 3.x)

**English** | [简体中文](version-guide_zh.md)

ValleyServer maintains two mainlines — **2.x** and **3.x** — which differ completely in architecture and codebase location. This page only compares the two options; see the [2.x documentation](v2/README.md) and [3.x documentation](v3/README.md) for full details.

## Side-by-Side Comparison

| Dimension | 2.x (MOD + Docker) | 3.x (Decompiled / Mock Protocol Server) |
| :--- | :--- | :--- |
| Approach | Real game client + `SMAPI` + automation MODs | Decompiled assemblies + reflection / mocking, no GUI |
| Code location | `Mods/`, `oneclick-script/` | `src/ValleyServer/` |
| Requires game client | Yes | No (only decompiled DLLs & `Content`) |
| Has GUI | Yes (backgroundable + VNC) | No GUI, purely headless |
| Stability | High, but frozen (maintenance fixes only) | Low (experimental) |
| Version | `v2.x` | `v3.x` |
| Recommended for new users | No | Only for experimentation / research |
| Full docs | [2.x documentation](v2/README.md) | [3.x documentation](v3/README.md) |

## Which One Should I Use?

- **Already running a 2.x server** -> Stay on your current setup and refer to the [2.x documentation](v2/README.md) and [Docker Cookbook](v2/cookbook.md); you can still open an `issue` if you hit a crash.
- **Want to try a headless server or explore the protocol / decompilation** -> Head to the [3.x documentation](v3/README.md) and join the QQ group or open an `issue` (3.x is still experimental — do not use in production).
- **Need a long-term, production-stable server** -> Neither mainline is ideal right now: 2.x is frozen and 3.x is not mature yet. Consider [JunimoServer](https://github.com/stardew-valley-dedicated-server/server), or track 3.x's [current progress](v3/README.md#current-progress).
