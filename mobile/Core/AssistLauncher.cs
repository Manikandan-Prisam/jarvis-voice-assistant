namespace JarvisMobile.Core;

/// <summary>Signals that Jarvis was opened as the phone's assistant (long-press Home/Power), so it should start listening.</summary>
public static class AssistLauncher
{
    private static bool _pending;
    public static event Action? Requested;

    public static void Request()
    {
        _pending = true;
        Requested?.Invoke();
    }

    public static bool Consume()
    {
        var was = _pending;
        _pending = false;
        return was;
    }
}
