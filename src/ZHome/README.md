# ZHome

Two small frosted-glass widgets for Windows 11, in the style of [ZMonitor](../ZMonitor). They run without admin.

| Widget | What it does |
|---|---|
| **Local LLM** | Turns a local model on or off, and swaps between the models in your list. Shows the state and the graphics memory in use. Only one model from the list runs at a time. |
| **Services** | One line per service with a green or red dot. Click a line to open the service, click the header to fold the list. |

Switch them on from Z Launcher's **Widgets** tab, or run `ZHome.exe`. Drag to move. Right-click for *Always on top*, *Lock position*, *Edit the list* and *Hide*.
With both widgets off, the app ends. A model that is on keeps running when the widget is closed.

## Your lists

Both lists start empty. They live in `%APPDATA%\ZHome\settings.json`, so addresses never end up in this repo. Saving the file updates the widgets at once.

```json
{
  "OffNote": "The bot uses the cloud",
  "Models": [
    { "Name": "Big model", "Kind": "Strata", "Profile": "%USERPROFILE%\\models\\big.json", "Note": "Shared on the network" },
    { "Name": "Qwen3 14B", "Kind": "Ollama", "Model": "qwen3:14b", "Note": "This PC only" }
  ],
  "Services": [
    { "Name": "My site", "Type": "Http", "Target": "https://example.com" },
    { "Name": "Server", "Type": "Tcp", "Target": "server.example:22", "Url": "https://server.example" },
    { "Name": "Bot", "Type": "Ssh", "Target": "me@server.example", "Command": "systemctl --user is-active -q bot && echo online" }
  ]
}
```

`Note` is shown while that model is on, `OffNote` while none is.

**Models**

| Kind | On | Off |
|---|---|---|
| `Strata` | starts `strata serve` with the run config in `Profile` (hidden, with `--offline`) and waits until it answers | ends the process that listens on the config's port |
| `Ollama` | loads the model and keeps it loaded, and starts Ollama if needed | unloads it |

A Strata server that was started as administrator can't be stopped from here; close its window instead.

**Services**

| Type | Up means | Checked every |
|---|---|---|
| `Http` | any answer below 500 | 30 s |
| `Tcp` | the port accepts a connection | 30 s |
| `Ssh` | the command ends with exit code 0; its first output line is shown. Needs a key that works without a password. | 60 s |

To show CPU and RAM next to a service, add where to read them. It uses SSH with a key, one read-only command per machine every 20 s:

```json
{ "Name": "My site", "Target": "https://example.com", "UsageHost": "me@server.example", "UsageOf": "docker:my-site" }
```

`UsageOf` is `docker:text` (all containers whose name contains the text; the SSH user must be allowed to run `docker stats`) or `user:name` (all processes of that user).
CPU is the share of the whole machine.

After one missed answer it asks again 5 seconds later, and only then turns red.

Errors go to `%APPDATA%\ZHome\log.txt`. For tests, `ZHome.exe --settings <folder>` uses another settings folder.
