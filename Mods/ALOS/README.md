## ALOS (Always On Server) Documentation

**English** | [简体中文](README_zh.md)

### 😀 Supported & Planned Features
| Feature Description                                      | Status |
| :------------------------------------------------------- | :----- |
| Automatically handles and skips most festivals & events  | ✅      |
| Automatically pauses when no players are online          | ✅      |
| Patch for the vanilla game pause bug                     | ✅      |
| Events from other MODs                                   | ❌      |
| Quests that must be accepted/completed by the farm host  | ❌      |


### 🥳 Vanilla Festival & Event Support
As seen in the source code, the following festivals and events are currently supported:
```csharp
        SDate eggFestival = new SDate(13, "spring");
        SDate dayAfterEggFestival = new SDate(14, "spring");
        SDate flowerDance = new SDate(24, "spring");
        SDate luau = new SDate(11, "summer");
        SDate danceOfJellies = new SDate(28, "summer");
        SDate stardewValleyFair = new SDate(16, "fall");
        SDate spiritsEve = new SDate(27, "fall");
        SDate festivalOfIce = new SDate(8, "winter");
        SDate feastOfWinterStar = new SDate(25, "winter");
        SDate granpasGhost = new SDate(1, "spring", 3);
```
| Festival / Event | Status |
| :--- | :--- |
| `eggFestival` (Egg Festival) | ✅ |
| `flowerDance` (Flower Dance) | ✅ |
| `luau` (Luau) | ✅ |
| `stardewValleyFair` (Stardew Valley Fair) | ✅ |
| `spiritsEve` (Spirit's Eve) | ✅ |
| `festivalOfIce` (Festival of Ice) | ✅ |
| `feastOfWinterStar` (Feast of the Winter Star) | ✅ |
| `grampasGhost` (Grandpa's Ghost in Year 3) | ✅ |
| Player Wedding Event | ❌ |

> Please check the Stardew Valley Wiki for details about these festivals (including start and end times) before asking broad questions like "why doesn't the bot participate in festivals?".

### ⚙️ Configuration Options
```json
{
  "serverHotKey": "F9",
  "profitmargin": 100,
  "upgradeHouse": 0,
  "petname": "QianWen",
  "farmcavechoicemushrooms": true,
  "communitycenterrun": true,
  "timeOfDayToSleep": 2200,
  "allowSleepBeforeTimeOfDayToSleep": false,
  "lockPlayerChests": true,
  "clientsCanPause": false,
  "copyInviteCodeToClipboard": true,
  "festivalsOn": true,
  "eggHuntCountDownConfig": 60,
  "flowerDanceCountDownConfig": 60,
  "luauSoupCountDownConfig": 60,
  "jellyDanceCountDownConfig": 60,
  "grangeDisplayCountDownConfig": 60,
  "iceFishingCountDownConfig": 60,
  "endofdayTimeOut": 300,
  "fairTimeOut": 1200,
  "spiritsEveTimeOut": 900,
  "winterStarTimeOut": 900,
  "eggFestivalTimeOut": 120,
  "flowerDanceTimeOut": 120,
  "luauTimeOut": 120,
  "danceOfJelliesTimeOut": 120,
  "festivalOfIceTimeOut": 120,
  "warpCoordForFarm": {
    "X": 64,
    "Y": 15
  },
  "warpCoordForBed": {
    "X": 0,
    "Y": 0
  }
}
```

| Option | Description | Default |
|---|---|---|
| `serverHotKey` | Hotkey to toggle the MOD on/off | `F9` |
| `profitmargin` | Profit margin percentage | `100` |
| `upgradeHouse` | Farmhouse upgrade level | `0` |
| `petname` | Pet name | `QianWen` |
| `farmcavechoicemushrooms` | Farm cave choice (`true` for mushrooms, `false` for fruit bats) | `true` |
| `communitycenterrun` | Whether to take the Community Center route | `true` |
| `timeOfDayToSleep` | Daily sleep time (24-hour format, e.g., `2200` for `22:00`; use `0900` for 9:00 AM, or trigger `alos.go_to_sleep`) | `2200` |
| `allowSleepBeforeTimeOfDayToSleep` | Allow sleeping before `timeOfDayToSleep` | `false` |
| `lockPlayerChests` | Lock player chests | `true` |
| `clientsCanPause` | Allow connected clients to pause the game | `false` |
| `copyInviteCodeToClipboard` | Automatically copy the invite code to the clipboard | `true` |
| `festivalsOn` | Enable automated festival handling | `true` |
| `eggHuntCountDownConfig` | Egg Hunt countdown duration (seconds) | `60` |
| `flowerDanceCountDownConfig` | Flower Dance countdown duration (seconds) | `60` |
| `luauSoupCountDownConfig` | Luau soup countdown duration (seconds) | `60` |
| `jellyDanceCountDownConfig` | Dance of the Moonlight Jellies countdown duration (seconds) | `60` |
| `grangeDisplayCountDownConfig` | Grange Display countdown duration (seconds) | `60` |
| `iceFishingCountDownConfig` | Ice Fishing countdown duration (seconds) | `60` |
| `endofdayTimeOut` | End-of-day timeout (seconds) | `300` |
| `fairTimeOut` | Stardew Valley Fair timeout (seconds) | `1200` |
| `spiritsEveTimeOut` | Spirit's Eve timeout (seconds) | `900` |
| `winterStarTimeOut` | Feast of the Winter Star timeout (seconds) | `900` |
| `eggFestivalTimeOut` | Egg Festival timeout (seconds) | `120` |
| `flowerDanceTimeOut` | Flower Dance timeout (seconds) | `120` |
| `luauTimeOut` | Luau timeout (seconds) | `120` |
| `danceOfJelliesTimeOut` | Dance of the Moonlight Jellies timeout (seconds) | `120` |
| `festivalOfIceTimeOut` | Festival of Ice timeout (seconds) | `120` |
| `warpCoordForFarm` | Farm warp coordinates (`X`, `Y`) | `X: 64, Y: 15` |
| `warpCoordForBed` | Bed warp coordinates (`X`, `Y`) | `X: 0, Y: 0` |


### ⚠️ Notes
- In past versions, misuse, edge cases, or API updates caused the MOD to fail or crash. Please open a detailed issue so we can track and fix bugs.
- If you run into usage questions or details, please read the documentation patiently or ask other players and developers in the community with sufficient respect and details — they are happy to help for free when they can. Reading [How To Ask Questions The Smart Way](http://www.catb.org/~esr/faqs/smart-questions.html) beforehand is always helpful.
- This MOD is a derivative work based on [perkmi/Always-On-Server-for-Multiplayer](https://github.com/perkmi/Always-On-Server-for-Multiplayer/tree/master) and is distributed under MIT plus additional terms. Commercial use requires attributing the original repository.
