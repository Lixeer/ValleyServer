## CommandWebUI

**English** | [简体中文](README_zh.md)

### Overview
Redirects console output over `WebsocketIO` so you can use the `SMAPI` console directly in a web browser, or connect a WebSocket reverse proxy / external application to consume the console stream.

### Configuration
```cs
namespace CommandWebUI
{
    public class ModConfig
    {
        public int Port = 29103;
        public string AccessToken = "set_your_own_token_please";
        public string IndexPage = "index-sv2.html";
        public string LoginPage = "login.html";
    }
}
```

| Option | Description | Default |
|---|---|---|
| `Port` | Listening port for the Web UI server | `29103` |
| `AccessToken` | Access token used for Web UI login authentication | `set_your_own_token_please` |
| `IndexPage` | Filename of the Web UI main page | `index-sv2.html` |
| `LoginPage` | Filename of the Web UI login page | `login.html` |

> Both `IndexPage` and `LoginPage` can be customized by editing or replacing the HTML files.

> **Security Warning**: Basic login authentication is provided via `AccessToken`, but this check only protects the browser login page and does **not** secure the raw `WebsocketIO` endpoint itself. Anyone who obtains the `AccessToken` or reaches the `WebsocketIO` endpoint directly gains full console control. Because this MOD uses `System.Net.HttpListener`, it must be run as Administrator on Windows, and because `SMAPI` can execute C# code, this MOD introduces remote code execution / security risks — use with caution.
