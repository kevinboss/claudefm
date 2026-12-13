using System.Diagnostics;
using System.Runtime.InteropServices;

namespace ClaudeFm;

static class WindowPin
{
    const int GwlExStyle = -20;
    const long WsExTopmost = 0x8;
    const uint SwpNoSize = 0x1,
        SwpNoMove = 0x2,
        SwpNoActivate = 0x10;
    static readonly IntPtr HwndTopmost = new(-1),
        HwndNoTopmost = new(-2);

    const string KWin = "org.kde.KWin";
    static readonly string? DbusSendPath = new[]
    {
        "/usr/bin/dbus-send",
        "/bin/dbus-send",
    }.FirstOrDefault(File.Exists);
    const string ScriptName = "claudefm-pin";
    const string Token = "claudefm-pin ";
    static readonly (string File, string Text) ReadScript = (
        "read.js",
        "const w = workspace.activeWindow; if (w) print('claudefm-pin ' + Date.now() + ' ' + w.keepAbove);"
    );
    static readonly (string File, string Text) TopScript = (
        "top.js",
        "const w = workspace.activeWindow; if (w) { w.keepAbove = !w.keepAbove; print('claudefm-pin ' + Date.now() + ' ' + w.keepAbove); }"
    );
    static readonly (string File, string Text) BorderScript = (
        "border.js",
        "const w = workspace.activeWindow; if (w) w.noBorder = !w.noBorder;"
    );

    [DllImport("user32.dll")]
    static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    static extern IntPtr GetWindowLongPtr(IntPtr hwnd, int index);

    [DllImport("user32.dll")]
    static extern bool SetWindowPos(
        IntPtr hwnd,
        IntPtr after,
        int x,
        int y,
        int cx,
        int cy,
        uint flags
    );

    /// <summary>True where the terminal window can be kept on top: on Windows, and in a KDE Plasma session.</summary>
    public static bool CanKeepOnTop => OperatingSystem.IsWindows() || Kde;

    /// <summary>True where the terminal window's frame and title bar can be removed: in a KDE Plasma session.</summary>
    public static bool CanRemoveBorder => !OperatingSystem.IsWindows() && Kde;

    static volatile bool _keptAbove;
    static IntPtr _window;
    static readonly Lock Gate = new();
    static Task _work = Task.CompletedTask;
    static string? _folder;
    static readonly HashSet<string> Checked = [];

    /// <summary>
    /// Whether the terminal window is kept on top: on Windows as the window manager reports it for the window
    /// <see cref="ToggleOnTop"/> last changed, under KDE Plasma as KWin last reported it after a read or a toggle.
    /// </summary>
    public static bool OnTop => OperatingSystem.IsWindows() ? IsTopmost(_window) : _keptAbove;

    static bool Kde =>
        (Environment.GetEnvironmentVariable("XDG_CURRENT_DESKTOP") ?? "").Contains(
            "KDE",
            StringComparison.OrdinalIgnoreCase
        )
        || Environment.GetEnvironmentVariable("KDE_FULL_SESSION") == "true";

    /// <summary>
    /// Reads whether the window claudefm runs in is already kept on top, so that <see cref="OnTop"/> is right from the start.
    /// Call it once before the first frame, while the terminal is still the focused window. Under KDE Plasma the read
    /// runs in the background and <see cref="OnTop"/> changes when it is done.
    /// </summary>
    public static void Initialize()
    {
        if (OperatingSystem.IsWindows())
            _window = GetForegroundWindow();
        else if (Kde)
            Enqueue(() =>
            {
                if (ReadKWin(ReadScript).Value is { } above)
                    _keptAbove = above;
            });
    }

    /// <summary>
    /// Toggles the focused window, which is the terminal claudefm runs in while a key is pressed, between staying on top
    /// of other windows and not. Does nothing where that is not supported. Under KDE Plasma it returns at once and
    /// <see cref="OnTop"/> changes when KWin has run the script: to the value the script reports, or to the opposite
    /// of the last value when the script ran but its report could not be read.
    /// </summary>
    public static void ToggleOnTop()
    {
        if (OperatingSystem.IsWindows())
            ToggleWindows();
        else if (Kde)
            Enqueue(() =>
            {
                var (ran, above) = ReadKWin(TopScript);
                if (above is { } value)
                    _keptAbove = value;
                else if (ran)
                    _keptAbove = !_keptAbove;
            });
    }

    /// <summary>Toggles the frame and title bar of the focused window under KDE Plasma, in the background. Does nothing elsewhere.</summary>
    public static void ToggleBorder()
    {
        if (CanRemoveBorder)
            Enqueue(() => RunKWin(BorderScript));
    }

