# xsoverlay-plugin-loader

A native C# / .NET 10 plugin loader and bootstrap framework for [XSOverlay](https://store.steampowered.com/app/1173510/XSOverlay/).

`xsoverlay-plugin-loader` provides a modular foundation for building and running C# plugins in XSOverlay with built-in logging, configuration management, assembly resolution, and embedded Harmony patching support.

---

## 🚀 Features

- **Native C# Bootstrap**: Replaces `XSOverlay.App.dll` at runtime and safely chain-loads the original `XSOverlay.App.Original.dll`.
- **Automatic Plugin Discovery**: Scans and loads all plugin `.dll` files inside the `./plugins` directory recursively.
- **Embedded Harmony Support**: Embeds and resolves `0Harmony.dll` out-of-the-box so plugins can apply runtime patches without extra assembly dependencies.
- **Two-Phase Lifecycle (`Awake` & `Start`)**: Invokes `Awake()` on all plugins during assembly loading, followed by `Start()` on all plugins after all assemblies are loaded.
- **PluginManager**: Centralized plugin instance registry for discovering and interacting with loaded plugins by GUID or Type.
- **Attribute-Driven Metadata**: Plugins declare GUID, Name, and Version using the `[XSOverlayPlugin]` attribute.
- **Unified PluginContext**: Centralized metadata tracking across the loader, logging, and configuration services.
- **Logger API**: Thread-safe file logging (`./plugins/logs/{guid}.log`), formatted console output, log levels (`Info`, `Warning`, `Debug`, `Error`), and debug console function key hooks (`[F1]-[F12]`).
- **ConfigFile API**: Type-safe configuration binding (`ConfigEntry<T>`), comment generation, automatic disk persistence, and file-watching with live reloading.

---

## 🛠️ Writing a Plugin

To create a plugin for XSOverlay, reference `xsoverlay-plugin-loader.dll` and `0Harmony.dll` in your C# project.

### Lifecycle Overview

Plugins follow a two-phase lifecycle:
1. **`Awake()`**: Called when the plugin DLL is first loaded. Use `Awake()` to set up singleton instances (`Instance = this;`), register configs, and apply Harmony patches.
2. **`Start()`**: Called after **all** plugin DLLs have completed `Awake()`. Use `Start()` for cross-plugin communication or querying `PluginManager`.

### Example Plugin

```csharp
using System;
using HarmonyLib;
using xsoverlay_plugin_loader;

namespace MyXSOverlayPlugin
{
    public static class MyPluginInfo
    {
        public const string GUID = "my_xsoverlay_plugin";
        public const string NAME = "My XSOverlay Plugin";
        public const string VERSION = "1.0.0";
    }

    public class XConfig
    {
        public static ConfigFile Config { get; private set; }

        public static ConfigEntry<bool> EnableFeature;
        public static ConfigEntry<string> SelectedFontName;

        public static void Init()
        {
            Config = new ConfigFile() { SaveOnConfigSet = false };

            EnableFeature = Config.Bind("General", "EnableFeature", true, "Enable or disable feature");
            SelectedFontName = Config.Bind("General", "SelectedFontName", "Consolas", "Target font family name");

            Config.WriteToDisk();
            Config.SaveOnConfigSet = true;
            Config.StartWatching();
            Logger.Info($"Loaded config from {Config.ConfigFilePath}");
        }
    }

    [XSOverlayPlugin(MyPluginInfo.GUID, MyPluginInfo.NAME, MyPluginInfo.VERSION)]
    public class Plugin
    {
        private static readonly Harmony harmony = new(MyPluginInfo.GUID);
        public static Plugin Instance { get; private set; }

        // Phase 1: Set up singleton, configuration, logging & Harmony patches
        public void Awake()
        {
            Instance = this;
            Logger.Info("Plugin Awake started!");

            // Initialize XConfig (automatically binds to ./plugins/configs/{guid}.cfg)
            XConfig.Init();

            // Handle console function keys (F1-F12)
            Logger.OnFunctionKeyPressed = key =>
            {
                if (key == ConsoleKey.F5)
                {
                    Logger.Info("F5 pressed -> custom action");
                }
            };

            // Apply Harmony patches
            harmony.PatchAll();

            Logger.Info("Plugin Awake completed!");
        }

        // Phase 2: Guaranteed that ALL plugins completed Awake()
        public void Start()
        {
            Logger.Info("Plugin Start called — safe for cross-plugin communications!");

            // Example: Query another plugin and read from its XConfig class
            if (PluginManager.TryGetPlugin("my_xsoverlay_plugin", out object otherPlugin) && otherPlugin != null)
            {
                // Read ConfigEntry values directly in 1 line (no manual reflection or casts needed!)
                Type xConfigType = otherPlugin.GetType().Assembly.GetType("MyXSOverlayPlugin.XConfig");
                string font = PluginManager.GetProperty<string>(xConfigType, "SelectedFontName", "Consolas");
                bool isEnabled = PluginManager.GetProperty<bool>(xConfigType, "EnableFeature", true);
                Logger.Info($"Retrieved from XConfig -> Font: {font}, Enabled: {isEnabled}");

                // Retrieves the static 'Instance' property
                object instance = PluginManager.GetProperty<object>(otherPlugin, "Instance");

                // Example: Read static members/constants from another plugin's Info class
                Type pluginInfoType = otherPlugin.GetType().Assembly.GetType("MyXSOverlayPlugin.MyPluginInfo");
                string pluginGuid = PluginManager.GetProperty<string>(pluginInfoType, "PLUGIN_GUID", "plugin");
                Logger.Info(pluginGuid);
            }
        }
    }
}
```

