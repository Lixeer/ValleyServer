<div align="center">

<table>
  <tr>
    <td width="132" align="center" valign="middle">
      <img src="icon-round.png" width="108" alt="ValleyServer" />
    </td>
    <td valign="middle">
      <h1 style="margin: 0 0 6px 0;">ValleyServer</h1>
      <p style="margin: 0 0 10px 0;">
        <strong>把星露谷搬到服务器上</strong> — 房主下线，农场照常运转，随时连入。<br/>
        <sub>无需 Steam 账号或客户端 · 永久开源免费 · 喜欢游戏请支持正版</sub>
      </p>
      <p style="margin: 0;">
        <a href="https://github.com/Lixeer/ValleyServer/releases"><img src="https://img.shields.io/github/v/release/Lixeer/ValleyServer?style=flat-square&color=4F7942&label=Release" alt="Release" /></a>
        <a href="LICENSE"><img src="https://img.shields.io/github/license/Lixeer/ValleyServer?style=flat-square&color=6B4423&label=License" alt="License" /></a>
        <a href="https://github.com/Lixeer/ValleyServer/stargazers"><img src="https://img.shields.io/github/stars/Lixeer/ValleyServer?style=flat-square&color=D4A017&label=Stars" alt="Stars" /></a>
        <a href="README.md"><img src="https://img.shields.io/badge/Lang-English-2F363D?style=flat-square" alt="English" /></a>
      </p>
    </td>
  </tr>
</table>

<br/>

<img src="docs/img/cli-preview.svg" width="760" alt="ValleyServer CLI Startup" />

</div>

---

### 两条主线

<div align="center">

<table>
  <tr>
    <th width="50%" align="left">
      3.x · 原生无头服务端 &nbsp;
      <img src="https://img.shields.io/badge/活跃开发-实验性-4F7942?style=flat-square" valign="middle" alt="实验性" />
    </th>
    <th width="50%" align="left">
      2.x · MOD + Docker &nbsp;
      <img src="https://img.shields.io/badge/维护模式-已冻结-6B7280?style=flat-square" valign="middle" alt="维护模式" />
    </th>
  </tr>
  <tr>
    <td valign="top">
      <p><b>不跑游戏画面，直接把星露谷跑成一个纯控制台程序。</b></p>
      <ul>
        <li><b>更轻更省</b>：剥离 GUI 与渲染，低内存占用，无人在线时自动暂停游戏时间</li>
        <li><b>上手简单</b>：自带 .NET 运行时，从 <a href="https://github.com/Lixeer/ValleyServer/releases">Releases</a> 解压直接运行，默认监听 <code>24642/udp</code></li>
        <li><b>适合人群</b>：想尝鲜轻量化开服、研究多人联机协议或一起参与开发</li>
      </ul>
      <p>
        <a href="docs/v3/README_zh.md"><b>3.x 使用与构建文档 →</b></a>
      </p>
    </td>
    <td valign="top">
      <p><b>在真实游戏里挂自动化 MOD，打包进容器 24 小时值守。</b></p>
      <ul>
        <li><b>完整原版</b>：通过 <code>SMAPI</code> 加载自动睡觉、跳过剧情、关闭弹窗等 MOD 托管房主</li>
        <li><b>容器部署</b>：执行 <code>cd oneclick-script && bash ./run.sh</code>，浏览器访问 <code>5800</code> 端口（VNC 密码 <code>041041</code>）</li>
        <li><b>当前状态</b>：仅保留崩溃与兼容性修复；新开长期服也可评估 <a href="https://github.com/stardew-valley-dedicated-server/server">JunimoServer</a></li>
      </ul>
      <p>
        <a href="docs/v2/README_zh.md"><b>2.x 文档</b></a> &nbsp;·&nbsp;
        <a href="docs/v2/cookbook_zh.md"><b>Docker 部署手册 →</b></a>
      </p>
    </td>
  </tr>
</table>

<sub>
  拿不准用哪条线？看 <a href="docs/version-guide_zh.md"><b>版本选型指南</b></a> &nbsp;·&nbsp;
  各 MOD 说明见 <code>Mods/*/README_zh.md</code>
</sub>

</div>

---

### 交流与反馈

欢迎提 `Issue` 和 `PR`。本仓库只关注服务端与 MOD 本体，**不处理面板适配或第三方部署方案类请求**；如果你做了好用的部署工具，欢迎直接提 PR 把项目链接加进文档。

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

项目基于 [Apache License 2.0](LICENSE) 开源。`Mods/` 下部分二次开发作品遵循原协议（如 [`ALOS`](Mods/ALOS/README_zh.md) 基于 [perkmi/Always-On-Server-for-Multiplayer](https://github.com/perkmi/Always-On-Server-for-Multiplayer)，商用需署名原仓库），Release 中打包的第三方 MOD 版权归原作者所有。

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


### 赞助与云托管推荐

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