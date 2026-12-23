using System.Globalization;
using System.Text.RegularExpressions;
using Android.Content;
using Android.Content.PM;
using Android.Provider;
using Android.Telephony;
using JarvisMobile.Core;
using AUri = Android.Net.Uri;

namespace JarvisMobile.Tools;

/// <summary>Calls, SMS, WhatsApp, email, contacts, alarms, timers, calendar, apps, maps, camera, settings.</summary>
public static partial class PhoneTools
{
    public static void Register(ToolRegistry r, ToolContext ctx)
    {
        r.Add(new Tool
        {
            Name = "call",
            Description = "Make a phone call to a contact name (e.g. 'Amma', 'Ravi') or a phone number.",
            Parameters = [("to", "string", "Contact name or phone number", true)],
            Run = async a =>
            {
                var (name, number, error) = await ResolveRecipient(a.Str("to"));
                if (error is not null) return error;
                if (!await ctx.Confirm($"Call {name} ({number})?")) return "The user cancelled the call.";

                var uri = AUri.Parse("tel:" + Uri.EscapeDataString(number!));
                if (await Droid.Ensure<CallPhonePermission>())
                {
                    Droid.Start(new Intent(Intent.ActionCall, uri));
                    return $"Calling {name}.";
                }
                Droid.Start(new Intent(Intent.ActionDial, uri));
                return $"Opened the dialer for {name}; the user must press call (call permission was not granted).";
            },
        });

        r.Add(new Tool
        {
            Name = "send_sms",
            Description = "Prepare a text message (SMS) to a contact name or phone number in the SMS app. The user taps send.",
            Parameters = [("to", "string", "Contact name or phone number", true), ("message", "string", "Message text", true)],
            Run = async a =>
            {
                var message = a.Str("message");
                if (message.Length == 0) return "Error: the message is empty. Ask what to say.";
                var (name, number, error) = await ResolveRecipient(a.Str("to"));
                if (error is not null) return error;

                // No SEND_SMS permission (Play Protect blocks sideloaded apps that request it), so hand it to the SMS app.
                await Sms.Default.ComposeAsync(new Microsoft.Maui.ApplicationModel.Communication.SmsMessage(message, number));
                return $"The SMS app is open with the message for {name}. The user needs to tap send.";
            },
        });

        r.Add(new Tool
        {
            Name = "send_whatsapp",
            Description = "Open WhatsApp with a message ready to send to a contact name or number. The user taps send.",
            Parameters = [("to", "string", "Contact name or phone number", true), ("message", "string", "Message text", true)],
            Run = async a =>
            {
                var (name, number, error) = await ResolveRecipient(a.Str("to"));
                if (error is not null) return error;
                var digits = new string(number!.Where(char.IsDigit).ToArray());
                if (digits.Length == 10) digits = AppSettings.CountryCode + digits;
                else if (digits.StartsWith("0") && digits.Length == 11) digits = AppSettings.CountryCode + digits[1..];
                if (!Droid.OpenUri($"https://wa.me/{digits}?text={Uri.EscapeDataString(a.Str("message"))}"))
                    return "Error: WhatsApp is not installed.";
                return $"WhatsApp is open with the message for {name}. The user needs to tap send.";
            },
        });

        r.Add(new Tool
        {
            Name = "find_contact",
            Description = "Look up a contact's phone numbers by name.",
            Parameters = [("name", "string", "Contact name", true)],
            Run = async a =>
            {
                if (!await Droid.Ensure<Permissions.ContactsRead>()) return "Error: contacts permission was not granted.";
                var matches = await SearchContacts(a.Str("name"));
                if (matches.Count == 0) return $"No contact found for '{a.Str("name")}'.";
                return string.Join("\n", matches.Take(8).Select(c => $"{c.Name}: {string.Join(", ", c.Numbers)}"));
            },
        });

        r.Add(new Tool
        {
            Name = "send_email",
            Description = "Open the email app with a new email ready to send.",
            Parameters = [("to", "string", "Email address", false), ("subject", "string", "Subject", false), ("body", "string", "Email text", false)],
            Run = async a =>
            {
                var msg = new EmailMessage { Subject = a.Str("subject"), Body = a.Str("body") };
                if (a.Str("to").Contains('@')) msg.To = [a.Str("to")];
                await Email.Default.ComposeAsync(msg);
                return "The email app is open with the draft. The user needs to tap send.";
            },
        });

        r.Add(new Tool
        {
            Name = "set_alarm",
            Description = "Set an alarm on the phone's clock app. Convert times to 24-hour (7 pm = 19:00).",
            Parameters = [("hour", "integer", "Hour 0-23", true), ("minute", "integer", "Minute 0-59", false), ("label", "string", "Alarm label", false)],
            Run = a =>
            {
                int h = Math.Clamp(a.Int("hour", 7), 0, 23), m = Math.Clamp(a.Int("minute", 0), 0, 59);
                var intent = new Intent(AlarmClock.ActionSetAlarm)
                    .PutExtra(AlarmClock.ExtraHour, h)
                    .PutExtra(AlarmClock.ExtraMinutes, m)
                    .PutExtra(AlarmClock.ExtraSkipUi, true);
                if (a.Str("label").Length > 0) intent.PutExtra(AlarmClock.ExtraMessage, a.Str("label"));
                return Task.FromResult(Droid.TryStart(intent)
                    ? $"Alarm set for {new DateTime(1, 1, 1, h, m, 0):h:mm tt}."
                    : "Error: no clock app found.");
            },
        });

        r.Add(new Tool
        {
            Name = "set_timer",
            Description = "Start a countdown timer. Also use this for 'remind me in N minutes to ...' (put the reminder in label).",
            Parameters = [("seconds", "integer", "Length in seconds (5 minutes = 300)", true), ("label", "string", "What it is for", false)],
            Run = a =>
            {
                var seconds = Math.Clamp(a.Int("seconds", 60), 1, 86400);
                var intent = new Intent(AlarmClock.ActionSetTimer)
                    .PutExtra(AlarmClock.ExtraLength, seconds)
                    .PutExtra(AlarmClock.ExtraSkipUi, true);
                if (a.Str("label").Length > 0) intent.PutExtra(AlarmClock.ExtraMessage, a.Str("label"));
                return Task.FromResult(Droid.TryStart(intent)
                    ? $"Timer set for {TimeSpan.FromSeconds(seconds):g}."
                    : "Error: no clock app found.");
            },
        });

        r.Add(new Tool
        {
            Name = "show_alarms",
            Description = "Open the clock app's list of alarms.",
            Run = _ => Task.FromResult(Droid.TryStart(new Intent(AlarmClock.ActionShowAlarms)) ? "Showing alarms." : "Error: no clock app found."),
        });

        r.Add(new Tool
        {
            Name = "add_calendar_event",
            Description = "Create a calendar event/meeting. Opens the calendar with details filled in; the user taps save.",
            Parameters = [("title", "string", "Event title", true),
                          ("start", "string", "Start date and time, format yyyy-MM-dd HH:mm", true),
                          ("duration_minutes", "integer", "Length in minutes (default 60)", false),
                          ("location", "string", "Place", false)],
            Run = a =>
            {
                if (!DateTime.TryParse(a.Str("start"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var start))
                    return Task.FromResult("Error: could not understand the start time. Use yyyy-MM-dd HH:mm.");
                var end = start.AddMinutes(Math.Max(5, a.Int("duration_minutes", 60)));
                var intent = new Intent(Intent.ActionInsert)
                    .SetData(AUri.Parse("content://com.android.calendar/events"))
                    .PutExtra("title", a.Str("title"))
                    .PutExtra("beginTime", new DateTimeOffset(start).ToUnixTimeMilliseconds())
                    .PutExtra("endTime", new DateTimeOffset(end).ToUnixTimeMilliseconds());
                if (a.Str("location").Length > 0) intent.PutExtra("eventLocation", a.Str("location"));
                return Task.FromResult(Droid.TryStart(intent)
                    ? $"Calendar opened for '{a.Str("title")}' on {start:ddd d MMM, h:mm tt}. The user needs to tap save."
                    : "Error: no calendar app found.");
            },
        });

        r.Add(new Tool
        {
            Name = "open_app",
            Description = "Open any installed app by name, e.g. WhatsApp, YouTube, Instagram, Gmail, Camera, Calculator, Settings, PhonePe, GPay.",
            Parameters = [("name", "string", "App name", true)],
            Run = a => OpenApp(a.Str("name")),
        });

        r.Add(new Tool
        {
            Name = "navigate",
            Description = "Start Google Maps navigation to a place, or search places nearby (e.g. 'petrol bunk near me').",
            Parameters = [("destination", "string", "Place or search, e.g. 'Chennai Central' or 'hospitals near me'", true),
                          ("search_only", "boolean", "true = just show results on the map, false = start turn-by-turn navigation", false)],
            Run = a =>
            {
                var dest = Uri.EscapeDataString(a.Str("destination"));
                var searchOnly = a.Bool("search_only") || a.Str("destination").Contains("near", StringComparison.OrdinalIgnoreCase);
                var ok = searchOnly ? Droid.OpenUri($"geo:0,0?q={dest}") : Droid.OpenUri($"google.navigation:q={dest}") || Droid.OpenUri($"geo:0,0?q={dest}");
                return Task.FromResult(ok ? (searchOnly ? "Showing it on the map." : "Navigation started.") : "Error: no maps app found.");
            },
        });

        r.Add(new Tool
        {
            Name = "open_camera",
            Description = "Open the camera to take a photo or video.",
            Parameters = [("mode", "string", "photo or video", false)],
            Run = a => Task.FromResult(Droid.TryStart(new Intent(a.Str("mode") == "video" ? MediaStore.IntentActionVideoCamera : MediaStore.IntentActionStillImageCamera))
                ? "Camera is open." : "Error: no camera app found."),
        });

        r.Add(new Tool
        {
            Name = "open_settings",
            Description = "Open a phone settings screen: wifi, bluetooth, mobile_data, hotspot, airplane, display (brightness), sound, battery, location, apps, storage, dnd, notifications, nfc, or general.",
            Parameters = [("page", "string", "Which settings page", true)],
            Run = a => Task.FromResult(OpenSettings(a.Str("page").ToLowerInvariant())),
        });
    }

    // ---------------- helpers ----------------

    private sealed record ContactMatch(string Name, List<string> Numbers);

    /// <summary>
    /// One filtered query on the phone-number table, on a background thread. (Loading every contact on the UI thread
    /// froze Jarvis - "not responding" - on a phone with 1300+ contacts.)
    /// </summary>
    private static Task<List<ContactMatch>> SearchContacts(string query) => Task.Run(() =>
    {
        query = query.Trim();
        var found = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        using (var cursor = Droid.Ctx.ContentResolver!.Query(
                   ContactsContract.CommonDataKinds.Phone.ContentUri!,
                   ["display_name", "data1"],
                   "display_name LIKE ?", ["%" + query + "%"], null))
        {
            while (cursor is not null && cursor.MoveToNext())
            {
                var name = cursor.GetString(0);
                var number = cursor.GetString(1);
                if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(number)) continue;
                if (!found.TryGetValue(name, out var numbers)) found[name] = numbers = [];
                if (!numbers.Contains(number)) numbers.Add(number);
            }
        }
        var list = found.Select(kv => new ContactMatch(kv.Key, kv.Value)).ToList();

        var exact = list.Where(c => c.Name.Equals(query, StringComparison.OrdinalIgnoreCase)).ToList();
        if (exact.Count > 0) return exact;
        var starts = list.Where(c => c.Name.StartsWith(query, StringComparison.OrdinalIgnoreCase)).ToList();
        if (starts.Count > 0) return starts;
        return list.Where(c => c.Name.Contains(query, StringComparison.OrdinalIgnoreCase)).ToList();
    });