---

## 📁 Directory Structure

When installed into XSOverlay (`Steam\steamapps\common\XSOverlay\Modules\ApplicationCore`), the plugin loader operates using the following folder layout:

```text
XSOverlay\Modules\ApplicationCore\
├── XSOverlay.App.dll              # xsoverlay-plugin-loader binary (replaces original)
├── XSOverlay.App.Original.dll     # Original XSOverlay application binary
└── plugins\
    ├── MyPlugin.dll               # Plugin assemblies
    ├── configs\
    │   └── my_xsoverlay_plugin.cfg# Auto-generated configuration files
    └── logs\
        ├── xsoverlay_plugin_loader.log # Loader execution log
        └── my_xsoverlay_plugin.log    # Plugin log files
```

---

## 📦 Installation

### Automatic Installation

1. Build or download the loader release package.
2. Extract the contents to any folder.
3. Run `auto-patch.bat` (or `auto-patch.ps1`). The script will automatically locate your Steam installation of XSOverlay, backup `XSOverlay.App.dll` to `XSOverlay.App.Original.dll`, and deploy the loader.

### Manual Installation

1. Navigate to your XSOverlay installation folder: `Steam\steamapps\common\XSOverlay\Modules\ApplicationCore`
2. Ensure XSOverlay is closed before proceeding.
3. Rename the original `XSOverlay.App.dll` to `XSOverlay.App.Original.dll` (**do not delete it**).
4. Copy `xsoverlay-plugin-loader.dll` into the folder and rename it to `XSOverlay.App.dll`.
5. Create a `plugins` directory inside `ApplicationCore`.
6. Drop your plugin `.dll` files into the `plugins` folder.
7. Copy untrimmed .NET 10 runtime DLLs: `%ProgramFiles%\dotnet\shared\Microsoft.NETCore.App\10.0.*` on your system, copy all `*.dll` files from the latest `10.0.x` folder into `XSOverlay\Modules\ApplicationCore`.

---

## 🔨 Building From Source

### Prerequisites

- [.NET 10.0 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) or later
- Visual Studio 2026 / Visual Studio Code / Rider

### Build Command

```bash
dotnet build xsoverlay-plugin-loader.csproj -c Release
```

---

## Credits
- **[XSOverlay](https://store.steampowered.com/app/1173510/XSOverlay/):** The original application by Xiexe.
- **[Harmony](https://github.com/pardeike/harmony):** A library for patching, replacing and decorating .NET and Mono methods during runtime.
