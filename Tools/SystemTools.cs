using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace Jarvis.Tools;

/// <summary>Apps, volume, media, power, screenshots, keyboard, files, PowerShell.</summary>
public static class SystemTools
{
    // Friendly names -> command / URI that Windows can launch directly.
    private static readonly Dictionary<string, string> AppAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["chrome"] = "chrome", ["google chrome"] = "chrome", ["google"] = "chrome",
        ["edge"] = "msedge", ["microsoft edge"] = "msedge", ["browser"] = "msedge",
        ["firefox"] = "firefox",
        ["notepad"] = "notepad", ["calculator"] = "calc", ["calc"] = "calc", ["paint"] = "mspaint",
        ["file explorer"] = "explorer", ["explorer"] = "explorer", ["files"] = "explorer", ["my computer"] = "explorer",
        ["cmd"] = "cmd", ["command prompt"] = "cmd", ["powershell"] = "powershell", ["terminal"] = "wt",
        ["task manager"] = "taskmgr", ["control panel"] = "control", ["registry editor"] = "regedit",
        ["settings"] = "ms-settings:", ["windows settings"] = "ms-settings:",
        ["camera"] = "microsoft.windows.camera:", ["store"] = "ms-windows-store:", ["microsoft store"] = "ms-windows-store:",
        ["clock"] = "ms-clock:", ["alarms"] = "ms-clock:", ["photos"] = "ms-photos:",
        ["word"] = "winword", ["excel"] = "excel", ["powerpoint"] = "powerpnt", ["outlook"] = "outlook",
        ["vs code"] = "code", ["vscode"] = "code", ["visual studio code"] = "code", ["visual studio"] = "devenv",
        ["snipping tool"] = "snippingtool", ["character map"] = "charmap", ["magnifier"] = "magnify",
        ["on screen keyboard"] = "osk", ["device manager"] = "devmgmt.msc", ["disk management"] = "diskmgmt.msc",
        ["services"] = "services.msc",
    };

    // Friendly names -> process names, for closing apps.
    private static readonly Dictionary<string, string[]> ProcessAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["chrome"] = ["chrome"], ["google chrome"] = ["chrome"], ["edge"] = ["msedge"], ["microsoft edge"] = ["msedge"],
        ["firefox"] = ["firefox"], ["notepad"] = ["notepad"], ["calculator"] = ["CalculatorApp", "Calculator"],
        ["paint"] = ["mspaint"], ["word"] = ["WINWORD"], ["excel"] = ["EXCEL"], ["powerpoint"] = ["POWERPNT"],
        ["outlook"] = ["OUTLOOK", "olk"], ["vs code"] = ["Code"], ["vscode"] = ["Code"], ["visual studio code"] = ["Code"],
        ["visual studio"] = ["devenv"], ["spotify"] = ["Spotify"], ["teams"] = ["ms-teams", "Teams"],
        ["task manager"] = ["Taskmgr"], ["whatsapp"] = ["WhatsApp"], ["vlc"] = ["vlc"], ["settings"] = ["SystemSettings"],
        ["command prompt"] = ["cmd"], ["terminal"] = ["WindowsTerminal"], ["telegram"] = ["Telegram"], ["zoom"] = ["Zoom"],
    };

    private static readonly HashSet<string> Protected = new(StringComparer.OrdinalIgnoreCase)
    {
        "explorer", "csrss", "winlogon", "wininit", "services", "lsass", "svchost", "smss", "dwm", "System", "Idle",
        "fontdrvhost", "sihost", "ctfmon", "Jarvis", "ollama", "ollama app",
    };

    private static List<(string Name, string Id)>? _startApps;

    public static void Register(ToolRegistry r, ToolContext ctx)
    {
        r.Add(new Tool
        {
            Name = "open_app",
            Description = "Open/launch any installed application, e.g. chrome, notepad, calculator, vs code, spotify, whatsapp, settings, word, excel, task manager.",
            Parameters = Schema.Of(("name", "string", "Application name", true)),
            Run = a => OpenApp(a.Str("name")),
        });

        r.Add(new Tool
        {
            Name = "close_app",
            Description = "Close a running application by name.",
            Parameters = Schema.Of(("name", "string", "Application name", true),
                                   ("force", "boolean", "Force-kill it (unsaved work is lost). Only if the user asks to force close.", false)),
            Confirm = a => a.Bool("force") ? $"Force closing {a.Str("name")} will lose unsaved work. Shall I proceed?" : null,
            Run = a => Task.FromResult(CloseApp(a.Str("name"), a.Bool("force"))),
        });

        r.Add(new Tool
        {
            Name = "list_open_apps",
            Description = "List the application windows that are currently open.",
            Run = _ => Task.FromResult(ListOpenApps()),
        });

        r.Add(new Tool
        {
            Name = "volume",
            Description = "Change the system volume.",
            Parameters = Schema.Of(("action", "string", "One of: up, down, mute (toggles mute), set", true),
                                   ("percent", "integer", "For up/down: amount to change (default 10). For set: target level 0-100.", false)),
            Run = a => Task.FromResult(Volume(a.Str("action").ToLowerInvariant(), a.Int("percent", -1))),
        });

        r.Add(new Tool
        {
            Name = "media_control",
            Description = "Control music/video playback in any player (Spotify, YouTube in browser, etc.).",
            Parameters = Schema.Of(("action", "string", "One of: play_pause, next, previous, stop", true)),
            Run = a => Task.FromResult(Media(a.Str("action").ToLowerInvariant())),
        });

        r.Add(new Tool
        {
            Name = "set_brightness",
            Description = "Set screen brightness (works on laptops / built-in displays).",
            Parameters = Schema.Of(("percent", "integer", "Brightness 0-100", true)),
            Run = async a =>
            {
                var p = Math.Clamp(a.Int("percent", 50), 0, 100);
                var res = await Shell.PowerShellAsync($"(Get-CimInstance -Namespace root/WMI -ClassName WmiMonitorBrightnessMethods -ErrorAction Stop | Invoke-CimMethod -MethodName WmiSetBrightness -Arguments @{{Timeout=1;Brightness={p}}}) | Out-Null; 'ok'");
                return res.StartsWith("ok") ? $"Brightness set to {p}%." : "Error: this display does not support software brightness control (external monitors usually don't).";
            },
        });

        r.Add(new Tool
        {
            Name = "power",
            Description = "Lock, sleep, shut down, restart or sign out of the PC, or cancel a pending shutdown.",
            Parameters = Schema.Of(("action", "string", "One of: lock, sleep, shutdown, restart, sign_out, cancel_shutdown", true)),
            Confirm = a => a.Str("action").ToLowerInvariant() switch
            {
                "shutdown" => "Shut down the computer?",
                "restart" => "Restart the computer?",
                "sign_out" => "Sign out of Windows?",
                "sleep" => "Put the computer to sleep?",
                _ => null,
            },
            Run = a => Task.FromResult(Power(a.Str("action").ToLowerInvariant())),
        });

        r.Add(new Tool
        {
            Name = "system_info",
            Description = "Get PC status: battery, CPU load, memory, disk space, uptime.",
            Run = _ => SystemInfo(),
        });

        r.Add(new Tool
        {
            Name = "take_screenshot",
            Description = "Take a screenshot of the whole screen and save it to Pictures\\Jarvis.",
            Run = _ => Task.FromResult(Screenshot()),
        });

        r.Add(new Tool
        {
            Name = "type_text",
            Description = "Type text into the currently focused window. ONLY use when the user explicitly says 'type ...' or 'write ...'. Never use it to reply to the user.",
            Parameters = Schema.Of(("text", "string", "Text to type", true)),
            RequireUserWords = ["type", "write", "dictate"],
            Run = async a =>
            {
                await Task.Delay(500);
                Native.TypeText(a.Str("text"));
                return "Typed the text.";
            },
        });

        r.Add(new Tool
        {
            Name = "press_keys",
            Description = "Press a keyboard shortcut in the focused window, e.g. 'ctrl+c', 'ctrl+s', 'alt+tab', 'alt+f4', 'win+d' (show desktop), 'enter', 'f5'.",
            Parameters = Schema.Of(("keys", "string", "Key combination joined with +", true)),
            RequireUserWords = ["press", "key", "shortcut", "ctrl", "control", "alt", "tab", "enter", "escape", "desktop", "copy", "paste", "undo", "save", "refresh", "switch window"],
            Run = async a =>
            {
                await Task.Delay(300);
                Native.PressCombo(a.Str("keys"));
                return $"Pressed {a.Str("keys")}.";
            },
        });

        r.Add(new Tool
        {
            Name = "open_folder",
            Description = "Open a folder in File Explorer: desktop, documents, downloads, pictures, music, videos, this pc, recycle bin, a drive like 'D', or a full path.",
            Parameters = Schema.Of(("name", "string", "Folder name or full path", true)),
            Run = a => Task.FromResult(OpenFolder(a.Str("name"))),
        });

        r.Add(new Tool
        {
            Name = "find_files",
            Description = "Search for files by name in the user's Desktop, Documents, Downloads, Pictures, Music and Videos folders.",
            Parameters = Schema.Of(("name", "string", "Part of the file name to search for", true)),
            Run = a => FindFiles(a.Str("name")),
        });

        r.Add(new Tool
        {
            Name = "open_file",
            Description = "Open a file with its default program, using the full path (e.g. from find_files).",
            Parameters = Schema.Of(("path", "string", "Full file path", true)),
            Run = a =>
            {
                var path = a.Str("path");
                if (!File.Exists(path) && !Directory.Exists(path)) return Task.FromResult($"Error: '{path}' does not exist.");
                Shell.Open(path);
                return Task.FromResult($"Opened {Path.GetFileName(path)}.");
            },
        });

        r.Add(new Tool
        {
            Name = "run_powershell",
            Description = "Run a PowerShell command on the PC and return its output. Use this for anything without a dedicated tool: Wi-Fi, Bluetooth, IP address, installed programs, creating/moving/deleting files, Windows settings, processes, network info, etc.",
            Parameters = Schema.Of(("command", "string", "The PowerShell command to run", true)),
            Confirm = a => ctx.Config.ConfirmPowerShell ? $"I need to run a PowerShell command, {ctx.Config.UserTitle}. It is shown on screen. Shall I run it?" : null,
            Run = a => Shell.PowerShellAsync(a.Str("command")),
        });
    }

    // ---------------- implementations ----------------

    private static async Task<string> OpenApp(string name)
    {
        name = name.Trim();
        if (name.Length == 0) return "Error: no app name given.";
        var key = name.ToLowerInvariant();

        var apps = await GetStartApps();
        var exact = apps.FirstOrDefault(x => x.Name.Equals(key, StringComparison.OrdinalIgnoreCase));
        if (exact.Id is not null && Shell.TryOpen("explorer.exe", $"shell:AppsFolder\\{exact.Id}"))
            return $"Opened {exact.Name}.";

        if (AppAliases.TryGetValue(key, out var alias) && Shell.TryOpen(alias))
            return $"Opened {name}.";

        var best = apps
            .Select(x => (App: x, Score: Score(x.Name.ToLowerInvariant(), key)))
            .Where(x => x.Score > 0)
            .OrderByDescending(x => x.Score)
            .FirstOrDefault();
        if (best.App.Id is not null && Shell.TryOpen("explorer.exe", $"shell:AppsFolder\\{best.App.Id}"))
            return $"Opened {best.App.Name}.";

        if (Shell.TryOpen(key)) return $"Opened {name}.";
        return $"Error: I couldn't find an app called '{name}' on this PC.";

        static int Score(string app, string query)
        {
            if (app.Contains("uninstall") || app.Contains("readme") || app.Contains("help")) return 0;
            if (app.StartsWith(query)) return 80;
            if (Regex.IsMatch(app, $@"\b{Regex.Escape(query)}\b")) return 60;
            var words = query.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            return words.All(app.Contains) ? 40 : 0;
        }
    }

    /// <summary>Every app in the Start menu (desktop + Store apps), via Get-StartApps.</summary>
    private static async Task<List<(string Name, string Id)>> GetStartApps()
    {
        if (_startApps is not null) return _startApps;
        var list = new List<(string, string)>();
        try
        {
            var json = await Shell.PowerShellAsync("Get-StartApps | Select-Object Name, AppID | ConvertTo-Json -Compress", 20);
            var node = JsonNode.Parse(json);
            var items = node is JsonArray arr ? arr.ToList() : [node];
            foreach (var item in items)
            {
                var n = item?["Name"]?.GetValue<string>();
                var id = item?["AppID"]?.GetValue<string>();
                if (!string.IsNullOrWhiteSpace(n) && !string.IsNullOrWhiteSpace(id)) list.Add((n, id));
            }
        }
        catch { /* fall back to aliases */ }
        return _startApps = list;
    }

    private static string CloseApp(string name, bool force)
    {
        var key = name.Trim().ToLowerInvariant();
        var processNames = ProcessAliases.TryGetValue(key, out var aliases) ? aliases : [key.Replace(" ", "")];
        var procs = processNames.SelectMany(Process.GetProcessesByName).ToList();

        if (procs.Count == 0)
            procs = Process.GetProcesses().Where(p =>
            {
                try { return p.MainWindowHandle != IntPtr.Zero && p.MainWindowTitle.Contains(name, StringComparison.OrdinalIgnoreCase); }
                catch { return false; }
            }).ToList();

        procs = procs.Where(p => !Protected.Contains(p.ProcessName) && p.Id != Environment.ProcessId).ToList();
        if (procs.Count == 0) return $"No running app matched '{name}'.";

        int closed = 0;
        foreach (var p in procs)
        {
            try
            {
                if (force) { p.Kill(entireProcessTree: true); closed++; }
                else if (p.MainWindowHandle != IntPtr.Zero && p.CloseMainWindow()) closed++;
            }
            catch { /* already gone / access denied */ }
        }

        if (closed == 0)
            return $"{name} is running but has no window I can close politely. Ask me to force close it if you want.";
        return force ? $"Force closed {name}." : $"Closed {name}.";
    }

    private static string ListOpenApps()
    {
        var windows = Process.GetProcesses()
            .Where(p => { try { return p.MainWindowHandle != IntPtr.Zero && p.MainWindowTitle.Length > 0; } catch { return false; } })
            .Select(p => $"{p.ProcessName}: {p.MainWindowTitle}")
            .Distinct()
            .Take(25)
            .ToList();
        return windows.Count == 0 ? "No app windows are open." : string.Join("\n", windows);
    }

    private static string Volume(string action, int percent)
    {
        switch (action)
        {
            case "mute":
            case "unmute":
                Native.Tap(Native.VK_VOLUME_MUTE);
                return "Toggled mute.";
            case "up":
            case "down":
                var steps = Math.Clamp((percent <= 0 ? 10 : percent) / 2, 1, 50); // each key press = 2%
                for (int i = 0; i < steps; i++) Native.Tap(action == "up" ? Native.VK_VOLUME_UP : Native.VK_VOLUME_DOWN);
                return $"Volume {action} by about {steps * 2}%.";
            case "set":
                if (percent < 0) return "Error: give a volume level 0-100.";
                for (int i = 0; i < 50; i++) Native.Tap(Native.VK_VOLUME_DOWN);
                for (int i = 0; i < Math.Clamp(percent, 0, 100) / 2; i++) Native.Tap(Native.VK_VOLUME_UP);
                return $"Volume set to {Math.Clamp(percent, 0, 100) / 2 * 2}%.";
            default:
                return "Error: action must be up, down, mute or set.";
        }
    }

    private static string Media(string action)
    {
        byte? key = action switch
        {
            "play_pause" or "play" or "pause" or "resume" => Native.VK_MEDIA_PLAY_PAUSE,
            "next" or "skip" => Native.VK_MEDIA_NEXT,
            "previous" or "prev" or "back" => Native.VK_MEDIA_PREV,
            "stop" => Native.VK_MEDIA_STOP,
            _ => null,
        };
        if (key is null) return "Error: action must be play_pause, next, previous or stop.";
        Native.Tap(key.Value);
        return $"Media: {action} sent.";
    }

    private static string Power(string action)
    {
        switch (action)
        {
            case "lock":
                Native.LockWorkStation();
                return "PC locked.";
            case "sleep":
                _ = Task.Run(async () => { await Task.Delay(2000); Native.SetSuspendState(false, false, false); });
                return "Going to sleep in 2 seconds.";
            case "shutdown":
                Process.Start("shutdown", "/s /t 10")?.Dispose();
                return "Shutting down in 10 seconds. Say cancel shutdown to stop it.";
            case "restart":
                Process.Start("shutdown", "/r /t 10")?.Dispose();
                return "Restarting in 10 seconds. Say cancel shutdown to stop it.";
            case "sign_out":
            case "logoff":
                Process.Start("shutdown", "/l")?.Dispose();
                return "Signing out.";
            case "cancel_shutdown":
                Process.Start("shutdown", "/a")?.Dispose();
                return "Shutdown cancelled.";
            default:
                return "Error: unknown power action.";
        }
    }

    private static async Task<string> SystemInfo()
    {
        var sb = new StringBuilder();

        var power = SystemInformation.PowerStatus;
        if (power.BatteryChargeStatus.HasFlag(BatteryChargeStatus.NoSystemBattery))
            sb.AppendLine("Battery: none (desktop PC, on mains power)");
        else
            sb.AppendLine($"Battery: {power.BatteryLifePercent * 100:0}%, {(power.PowerLineStatus == PowerLineStatus.Online ? "plugged in" : "on battery")}");

        var cpu = (await Shell.PowerShellAsync("(Get-CimInstance Win32_Processor | Measure-Object -Property LoadPercentage -Average).Average", 15)).Trim();
        sb.AppendLine($"CPU: {Environment.ProcessorCount} logical cores, current load {cpu}%");

        var mem = new Native.MEMORYSTATUSEX { dwLength = (uint)System.Runtime.InteropServices.Marshal.SizeOf<Native.MEMORYSTATUSEX>() };
        if (Native.GlobalMemoryStatusEx(ref mem))
            sb.AppendLine($"Memory: {(mem.ullTotalPhys - mem.ullAvailPhys) / 1e9:0.0} GB used of {mem.ullTotalPhys / 1e9:0.0} GB ({mem.dwMemoryLoad}%)");

        foreach (var d in DriveInfo.GetDrives().Where(d => d.IsReady && d.DriveType == DriveType.Fixed))
            sb.AppendLine($"Drive {d.Name.TrimEnd('\\')} {d.AvailableFreeSpace / 1e9:0} GB free of {d.TotalSize / 1e9:0} GB");

        var up = TimeSpan.FromMilliseconds(Environment.TickCount64);
        sb.AppendLine($"Uptime: {(int)up.TotalDays} days {up.Hours} hours {up.Minutes} minutes");
        sb.AppendLine($"Computer: {Environment.MachineName}, user {Environment.UserName}");
        return sb.ToString();
    }

    private static string Screenshot()
    {
        var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Jarvis");
        Directory.CreateDirectory(dir);
        var file = Path.Combine(dir, $"screenshot_{DateTime.Now:yyyyMMdd_HHmmss}.png");

        var bounds = SystemInformation.VirtualScreen;
        using var bmp = new Bitmap(bounds.Width, bounds.Height);
        using (var g = Graphics.FromImage(bmp))
            g.CopyFromScreen(bounds.Left, bounds.Top, 0, 0, bmp.Size);
        bmp.Save(file, ImageFormat.Png);
        return $"Screenshot saved to {file}";
    }

    private static string OpenFolder(string name)
    {
        var key = name.Trim().ToLowerInvariant();
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string? target = key switch
        {
            "desktop" => Environment.GetFolderPath(Environment.SpecialFolder.Desktop),
            "documents" or "my documents" => Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            "downloads" => Path.Combine(profile, "Downloads"),
            "pictures" or "photos" => Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
            "music" => Environment.GetFolderPath(Environment.SpecialFolder.MyMusic),
            "videos" => Environment.GetFolderPath(Environment.SpecialFolder.MyVideos),
            "home" or "user" or "profile" => profile,
            "this pc" or "my computer" or "computer" => "shell:MyComputerFolder",
            "recycle bin" or "trash" => "shell:RecycleBinFolder",
            "appdata" => Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "temp" => Path.GetTempPath(),
            "jarvis" => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Jarvis"),
            _ => null,
        };

        if (target is null)
        {
            var drive = Regex.Match(key, @"^([a-z])\s*(:|drive)?\\?$");
            if (drive.Success) target = drive.Groups[1].Value.ToUpperInvariant() + ":\\";
            else if (Directory.Exists(name)) target = name;
            else return $"Error: I don't know a folder called '{name}'.";
        }

        Shell.Open("explorer.exe", $"\"{target}\"");
        return $"Opened {name}.";
    }

    private static Task<string> FindFiles(string name)
    {
        return Task.Run(() =>
        {
            var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            string[] roots =
            [
                Environment.GetFolderPath(Environment.SpecialFolder.Desktop),
                Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                Path.Combine(profile, "Downloads"),
                Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
                Environment.GetFolderPath(Environment.SpecialFolder.MyMusic),
                Environment.GetFolderPath(Environment.SpecialFolder.MyVideos),
            ];
            var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, MaxRecursionDepth = 6 };
            var deadline = DateTime.UtcNow.AddSeconds(8);
            var found = new List<string>();

            foreach (var root in roots.Where(Directory.Exists).Distinct())
            {
                foreach (var file in Directory.EnumerateFiles(root, $"*{name}*", options))
                {
                    found.Add(file);
                    if (found.Count >= 10 || DateTime.UtcNow > deadline) break;
                }
                if (found.Count >= 10 || DateTime.UtcNow > deadline) break;
            }
            return found.Count == 0 ? $"No files matching '{name}' found." : "Found:\n" + string.Join("\n", found);
        });
    }
}
