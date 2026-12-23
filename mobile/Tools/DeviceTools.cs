using System.Text;
using Android.Content;
using Android.Hardware.Camera2;
using Android.Media;
using Android.Views;

namespace JarvisMobile.Tools;

/// <summary>Flashlight, volume, ringer, media, phone status, clipboard, share, notes, memory.</summary>
public static class DeviceTools
{
    private static readonly string NotesFile = Path.Combine(FileSystem.AppDataDirectory, "notes.txt");

    private static AudioManager Audio => (AudioManager)Droid.Ctx.GetSystemService(Context.AudioService)!;

    public static void Register(ToolRegistry r, ToolContext ctx)
    {
        r.Add(new Tool
        {
            Name = "flashlight",
            Description = "Turn the phone's flashlight / torch on or off.",
            Parameters = [("on", "boolean", "true = on, false = off", true)],
            Run = a => Task.FromResult(Torch(a.Bool("on", true))),
        });

        r.Add(new Tool
        {
            Name = "volume",
            Description = "Change the phone volume.",
            Parameters = [("action", "string", "up, down, mute, unmute, or set", true),
                          ("percent", "integer", "For set: level 0-100", false),
                          ("stream", "string", "media (default), ring, alarm, or call", false)],
            Run = a => Task.FromResult(Volume(a.Str("action").ToLowerInvariant(), a.Int("percent", -1), a.Str("stream", "media").ToLowerInvariant())),
        });

        r.Add(new Tool
        {
            Name = "ringer_mode",
            Description = "Switch the phone between normal (ring), vibrate and silent.",
            Parameters = [("mode", "string", "normal, vibrate, or silent", true)],
            Run = a => Task.FromResult(Ringer(a.Str("mode").ToLowerInvariant())),
        });

        r.Add(new Tool
        {
            Name = "media_control",
            Description = "Control music/video playing in any app: play_pause, next, previous, stop.",
            Parameters = [("action", "string", "play_pause, next, previous or stop", true)],
            Run = a =>
            {
                var key = a.Str("action").ToLowerInvariant() switch
                {
                    "next" or "skip" => Keycode.MediaNext,
                    "previous" or "prev" or "back" => Keycode.MediaPrevious,
                    "stop" => Keycode.MediaStop,
                    _ => Keycode.MediaPlayPause,
                };
                Audio.DispatchMediaKeyEvent(new KeyEvent(KeyEventActions.Down, key));
                Audio.DispatchMediaKeyEvent(new KeyEvent(KeyEventActions.Up, key));
                return Task.FromResult($"Sent {a.Str("action")} to the media player.");
            },
        });

        r.Add(new Tool
        {
            Name = "phone_status",
            Description = "Get battery level, charging state, storage space, network and phone model.",
            Run = _ => Task.FromResult(Status()),
        });

        r.Add(new Tool
        {
            Name = "copy_to_clipboard",
            Description = "Copy text to the clipboard.",
            Parameters = [("text", "string", "Text to copy", true)],
            Run = async a => { await Clipboard.Default.SetTextAsync(a.Str("text")); return "Copied."; },
        });

        r.Add(new Tool
        {
            Name = "share_text",
            Description = "Open the share sheet to share some text with any app.",
            Parameters = [("text", "string", "Text to share", true)],
            Run = async a => { await Share.Default.RequestAsync(new ShareTextRequest(a.Str("text"), "Share")); return "Share sheet opened."; },
        });

        r.Add(new Tool
        {
            Name = "take_note",
            Description = "Save a note (shopping list, idea, anything).",
            Parameters = [("text", "string", "Note text", true)],
            Run = async a =>
            {
                await File.AppendAllTextAsync(NotesFile, $"[{DateTime.Now:dd MMM HH:mm}] {a.Str("text")}\n");
                return "Note saved.";
            },
        });

        r.Add(new Tool
        {
            Name = "read_notes",
            Description = "Read the user's latest saved notes.",
            Run = async _ => File.Exists(NotesFile) ? string.Join("\n", (await File.ReadAllLinesAsync(NotesFile)).TakeLast(10)) : "No notes yet.",
        });

        r.Add(new Tool
        {
            Name = "clear_notes",
            Description = "Delete all saved notes.",
            Run = async _ =>
            {
                if (!await ctx.Confirm("Delete all notes?")) return "Cancelled.";
                if (File.Exists(NotesFile)) File.Delete(NotesFile);
                return "All notes deleted.";
            },
        });

        r.Add(new Tool
        {
            Name = "remember",
            Description = "Permanently remember a fact about the user (name, birthday, preferences, family...).",
            Parameters = [("fact", "string", "The fact, e.g. 'User's mother is called Lakshmi'", true)],
            Run = a => { ctx.Memory.Add(a.Str("fact")); return Task.FromResult("Remembered."); },
        });

        r.Add(new Tool
        {
            Name = "forget",
            Description = "Forget remembered facts containing a keyword.",
            Parameters = [("keyword", "string", "Keyword", true)],
            Run = a => Task.FromResult($"Forgot {ctx.Memory.Remove(a.Str("keyword"))} fact(s)."),
        });
    }