    /// <summary>Turns "Amma" or "98765 43210" into a name + number, or an error the model can relay.</summary>
    private static async Task<(string? Name, string? Number, string? Error)> ResolveRecipient(string to)
    {
        to = to.Trim();
        if (to.Length == 0) return (null, null, "Error: no recipient given. Ask who to contact.");

        var digits = to.Count(char.IsDigit);
        if (digits >= 5 && PhoneLike().IsMatch(to)) return (to, to, null);

        if (!await Droid.Ensure<Permissions.ContactsRead>())
            return (null, null, "Error: contacts permission was not granted, so I can't look up names. The user can say the number instead.");

        var matches = await SearchContacts(to);
        if (matches.Count == 0) return (null, null, $"Error: no contact named '{to}' was found.");
        if (matches.Count > 1)
            return (null, null, $"Several contacts match '{to}': {string.Join(", ", matches.Take(5).Select(m => m.Name))}. Ask the user which one.");
        return (matches[0].Name, matches[0].Numbers[0], null);
    }

    [GeneratedRegex(@"^[+\d][\d\s\-()]+$")]
    private static partial Regex PhoneLike();

    private static List<(string Label, string Package)>? _apps;
    private static DateTime _appsLoadedAt;

    /// <summary>Installed apps, read on a background thread and cached for 10 minutes (264 apps took seconds on the UI thread).</summary>
    private static Task<List<(string Label, string Package)>> LauncherApps() => Task.Run(() =>
    {
        if (_apps is not null && DateTime.UtcNow - _appsLoadedAt < TimeSpan.FromMinutes(10)) return _apps;
        var pm = Droid.Ctx.PackageManager!;
        var launcher = new Intent(Intent.ActionMain).AddCategory(Intent.CategoryLauncher);
        _apps = pm.QueryIntentActivities(launcher, PackageInfoFlags.MatchAll)
            .Select(ri => (Label: ri.LoadLabel(pm)?.ToString() ?? "", Package: ri.ActivityInfo?.PackageName ?? ""))
            .Where(x => x.Package.Length > 0)
            .ToList();
        _appsLoadedAt = DateTime.UtcNow;
        return _apps;
    });

