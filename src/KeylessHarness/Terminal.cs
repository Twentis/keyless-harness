using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace KeylessHarness;

/// <summary>Console output with colours and a small line editor that keeps the typed text when output arrives (Node's readline).</summary>
public static class Terminal
{
    public static bool TtyOut, TtyIn;
    static readonly object Gate = new();
    static string _prompt = "";
    static readonly StringBuilder Buf = new();
    static int _cursor;
    static readonly List<string> History = new();
    static int _histPos;
    public static Action<string> OnLine;
    public static Action OnInterrupt, OnClose;

    [DllImport("kernel32.dll")] static extern IntPtr GetStdHandle(int n);
    [DllImport("kernel32.dll")] static extern bool GetConsoleMode(IntPtr h, out uint mode);
    [DllImport("kernel32.dll")] static extern bool SetConsoleMode(IntPtr h, uint mode);
    [DllImport("kernel32.dll")] static extern IntPtr GetConsoleWindow();

    public static void Init()
    {
        bool hasConsole = true;
        if (OperatingSystem.IsWindows())
        {
            try { hasConsole = GetConsoleWindow() != IntPtr.Zero; } catch { }
            if (hasConsole)
            {
                try
                {
                    var h = GetStdHandle(-11);
                    if (GetConsoleMode(h, out var m)) SetConsoleMode(h, m | 0x0004 /* ENABLE_VIRTUAL_TERMINAL_PROCESSING */);
                }
                catch { }
            }
        }
        try { Console.OutputEncoding = new UTF8Encoding(false); } catch { }
        try { Console.InputEncoding = new UTF8Encoding(false); } catch { }
        // A real console keeps its own code page (a Russian cmd renders cp866 fine), but redirected
        // output (files, pipes, CI) must be UTF-8 everywhere, including in the single-file build.
        if (Console.IsOutputRedirected)
        {
            try { Console.SetOut(new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true }); } catch { }
        }
        TtyOut = hasConsole && !Console.IsOutputRedirected;
        TtyIn = hasConsole && !Console.IsInputRedirected;
    }

    public static int Columns { get { try { return TtyOut ? Console.WindowWidth : 100; } catch { return 100; } } }

    public static Func<string, string> Paint(string code) => s => TtyOut ? $"\x1b[{code}m{s}\x1b[0m" : s;
    public static readonly Func<string, string> dim = Paint("2"), bold = Paint("1"), italic = Paint("3"), red = Paint("31"), green = Paint("32"),
        yellow = Paint("33"), blue = Paint("34"), magenta = Paint("35"), cyan = Paint("38;5;252"), gray = Paint("90"),
        violet = Paint("38;5;250"), pink = Paint("38;5;248"), orange = Paint("38;5;245"), teal = Paint("38;5;244"), lilac = Paint("38;5;253");

    static readonly Regex AnsiRe = new(@"\x1b\[[0-9;?]*[A-Za-z]", RegexOptions.Compiled);
    public static string StripAnsi(string s) => AnsiRe.Replace(s ?? "", "");

    /// <summary>Prints a line above the prompt and redraws what the user is typing.</summary>
    public static void Out(string text = "")
    {
        lock (Gate)
        {
            var w = Console.Out;
            if (TtyOut && TtyIn) w.Write("\r\x1b[2K");
            w.Write(text + "\n");
            if (TtyIn && TtyOut) Redraw();
            w.Flush();
        }
    }

    public static void Write(string text) { lock (Gate) { Console.Out.Write(text); Console.Out.Flush(); } }

    public static void SetPrompt(string p)
    {
        lock (Gate)
        {
            _prompt = p;
            if (TtyIn && TtyOut) { Console.Out.Write("\r\x1b[2K"); Redraw(); Console.Out.Flush(); }
        }
    }

    static void Redraw()
    {
        var w = Console.Out;
        w.Write(_prompt + Buf);
        var back = Buf.Length - _cursor;
        if (back > 0) w.Write($"\x1b[{back}D");
    }

    /// <summary>Moves the cursor up over the line the user just entered and clears it (the echo is replaced by the event).</summary>
    public static void EraseLastLine() { lock (Gate) { if (TtyIn && TtyOut) Console.Out.Write("\x1b[1A\r\x1b[2K"); } }

    public static void StartInput()
    {
        var t = new Thread(TtyIn ? KeyLoop : LineLoop) { IsBackground = true, Name = "console input" };
        t.Start();
    }

    static void LineLoop()
    {
        try
        {
            string line;
            while ((line = Console.In.ReadLine()) != null) OnLine?.Invoke(line);
        }
        catch { }
        OnClose?.Invoke();
    }

    static void KeyLoop()
    {
        try { Console.TreatControlCAsInput = true; } catch { }
        while (true)
        {
            ConsoleKeyInfo k;
            try { k = Console.ReadKey(true); } catch { OnClose?.Invoke(); return; }
            string line = null;
            lock (Gate)
            {
                var w = Console.Out;
                if ((k.Modifiers & ConsoleModifiers.Control) != 0 && k.Key == ConsoleKey.C) { w.Write("\n"); w.Flush(); OnInterrupt?.Invoke(); continue; }
                if ((k.Modifiers & ConsoleModifiers.Control) != 0 && k.Key == ConsoleKey.D && Buf.Length == 0) { w.Write("\n"); w.Flush(); OnClose?.Invoke(); return; }
                switch (k.Key)
                {
                    case ConsoleKey.Enter:
                        line = Buf.ToString();
                        if (line.Length > 0) { History.Add(line); }
                        _histPos = History.Count;
                        Buf.Clear(); _cursor = 0;
                        w.Write("\n");
                        break;
                    case ConsoleKey.Backspace:
                        if (_cursor > 0) { Buf.Remove(_cursor - 1, 1); _cursor--; }
                        break;
                    case ConsoleKey.Delete:
                        if (_cursor < Buf.Length) Buf.Remove(_cursor, 1);
                        break;
                    case ConsoleKey.LeftArrow: if (_cursor > 0) _cursor--; break;
                    case ConsoleKey.RightArrow: if (_cursor < Buf.Length) _cursor++; break;
                    case ConsoleKey.Home: _cursor = 0; break;
                    case ConsoleKey.End: _cursor = Buf.Length; break;
                    case ConsoleKey.UpArrow:
                        if (_histPos > 0) { _histPos--; Buf.Clear().Append(History[_histPos]); _cursor = Buf.Length; }
                        break;
                    case ConsoleKey.DownArrow:
                        if (_histPos < History.Count) { _histPos++; Buf.Clear().Append(_histPos < History.Count ? History[_histPos] : ""); _cursor = Buf.Length; }
                        break;
                    default:
                        if (k.KeyChar >= ' ' || k.KeyChar == '\t') { Buf.Insert(_cursor, k.KeyChar == '\t' ? ' ' : k.KeyChar); _cursor++; }
                        break;
                }
                if (line == null) { w.Write("\r\x1b[2K"); Redraw(); }
                w.Flush();
            }
            if (line != null) OnLine?.Invoke(line);
        }
    }
}
