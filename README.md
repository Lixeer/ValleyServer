<div align="center">

<table>
  <tr>
    <td width="132" align="center" valign="middle">
      <img src="icon-round.png" width="108" alt="ValleyServer" />
    </td>
    <td valign="middle">
      <h1 style="margin: 0 0 6px 0;">ValleyServer</h1>
      <p style="margin: 0 0 10px 0;">
        <strong>Move Stardew Valley onto a server</strong> — the farm stays online and joinable anytime, even when the host is away.<br/>
        <sub>No Steam account or client required · Free and open source forever · Please support the official game</sub>
      </p>
      <p style="margin: 0;">
        <a href="https://github.com/Lixeer/ValleyServer/releases"><img src="https://img.shields.io/github/v/release/Lixeer/ValleyServer?style=flat-square&color=4F7942&label=Release" alt="Release" /></a>
        <a href="LICENSE"><img src="https://img.shields.io/github/license/Lixeer/ValleyServer?style=flat-square&color=6B4423&label=License" alt="License" /></a>
        <a href="https://github.com/Lixeer/ValleyServer/stargazers"><img src="https://img.shields.io/github/stars/Lixeer/ValleyServer?style=flat-square&color=D4A017&label=Stars" alt="Stars" /></a>
        <a href="README_zh.md"><img src="https://img.shields.io/badge/Lang-%E7%AE%80%E4%BD%93%E4%B8%AD%E6%96%87-2F363D?style=flat-square" alt="简体中文" /></a>
      </p>
    </td>
  </tr>
</table>

<br/>

<img src="docs/img/cli-preview.svg" width="760" alt="ValleyServer CLI Startup" />

</div>

---

### Two Mainlines

<div align="center">

<table>
  <tr>
    <th width="50%" align="left">
      3.x · Native Headless Server &nbsp;
      <img src="https://img.shields.io/badge/Active%20Dev-Experimental-4F7942?style=flat-square" valign="middle" alt="Experimental" />
    </th>
    <th width="50%" align="left">
      2.x · MOD + Docker &nbsp;
      <img src="https://img.shields.io/badge/Maintenance-Frozen-6B7280?style=flat-square" valign="middle" alt="Maintenance Mode" />
    </th>
  </tr>
  <tr>
    <td valign="top">
      <p><b>Run Stardew Valley as a pure console application with no game GUI.</b></p>
      <ul>
        <li><b>Lighter &amp; leaner</b>: strips GUI and rendering for low memory usage, automatically pausing game time when nobody is online</li>
        <li><b>Easy to start</b>: bundles the .NET runtime — download from <a href="https://github.com/Lixeer/ValleyServer/releases">Releases</a>, extract and run; listens on <code>24642/udp</code> by default</li>
        <li><b>Best for</b>: trying out lightweight hosting, studying the multiplayer protocol, or contributing to development</li>
      </ul>
      <p>
        <a href="docs/v3/README.md"><b>3.x Usage &amp; Build Docs →</b></a>
      </p>
    </td>
    <td valign="top">
      <p><b>Run automation MODs inside the real game client, packaged in Docker for 24/7 hosting.</b></p>
      <ul>
        <li><b>Full vanilla</b>: loads auto-sleep, cutscene-skip, and dialog-dismiss MODs via <code>SMAPI</code> to manage the host</li>
        <li><b>Container deployment</b>: run <code>cd oneclick-script && bash ./run.sh</code>, then open port <code>5800</code> in your browser (VNC password <code>041041</code>)</li>
        <li><b>Current status</b>: crash and compatibility fixes only; for new long-term servers, also consider <a href="https://github.com/stardew-valley-dedicated-server/server">JunimoServer</a></li>
      </ul>
      <p>
        <a href="docs/v2/README.md"><b>2.x Docs</b></a> &nbsp;·&nbsp;
        <a href="docs/v2/cookbook.md"><b>Docker Cookbook →</b></a>
      </p>
    </td>
  </tr>
</table>

