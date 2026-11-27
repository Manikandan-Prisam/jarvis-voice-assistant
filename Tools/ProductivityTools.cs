using System.Windows.Forms;

namespace Jarvis.Tools;

/// <summary>Time, reminders, notes, memory, clipboard.</summary>
public static class ProductivityTools
{
    public static void Register(ToolRegistry r, ToolContext ctx)
    {
        var notesFile = Path.Combine(ctx.Config.DataDir, "notes.txt");

        r.Add(new Tool
        {
            Name = "get_datetime",
            Description = "Get the current date, time and day of the week.",
            Run = _ => Task.FromResult(DateTime.Now.ToString("dddd, d MMMM yyyy, h:mm tt")),
        });

        r.Add(new Tool
        {
            Name = "set_reminder",
            Description = "Set a reminder or timer. Jarvis will speak the message after the given time.",
            Parameters = Schema.Of(("minutes", "number", "Minutes from now (can be fractional, e.g. 0.5 for 30 seconds)", true),
                                   ("message", "string", "What to remind about", true)),
            Run = a =>
            {
                var minutes = a.Num("minutes", 0);
                if (minutes <= 0) return Task.FromResult("Error: minutes must be greater than zero.");
                var message = a.Str("message", "your timer is up");
                var due = DateTime.Now.AddMinutes(minutes);
                _ = Task.Run(async () =>
                {
                    await Task.Delay(TimeSpan.FromMinutes(minutes));
                    Console.Beep(880, 300);
                    ctx.Speaker.Say($"Pardon the interruption, {ctx.Config.UserTitle}. Reminder: {message}");
                });
                return Task.FromResult($"Reminder set for {due:h:mm tt}: {message}");
            },
        });

        r.Add(new Tool
        {
            Name = "take_note",
            Description = "Save a note to the user's notes file.",
            Parameters = Schema.Of(("text", "string", "Note text", true)),
            Run = async a =>
            {
                await File.AppendAllTextAsync(notesFile, $"[{DateTime.Now:yyyy-MM-dd HH:mm}] {a.Str("text")}{Environment.NewLine}");
                return "Note saved.";
            },
        });

        r.Add(new Tool
        {
            Name = "read_notes",
            Description = "Read the user's most recent saved notes.",
            Run = async _ =>
            {
                if (!File.Exists(notesFile)) return "There are no notes yet.";
                var lines = await File.ReadAllLinesAsync(notesFile);
                return string.Join("\n", lines.TakeLast(10));
            },
        });

        r.Add(new Tool
        {
            Name = "remember",
            Description = "Permanently remember a fact about the user (name, preferences, important dates...).",
            Parameters = Schema.Of(("fact", "string", "The fact, e.g. 'User's birthday is 5 May'", true)),
            Run = a =>
            {
                ctx.Memory.Add(a.Str("fact"));
                return Task.FromResult("Remembered.");
            },
        });

        r.Add(new Tool
        {
            Name = "forget",
            Description = "Forget remembered facts containing a keyword.",
            Parameters = Schema.Of(("keyword", "string", "Keyword to match", true)),
            Run = a => Task.FromResult($"Forgot {ctx.Memory.Remove(a.Str("keyword"))} fact(s)."),
        });

        r.Add(new Tool
        {
            Name = "get_clipboard",
            Description = "Read the text currently copied to the clipboard.",
            Run = _ => Task.FromResult(Sta(() => Clipboard.ContainsText() ? Clipboard.GetText() : "The clipboard has no text.")),
        });

        r.Add(new Tool
        {
            Name = "copy_to_clipboard",
            Description = "Copy text to the clipboard.",
            Parameters = Schema.Of(("text", "string", "Text to copy", true)),
            Run = a => Task.FromResult(Sta(() => { Clipboard.SetText(a.Str("text")); return "Copied to clipboard."; })),
        });
    }

    /// <summary>The clipboard API needs an STA thread.</summary>
    private static T Sta<T>(Func<T> func)
    {
        T result = default!;
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try { result = func(); }
            catch (Exception ex) { error = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (error is not null) throw error;
        return result;
    }
}
