namespace JarvisMobile.Core;

public enum MessageKind { User, Jarvis, Tool, Error }

/// <summary>One line in the chat list.</summary>
public sealed class ChatMessage
{
    private static readonly Color UserColor = Color.FromArgb("#93C5FD");
    private static readonly Color JarvisColor = Color.FromArgb("#22D3EE");
    private static readonly Color ErrorColor = Color.FromArgb("#F87171");

    public required string Text { get; init; }
    public MessageKind Kind { get; init; }

    public bool IsBubble => Kind is MessageKind.User or MessageKind.Jarvis or MessageKind.Error;
    public bool IsTool => Kind == MessageKind.Tool;
    public string Sender => Kind switch { MessageKind.User => "YOU", MessageKind.Error => "SYSTEM", _ => "JARVIS" };
    public LayoutOptions Align => Kind == MessageKind.User ? LayoutOptions.End : LayoutOptions.Start;
    public Color Bubble => Kind switch
    {
        MessageKind.User => Color.FromArgb("#172554"),
        MessageKind.Error => Color.FromArgb("#3B1219"),
        _ => Color.FromArgb("#0B2530"),
    };
    public Color AccentColor => Kind switch { MessageKind.User => UserColor, MessageKind.Error => ErrorColor, _ => JarvisColor };
    public Brush Outline => new SolidColorBrush(AccentColor.WithAlpha(0.45f));
}