    private static string Torch(bool on)
    {
        var cm = (CameraManager)Droid.Ctx.GetSystemService(Context.CameraService)!;
        var id = cm.GetCameraIdList().FirstOrDefault(i =>
            cm.GetCameraCharacteristics(i).Get(CameraCharacteristics.FlashInfoAvailable!) is Java.Lang.Boolean b && b.BooleanValue());
        if (id is null) return "Error: this phone has no flashlight.";
        cm.SetTorchMode(id, on);
        return on ? "Flashlight on." : "Flashlight off.";
    }

    private static string Volume(string action, int percent, string streamName)
    {
        var stream = streamName switch
        {
            "ring" or "ringtone" => Android.Media.Stream.Ring,
            "alarm" => Android.Media.Stream.Alarm,
            "call" => Android.Media.Stream.VoiceCall,
            _ => Android.Media.Stream.Music,
        };
        var audio = Audio;
        var max = audio.GetStreamMaxVolume(stream);
        switch (action)
        {
            case "up": audio.AdjustStreamVolume(stream, Adjust.Raise, VolumeNotificationFlags.ShowUi); break;
            case "down": audio.AdjustStreamVolume(stream, Adjust.Lower, VolumeNotificationFlags.ShowUi); break;
            case "mute": audio.AdjustStreamVolume(stream, Adjust.Mute, VolumeNotificationFlags.ShowUi); return "Muted.";
            case "unmute": audio.AdjustStreamVolume(stream, Adjust.Unmute, VolumeNotificationFlags.ShowUi); break;
            case "set":
                if (percent < 0) return "Error: give a level 0-100.";
                audio.SetStreamVolume(stream, (int)Math.Round(Math.Clamp(percent, 0, 100) / 100.0 * max), VolumeNotificationFlags.ShowUi);
                break;
            default: return "Error: action must be up, down, mute, unmute or set.";
        }
        var now = (int)Math.Round(audio.GetStreamVolume(stream) * 100.0 / Math.Max(1, max));
        return $"{streamName} volume is now {now}%.";
    }

    private static string Ringer(string mode)
    {
        try
        {
            Audio.RingerMode = mode switch
            {
                "silent" => RingerMode.Silent,
                "vibrate" => RingerMode.Vibrate,
                _ => RingerMode.Normal,
            };
            return $"Phone is now on {mode}.";
        }
        catch (Java.Lang.SecurityException)
        {
            // Silent needs Do-Not-Disturb access on Android 7+.
            Droid.TryStart(new Intent("android.settings.NOTIFICATION_POLICY_ACCESS_SETTINGS"));
            return "Error: Android needs Do-Not-Disturb access for Jarvis to do that. I opened the settings screen - the user should allow Jarvis there and try again.";
        }
    }

    private static string Status()
    {
        var sb = new StringBuilder();
        var battery = Battery.Default;
        sb.AppendLine($"Battery: {battery.ChargeLevel * 100:0}% ({battery.State}, power source {battery.PowerSource})");

        var stat = new Android.OS.StatFs(Android.OS.Environment.DataDirectory!.AbsolutePath);
        sb.AppendLine($"Storage: {stat.AvailableBytes / 1e9:0.0} GB free of {stat.TotalBytes / 1e9:0} GB");

        var net = Connectivity.Current;
        sb.AppendLine($"Network: {net.NetworkAccess} via {string.Join(", ", net.ConnectionProfiles)}");
        sb.AppendLine($"Phone: {DeviceInfo.Current.Manufacturer} {DeviceInfo.Current.Model}, Android {DeviceInfo.Current.VersionString}");
        return sb.ToString();
    }
}