<sub>
  Not sure which mainline to pick? See the <a href="docs/version-guide.md"><b>Version Guide</b></a> &nbsp;·&nbsp;
  Individual MOD docs are in <code>Mods/*/README.md</code>
</sub>

</div>

---

### Community & Feedback

Issues and pull requests are welcome. This repository focuses strictly on the server and MODs themselves and **does not handle requests for control-panel integrations or third-party deployment setups**; if you build a great deployment tool, feel free to open a PR adding your project link to the docs.

- **QQ Group (open)**: [![QQ Group #4](https://img.shields.io/badge/QQ%20Group_%234-Join-3B82F6?style=flat-square)](https://qm.qq.com/q/XUzyb67T6C) &nbsp; **Release Announcements**: [![QQ Channel](https://img.shields.io/badge/QQ%20Channel-Releases-10B981?style=flat-square)](https://pd.qq.com/s/7gut1do04?b=5)

<details>
<summary>Full QQ Groups (#1 – #3)</summary>
<br/>
<a href="https://qm.qq.com/q/vfn1YWMCRM"><img src="https://img.shields.io/badge/QQ%20Group_%233-Full-6B7280?style=flat-square" alt="QQ Group #3" /></a>
<a href="https://qm.qq.com/q/KhXvEqsw8g"><img src="https://img.shields.io/badge/QQ%20Group_%232-Full-6B7280?style=flat-square" alt="QQ Group #2" /></a>
<a href="https://qm.qq.com/q/Q8QaovnQWG"><img src="https://img.shields.io/badge/QQ%20Group_%231-Full-6B7280?style=flat-square" alt="QQ Group #1" /></a>
</details>

---

### Credits, License & Support

Thanks to [Stardew Valley](https://www.stardewvalley.net) for creating such a wonderful game, and to [SMAPI](https://github.com/Pathoschild/StardewModdingAPI), [stardew-multiplayer-docker](https://github.com/printfuck/stardew-multiplayer-docker), and [JunimoServer](https://github.com/stardew-valley-dedicated-server/server) for inspiration and ecosystem support.

This project is open source under the [Apache License 2.0](LICENSE). Some derivative works under `Mods/` follow their original licenses (for instance, [`ALOS`](Mods/ALOS/README.md) is based on [perkmi/Always-On-Server-for-Multiplayer](https://github.com/perkmi/Always-On-Server-for-Multiplayer) and requires attributing the original repository for commercial use). Third-party MODs bundled in Releases remain the copyright of their respective authors.

<details>
<summary>Contributors &amp; Star History</summary>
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
<summary>Buy the author a coffee (WeChat Tip)</summary>
<br/>
<img src="docs/img/vx_pay.jpg" width="220" alt="WeChat donation QR code" />
</details>


### Sponsor & Managed Hosting

<div align="center">

<table>
  <tr>
    <td width="190" align="center" valign="middle">
      <a href="https://www.elfidc.com/stardewvalley.html">
        <img src="docs/img/sponsor-elfidc.png" width="160" alt="亿讯云" />
      </a>
    </td>
    <td valign="middle">
      <p style="margin: 0 0 6px 0;">
        <strong>亿讯云 · 专业游戏云</strong> &nbsp;
        <img src="https://img.shields.io/badge/Sponsor-官方赞助-0088FF?style=flat-square" valign="middle" alt="Sponsor" />
      </p>
      <p style="margin: 0 0 8px 0;">
        不想自己买机配环境、折腾端口映射？试试赞助商提供的 <b>星露谷专属游戏服务器</b> — 开箱即用，24 小时稳定在线，随时和好友联机。<br/>
        <sub><!-- 这里可填实际卖点，如：一键部署 / 专属控制面板 / 专属优惠码 XXX --></sub>
      </p>
      <p style="margin: 0;">
        <a href="https://www.elfidc.com/stardewvalley.html"><b>前往亿讯云查看星露谷套餐 →</b></a>
      </p>
    </td>
  </tr>
</table>

<sub>
  以上为项目赞助商推荐，服务器选购与售后请直接联系商家客服。
</sub>

</div>