namespace Jarvis;

/// <summary>Coloured console output.</summary>
public static class Ui
{
    private static readonly object Lock = new();

    public static void Banner()
    {
        Write(ConsoleColor.Cyan, """

               ██╗ █████╗ ██████╗ ██╗   ██╗██╗███████╗
               ██║██╔══██╗██╔══██╗██║   ██║██║██╔════╝
               ██║███████║██████╔╝██║   ██║██║███████╗
          ██   ██║██╔══██║██╔══██╗╚██╗ ██╔╝██║╚════██║
          ╚█████╔╝██║  ██║██║  ██║ ╚████╔╝ ██║███████║
           ╚════╝ ╚═╝  ╚═╝╚═╝  ╚═╝  ╚═══╝  ╚═╝╚══════╝
             Just A Rather Very Intelligent System

        """);
    }

    public static void Info(string text) => Write(ConsoleColor.DarkGray, "  " + text);
    public static void Status(string text) => Write(ConsoleColor.DarkCyan, "  ◌ " + text);
    public static void You(string text) => Write(ConsoleColor.White, "\n  YOU    › " + text);
    public static void Jarvis(string text) => Write(ConsoleColor.Cyan, "  JARVIS › " + text);
    public static void Tool(string text) => Write(ConsoleColor.DarkMagenta, "    ⚙ " + text);
    public static void Error(string text) => Write(ConsoleColor.Red, "  ✖ " + text);

    public static void Prompt()
    {
        lock (Lock)
        {
            Console.ForegroundColor = ConsoleColor.White;
            Console.Write("\n  YOU    › ");
            Console.ResetColor();
        }
    }

    private static void Write(ConsoleColor color, string text)
    {
        lock (Lock)
        {
            Console.ForegroundColor = color;
            Console.WriteLine(text);
            Console.ResetColor();
        }
    }
}
