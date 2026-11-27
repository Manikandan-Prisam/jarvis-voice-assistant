using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace Jarvis.Tools;

/// <summary>Win32 calls: keyboard simulation, lock, sleep, memory status.</summary>
internal static class Native
{
    [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
    [DllImport("user32.dll")] public static extern bool LockWorkStation();
    [DllImport("user32.dll")] private static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);
    [DllImport("user32.dll", SetLastError = true)] private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);
    [DllImport("powrprof.dll", SetLastError = true)] public static extern bool SetSuspendState(bool hibernate, bool forceCritical, bool disableWakeEvent);
    [DllImport("kernel32.dll", SetLastError = true)] public static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX status);

    private const uint KEYEVENTF_KEYUP = 0x0002;
    private const uint KEYEVENTF_UNICODE = 0x0004;

    public const byte VK_VOLUME_MUTE = 0xAD, VK_VOLUME_DOWN = 0xAE, VK_VOLUME_UP = 0xAF;
    public const byte VK_MEDIA_NEXT = 0xB0, VK_MEDIA_PREV = 0xB1, VK_MEDIA_STOP = 0xB2, VK_MEDIA_PLAY_PAUSE = 0xB3;

    public static void Tap(byte vk)
    {
        keybd_event(vk, 0, 0, UIntPtr.Zero);
        keybd_event(vk, 0, KEYEVENTF_KEYUP, UIntPtr.Zero);
    }

    /// <summary>Presses a combo like "ctrl+shift+esc", "alt+tab", "win+d", "f5".</summary>
    public static void PressCombo(string combo)
    {
        var keys = combo.ToLowerInvariant().Split(['+', ' '], StringSplitOptions.RemoveEmptyEntries)
            .Select(k => KeyCode(k) ?? throw new ArgumentException($"Unknown key '{k}'.")).ToList();
        foreach (var k in keys) keybd_event(k, 0, 0, UIntPtr.Zero);
        Thread.Sleep(30);
        for (int i = keys.Count - 1; i >= 0; i--) keybd_event(keys[i], 0, KEYEVENTF_KEYUP, UIntPtr.Zero);
    }

    private static byte? KeyCode(string k) => k switch
    {
        "ctrl" or "control" => 0x11,
        "alt" => 0x12,
        "shift" => 0x10,
        "win" or "windows" or "start" => 0x5B,
        "enter" or "return" => 0x0D,
        "tab" => 0x09,
        "esc" or "escape" => 0x1B,
        "space" or "spacebar" => 0x20,
        "backspace" => 0x08,
        "delete" or "del" => 0x2E,
        "insert" => 0x2D,
        "up" => 0x26, "down" => 0x28, "left" => 0x25, "right" => 0x27,
        "home" => 0x24, "end" => 0x23,
        "pageup" or "pgup" => 0x21, "pagedown" or "pgdn" => 0x22,
        "printscreen" or "prtsc" => 0x2C,
        "capslock" => 0x14,
        "plus" => 0xBB, "minus" => 0xBD,
        _ when k.Length == 1 && char.IsAsciiLetterOrDigit(k[0]) => (byte)char.ToUpperInvariant(k[0]),
        _ when k.Length is 2 or 3 && k[0] == 'f' && int.TryParse(k[1..], out var n) && n is >= 1 and <= 24 => (byte)(0x6F + n),
        _ => null,
    };

    /// <summary>Types any text (including Unicode) into the focused window.</summary>
    public static void TypeText(string text)
    {
        var inputs = new List<INPUT>();
        foreach (var ch in text.ReplaceLineEndings("\n"))
        {
            if (ch == '\n')
            {
                inputs.Add(Key(0x0D, 0, 0));
                inputs.Add(Key(0x0D, 0, KEYEVENTF_KEYUP));
                continue;
            }
            inputs.Add(Key(0, ch, KEYEVENTF_UNICODE));
            inputs.Add(Key(0, ch, KEYEVENTF_UNICODE | KEYEVENTF_KEYUP));
        }
        // Send in small batches so slow apps keep up.
        foreach (var chunk in inputs.Chunk(40))
        {
            SendInput((uint)chunk.Length, chunk, Marshal.SizeOf<INPUT>());
            Thread.Sleep(10);
        }

        static INPUT Key(ushort vk, ushort scan, uint flags) => new()
        {
            type = 1,
            U = new InputUnion { ki = new KEYBDINPUT { wVk = vk, wScan = scan, dwFlags = flags } },
        };
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT { public uint type; public InputUnion U; }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)] public MOUSEINPUT mi;
        [FieldOffset(0)] public KEYBDINPUT ki;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT { public int dx, dy; public uint mouseData, dwFlags, time; public IntPtr dwExtraInfo; }

    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT { public ushort wVk, wScan; public uint dwFlags, time; public IntPtr dwExtraInfo; }

    [StructLayout(LayoutKind.Sequential)]
    public struct MEMORYSTATUSEX
    {
        public uint dwLength, dwMemoryLoad;
        public ulong ullTotalPhys, ullAvailPhys, ullTotalPageFile, ullAvailPageFile, ullTotalVirtual, ullAvailVirtual, ullAvailExtendedVirtual;
    }
}

/// <summary>Process helpers.</summary>
internal static class Shell
{
    public static void Open(string target, string? arguments = null) =>
        Process.Start(new ProcessStartInfo(target) { UseShellExecute = true, Arguments = arguments ?? "" })?.Dispose();

    public static bool TryOpen(string target, string? arguments = null)
    {
        try { Open(target, arguments); return true; }
        catch { return false; }
    }

    public static async Task<string> PowerShellAsync(string command, int timeoutSeconds = 30)
    {
        var script = "$ProgressPreference='SilentlyContinue'; [Console]::OutputEncoding=[Text.Encoding]::UTF8; " + command;
        var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
        var psi = new ProcessStartInfo("powershell.exe", $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand {encoded}")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };

        using var p = Process.Start(psi)!;
        var stdout = p.StandardOutput.ReadToEndAsync();
        var stderr = p.StandardError.ReadToEndAsync();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(timeoutSeconds));
        try
        {
            await p.WaitForExitAsync(cts.Token);
        }
        catch (OperationCanceledException)
        {
            try { p.Kill(entireProcessTree: true); } catch { }
            return "Error: the command timed out.";
        }

        var output = (await stdout).Trim();
        var errors = (await stderr).Trim();
        var result = output.Length > 0 ? output : "(command finished with no output)";
        if (errors.Length > 0 && !errors.StartsWith("#< CLIXML")) result += "\nErrors: " + errors;
        return result.Length > 2000 ? result[..2000] + "\n...(truncated)" : result;
    }
}
