<table>
  <tr>
    <td width="136" align="center" valign="middle">
      <img src="icon-round.png" width="112" alt="ValleyServer" />
    </td>
    <td valign="middle">
      <h1 style="margin: 0;">ValleyServer</h1>
      <p>
        <strong>把星露谷搬到服务器上</strong> — 房主下线，农场照常运转，随时连入。<br/>
        <sub>无需 Steam 账号或客户端 · 永久开源免费 · 喜欢游戏请支持正版</sub>
      </p>
      <p>
        <a href="https://github.com/Lixeer/ValleyServer/releases"><img src="https://img.shields.io/github/v/release/Lixeer/ValleyServer?style=flat-square&color=4F7942&label=Release" alt="Release" /></a>
        <a href="LICENSE"><img src="https://img.shields.io/github/license/Lixeer/ValleyServer?style=flat-square&color=6B4423&label=License" alt="License" /></a>
        <a href="https://github.com/Lixeer/ValleyServer/stargazers"><img src="https://img.shields.io/github/stars/Lixeer/ValleyServer?style=flat-square&color=D4A017&label=Stars" alt="Stars" /></a>
        <a href="README_en.md"><img src="https://img.shields.io/badge/Lang-English-2F363D?style=flat-square" alt="English" /></a>
      </p>
    </td>
  </tr>
</table>

```text
$ ./ValleyServer
[World] Loaded 'PelicanFarm' (Year 1 · Spring 1 · 06:00)
[Clock] Paused — waiting for first farmer to join
[Net]   Listening on UDP 24642  (type `help` for commands)
```

---

### 两条主线，按需自取

<table>
  <tr>
    <td width="50%" valign="top">
      <h3>3.x · 原生无头端 <code>实验性</code></h3>
      <p>不启动游戏画面，直接驱动游戏程序集跑成真正的无头服务端——<b>更省内存、更低门槛、开包即跑</b>。</p>
      <p>
        从 <a href="https://github.com/Lixeer/ValleyServer/releases">Releases</a> 下载对应平台的压缩包（已自带 .NET 运行时），解压直接运行即可。首次启动自动生成 <code>config.json</code>，默认端口 <code>24642/udp</code>。
      </p>
      <p>
        适合：尝鲜、轻量化开服、研究联机协议或参与开发。<br/>
        <a href="docs/v3/README.md"><b>阅读 3.x 文档 →</b></a>
      </p>
    </td>
    <td width="50%" valign="top">
      <h3>2.x · MOD + Docker <code>维护模式</code></h3>
      <p>在真实游戏客户端里加载自动化 MOD（自动睡觉、跳过剧情、关闭弹窗），配合容器长期挂机。</p>
      <pre><code>cd oneclick-script && bash ./run.sh</code></pre>
      <p>
        启动后打开 <code>http://&lt;IP&gt;:5800</code>（VNC 默认密码 <code>041041</code>），MOD 目录首次为空，需自行放入 <code>ALOS</code> 等 MOD。
      </p>
      <p>
        适合：已在运行的存量服（仅做崩溃与兼容性修复；也可看生态位相近的 <a href="https://github.com/stardew-valley-dedicated-server/server">JunimoServer</a>）。<br/>
        <a href="docs/v2/README.md"><b>2.x 文档</b></a> · <a href="docs/v2/cookbook.md"><b>Docker 部署手册 →</b></a>
      </p>
    </td>
  </tr>
</table>

<p align="center">
  拿不准选哪条线？看 <a href="docs/version-guide.md"><b>版本选型指南</b></a> &nbsp;|&nbsp;
  MOD 说明见各目录下的 <code>Mods/*/README.md</code>
</p>

---

### 交流与反馈

欢迎在仓库提 `Issue` 和 `PR`。本仓库专注服务端与 MOD 本体，**不处理面板适配或第三方部署脚本类需求**；如果你有好用的社区部署方案，欢迎直接提 PR 把链接写进文档。

- **QQ 群（当前可加）**：[![QQ群#4](https://img.shields.io/badge/QQ群_%234-点击加入-3B82F6?style=flat-square)](https://qm.qq.com/q/XUzyb67T6C) &nbsp; **版本发布频道**：[![QQ频道](https://img.shields.io/badge/QQ频道-更新订阅-10B981?style=flat-square)](https://pd.qq.com/s/7gut1do04?b=5)

<details>
<summary>已满的历史 QQ 群（#1 – #3）</summary>
<br/>
<a href="https://qm.qq.com/q/vfn1YWMCRM"><img src="https://img.shields.io/badge/QQ群_%233-已满-6B7280?style=flat-square" alt="QQ群#3" /></a>
<a href="https://qm.qq.com/q/KhXvEqsw8g"><img src="https://img.shields.io/badge/QQ群_%232-已满-6B7280?style=flat-square" alt="QQ群#2" /></a>
<a href="https://qm.qq.com/q/Q8QaovnQWG"><img src="https://img.shields.io/badge/QQ群_%231-已满-6B7280?style=flat-square" alt="QQ群#1" /></a>
</details>

---

### 致谢、协议与支持

感谢 [Stardew Valley](https://www.stardewvalley.net) 带来的好游戏，以及 [SMAPI](https://github.com/Pathoschild/StardewModdingAPI)、[stardew-multiplayer-docker](https://github.com/printfuck/stardew-multiplayer-docker)、[JunimoServer](https://github.com/stardew-valley-dedicated-server/server) 社区的启发与生态支持。

项目基于 [Apache License 2.0](LICENSE) 开源。`Mods/` 下部分二次开发作品遵循原协议（如 [`ALOS`](Mods/ALOS/README.md) 基于 [perkmi/Always-On-Server-for-Multiplayer](https://github.com/perkmi/Always-On-Server-for-Multiplayer)，商用需署名原仓库），Release 中打包的第三方 MOD 版权归原作者所有。

<details>
<summary>贡献者 &amp; Star 趋势</summary>
<br/>
<a href="https://github.com/Lixeer/ValleyServer/graphs/contributors">
  <img src="https://contrib.rocks/image?repo=Lixeer/ValleyServer" alt="Contributors" />
</a>
<br/><br/>
<a href="https://star-history.dera.page/#Lixeer/ValleyServer&Date">
  <img src="https://star-history.dera.page/svg?repos=Lixeer/ValleyServer&type=Date" alt="Star History Chart" />
</a>
</details>

<details>
<summary>请作者喝杯咖啡（微信赞赏）</summary>
<br/>
<img src="docs/img/vx_pay.jpg" width="220" alt="微信赞赏码" />
</details>