    private static async Task<string> OpenApp(string name)
    {
        var query = name.Trim().ToLowerInvariant();
        if (query.Length == 0) return "Error: no app name given.";

        var pm = Droid.Ctx.PackageManager!;
        var apps = await LauncherApps();

        var best = apps
            .Select(x => (App: x, Score: Score(x.Label.ToLowerInvariant(), x.Package.ToLowerInvariant(), query)))
            .Where(x => x.Score > 0)
            .OrderByDescending(x => x.Score)
            .FirstOrDefault();

        if (best.App.Package is null) return $"Error: I couldn't find an app called '{name}' on this phone.";
        var intent = pm.GetLaunchIntentForPackage(best.App.Package);
        if (intent is null) return $"Error: {best.App.Label} can't be opened directly.";
        Droid.Start(intent);
        return $"Opened {best.App.Label}.";

        static int Score(string label, string package, string q)
        {
            if (label == q) return 100;
            if (label.StartsWith(q)) return 80;
            if (label.Contains(q)) return 60;
            if (package.Contains(q.Replace(" ", ""))) return 50;
            var words = q.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            return words.All(label.Contains) ? 40 : 0;
        }
    }

    private static string OpenSettings(string page)
    {
        var action = page switch
        {
            "wifi" or "wi-fi" or "internet" => OperatingSystem.IsAndroidVersionAtLeast(29) ? "android.settings.panel.action.INTERNET_CONNECTIVITY" : Settings.ActionWifiSettings,
            "bluetooth" => Settings.ActionBluetoothSettings,
            "mobile_data" or "data" or "mobile data" => Settings.ActionDataRoamingSettings,
            "hotspot" or "tethering" => Settings.ActionWirelessSettings,
            "airplane" or "flight" or "flight mode" => Settings.ActionAirplaneModeSettings,
            "display" or "brightness" or "screen" => Settings.ActionDisplaySettings,
            "sound" or "volume" or "ringtone" => Settings.ActionSoundSettings,
            "battery" or "battery saver" => Settings.ActionBatterySaverSettings,
            "location" or "gps" => Settings.ActionLocationSourceSettings,
            "apps" or "applications" => Settings.ActionApplicationSettings,
            "storage" => Settings.ActionInternalStorageSettings,
            "dnd" or "do not disturb" => "android.settings.ZEN_MODE_SETTINGS",
            "notifications" => "android.settings.NOTIFICATION_SETTINGS",
            "nfc" => Settings.ActionNfcSettings,
            _ => Settings.ActionSettings,
        };
        if (Droid.TryStart(new Intent(action)) || Droid.TryStart(new Intent(Settings.ActionSettings)))
            return $"Opened {page} settings. Android doesn't let apps switch this directly, so the user can toggle it there.";
        return "Error: could not open settings.";
    }
}
