namespace KikiShell.App;

// Файловая диагностика: пишем только при KIKISHELL_DEBUG=1, чтобы app.log не рос в обычной работе.
internal static class Log
{
    internal static readonly bool Enabled = Environment.GetEnvironmentVariable("KIKISHELL_DEBUG") == "1";

    internal static void Write(string message)
    {
        if (!Enabled) return;
        var dir = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "KikiShell");
        try { System.IO.Directory.CreateDirectory(dir); System.IO.File.AppendAllText(System.IO.Path.Combine(dir, "app.log"), message + Environment.NewLine); }
        catch { /* лог не должен ронять приложение */ }
    }
}