    static void Enqueue(Action action)
    {
        lock (Gate)
            _work = _work.ContinueWith(_ => action(), TaskScheduler.Default);
    }

    static void ToggleWindows()
    {
        var hwnd = GetForegroundWindow();
        if (hwnd == IntPtr.Zero)
            return;
        _window = hwnd;
        SetWindowPos(
            hwnd,
            IsTopmost(hwnd) ? HwndNoTopmost : HwndTopmost,
            0,
            0,
            0,
            0,
            SwpNoMove | SwpNoSize | SwpNoActivate
        );
    }

    static bool IsTopmost(IntPtr hwnd) =>
        hwnd != IntPtr.Zero && (GetWindowLongPtr(hwnd, GwlExStyle).ToInt64() & WsExTopmost) != 0;

    static (bool Ran, bool? Value) ReadKWin((string File, string Text) script)
    {
        long started = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var since = DateTime.Now.AddSeconds(-2).ToString("yyyy-MM-dd HH:mm:ss");
        if (!RunKWin(script))
            return (false, null);
        for (int i = 0; i < 20; i++)
        {
            if (Journal(started, since) is { } value)
                return (true, value);
            Thread.Sleep(25);
        }
        return (true, null);
    }

    static bool? Journal(long started, string since)
    {
        var start = new ProcessStartInfo("journalctl")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (
            var a in (string[])
                ["--no-pager", "-o", "cat", "-n", "20", "--since", since, "-g", Token]
        )
            start.ArgumentList.Add(a);
        try
        {
            using var process = Process.Start(start);
            if (process == null)
                return null;
            var output = process.StandardOutput.ReadToEnd();
            process.WaitForExit(2000);
            foreach (var line in output.Split('\n'))
            {
                int at = line.IndexOf(Token, StringComparison.Ordinal);
                if (at < 0)
                    continue;
                var parts = line[(at + Token.Length)..]
                    .Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length != 2 || !long.TryParse(parts[0], out var time) || time < started)
                    continue;
                if (parts[1] is "true" or "false")
                    return parts[1] == "true";
            }
            return null;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }

    static bool RunKWin((string File, string Text) script)
    {
        var file = ScriptFile(script.File, script.Text);
        if (file == null)
            return false;
        var reply = DbusSend(
            "/Scripting",
            "org.kde.kwin.Scripting.loadScript",
            $"string:{file}",
            $"string:{ScriptName}"
        );
        var id = reply?.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).LastOrDefault();
        bool ran =
            int.TryParse(id, out _)
            && DbusSend($"/Scripting/Script{id}", "org.kde.kwin.Script.run") != null;
        DbusSend("/Scripting", "org.kde.kwin.Scripting.unloadScript", $"string:{ScriptName}");
        return ran;
    }

    static string? ScriptFile(string name, string text)
    {
        if (_folder != null)
        {
            var file = Path.Combine(_folder, name);
            if (Checked.Contains(name) && File.Exists(file))
                return file;
            if (Write(file, text))
                return file;
        }
        foreach (var folder in ScriptFolders())
        {
            var file = Path.Combine(folder, name);
            if (!Write(file, text))
                continue;
            _folder = folder;
            return file;
        }
        return null;

        static bool Write(string file, string text)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                if (!File.Exists(file) || File.ReadAllText(file) != text)
                {
                    var temporary = $"{file}.{Environment.ProcessId}.tmp";
                    File.WriteAllText(temporary, text);
                    File.Move(temporary, file, overwrite: true);
                }
                Checked.Add(Path.GetFileName(file));
                return true;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Debug.WriteLine(e);
                return false;
            }
        }
    }

    static IEnumerable<string> ScriptFolders()
    {
        if (Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR") is { Length: > 0 } runtime)
            yield return Path.Combine(runtime, "claudefm");
        if (Environment.GetEnvironmentVariable("XDG_CACHE_HOME") is { Length: > 0 } cache)
            yield return Path.Combine(cache, "claudefm");
        yield return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            ".cache",
            "claudefm"
        );
    }

    static string? DbusSend(string path, string method, params string[] args)
    {
        if (DbusSendPath is not { } program)
            return null;
        var start = new ProcessStartInfo(program)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (
            var a in (string[])
                ["--session", "--print-reply", $"--dest={KWin}", path, method, .. args]
        )
            start.ArgumentList.Add(a);
        try
        {
            using var process = Process.Start(start);
            if (process == null)
                return null;
            var output = process.StandardOutput.ReadToEnd();
            process.WaitForExit(2000);
            return process.ExitCode == 0 ? output : null;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }
}
