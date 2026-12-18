using System.Diagnostics;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using System.Threading;

namespace KikiShell.App;

/// <summary>
/// Клиент KikiTB: запускает нативный инжектор, затем общается с
/// in-process компонентом в explorer.exe через shared memory + события.
/// </summary>
internal sealed class KikiTb
{
    private const uint CommandMagic = 0x4B544232; // 'KTB2'
    // Сериализация всех команд — один слот MMF; requestId отсекает устаревший Done после таймаута (K-01).
    private static readonly object SendLock = new object();
    private static uint _requestId;
    private const uint CmdApply = 1;
    private const uint CmdRestore = 2;
    private const uint CmdBorder = 3;
    private const uint CmdStats = 4;
    private const int BrushSolid = 0;
    private const int BrushAcrylic = 1;

    [StructLayout(LayoutKind.Sequential)]
    private struct SharedCommand
    {
        public uint Magic;
        public uint Command;
        public int Brush;
        public int Color;
        public uint ClientPid;
        public int Result;
        public int BlurRadiusX10;
        public uint RequestId;
    }

    private const string SharedName = "Local\\KikiTbShared2";
    private const string CmdEventName = "Local\\KikiTbCmd2";
    private const string DoneEventName = "Local\\KikiTbDone2";

    private readonly string _dllPath;
    private readonly string _injectorPath;

    private KikiTb(string dllPath, string injectorPath)
    {
        _dllPath = dllPath;
        _injectorPath = injectorPath;
    }

    public static KikiTb? Create()
    {
        var dll = FindFile("KikiTbSvc.dll");
        var injector = FindFile("KikiTbInject.exe");
        if (dll is null || injector is null) return null;
        return new KikiTb(dll, injector);
    }

    public static string? FindFile(string name)
    {
        var baseDir = AppContext.BaseDirectory;
        // Приоритет: свежая сборка out/, затем artifacts/kikitb.
        var candidates = new List<string>();
        // v2/v3: в работающем explorer уже может висеть старый модуль — новый грузится под другим именем.
        if (name == "KikiTbSvc.dll")
        {
            var v2 = "KikiTbSvc29.dll";
            candidates.Add(Path.Combine(baseDir, v2));
            var dir0 = new DirectoryInfo(baseDir);
            for (var i = 0; i < 8 && dir0 is not null; i++, dir0 = dir0.Parent)
            {
                candidates.Add(Path.Combine(dir0.FullName, "src", "KikiTbSvc", "out", v2));
                candidates.Add(Path.Combine(dir0.FullName, "artifacts", "kikitb", v2));
            }
        }
        candidates.Add(Path.Combine(baseDir, name));
        var dir = new DirectoryInfo(baseDir);
        for (var i = 0; i < 8 && dir is not null; i++, dir = dir.Parent)
        {
            candidates.Add(Path.Combine(dir.FullName, "src", "KikiTbSvc", "out", name));
            candidates.Add(Path.Combine(dir.FullName, "artifacts", "kikitb", name));
        }
        foreach (var candidate in candidates)
        {
            if (File.Exists(candidate)) return Path.GetFullPath(candidate);
        }
        return null;
    }

    public bool Inject()
    {
        var start = new ProcessStartInfo(_injectorPath, $"\"{_dllPath}\"")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = false,
            RedirectStandardError = false,
        };
        using var process = Process.Start(start);
        if (process is null) return false;
        // K-02: инжектор внутри ждёт ready до 90 с (InstallTAP легально до 60 с) —
        // убивать его раньше собственного бюджета нельзя, DLL уже в explorer.
        if (!process.WaitForExit(110000)) { process.Kill(); return false; }
        return process.ExitCode == 0;
    }

    public static (bool ok, int result) Send(uint command, int brush, int color, int blurRadiusX10 = 0)
    {
        lock (SendLock)
        {
            Log.Write($"Send: cmd={command} brush={brush} color={color} r={blurRadiusX10}\n");
            try
            {
                using var mmf = MemoryMappedFile.OpenExisting(SharedName);
                using var cmd = EventWaitHandle.OpenExisting(CmdEventName);
                using var done = EventWaitHandle.OpenExisting(DoneEventName);
                using var view = mmf.CreateViewAccessor(0, Marshal.SizeOf<SharedCommand>());

                // K-01: уникальный id на команду; после ResetEvent устаревший Done от
                // предыдущей команды не может быть принят за ответ на текущую.
                var requestId = Interlocked.Increment(ref _requestId);
                var value = new SharedCommand
                {
                    Magic = CommandMagic,
                    Command = command,
                    Brush = brush,
                    Color = color,
                    ClientPid = (uint)Environment.ProcessId,
                    Result = 0,
                    BlurRadiusX10 = blurRadiusX10,
                    RequestId = requestId,
                };
                done.Reset();
                view.Write(0, ref value);
                cmd.Set();
                var deadline = Environment.TickCount64 + 10000;
                while (true)
                {
                    var wait = deadline - Environment.TickCount64;
                    if (wait <= 0 || !done.WaitOne((int)wait))
                    {
                        Log.Write($"Send: cmd={command} TIMEOUT\n");
                        return (false, unchecked((int)0x8007000E));
                    }
                    view.Read(0, out value);
                    if (value.RequestId == requestId) break;
                    Log.Write($"Send: cmd={command} stale done (id={value.RequestId} != {requestId}), waiting\n");
                }
                Log.Write($"Send: cmd={command} result=0x{value.Result:X8}\n");
                return (value.Result == 0, value.Result);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // Сервис не инжектнут или уже выгружен: это штатная ситуация, не исключение наверх.
                Log.Write($"Send: cmd={command} unavailable ({ex.GetType().Name})\n");
                return (false, unchecked((int)0x80070002)); // ERROR_FILE_NOT_FOUND
            }
        }
    }

    public static string? InjectionSafety()
    {
        if (IsTranslucentTbRunning())
            return "TranslucentTB сейчас запущен. Закройте его перед применением KikiTB.";
        if (IsWindhawkTranslucentModEnabled())
            return "В Windhawk включён мод translucent-windows — оба будут бороться за панель. Отключите его или Windhawk.";
        return null;
    }

    public static bool IsTranslucentTbRunning() =>
        Process.GetProcessesByName("TranslucentTB").Length > 0;

    public static bool IsWindhawkTranslucentModEnabled()
    {
        try
        {
            using var baseKey = Microsoft.Win32.RegistryKey.OpenBaseKey(Microsoft.Win32.RegistryHive.LocalMachine, Microsoft.Win32.RegistryView.Registry64);
            using var mod = baseKey.OpenSubKey(@"SOFTWARE\Windhawk\Engine\Mods\translucent-windows");
            if (mod is null) return false;
            var disabled = mod.GetValue("Disabled");
            return disabled is null || (disabled is int d && d == 0);
        }
        catch { return false; }
    }

    public static int? PolicyOf(TaskbarProfile profile) => profile.Mode switch
    {
        TaskbarMode.System => 0,   // Disabled
        TaskbarMode.Clear => 2,    // TransparentGradient
        TaskbarMode.Tint => 1,     // Gradient (цвет)
        TaskbarMode.Blur => 4,     // Acrylic
        _ => null,
    };

    public static string PolicyName(int policy) => policy switch
    {
        1 => "затемнённый",
        2 => "прозрачный",
        4 => "acrylic",
        _ => "штатный",
    };

    private static readonly int NotReady = unchecked((int)0x80070015); // HRESULT_FROM_WIN32(ERROR_NOT_READY)

    // Поколения Apply: новый Apply отменяет ретрай-цикл предыдущего (Task.Run APPLY +
    // ручной APPLY не должны поочерёдно перетирать слот MMF устаревшими значениями).
    private static int _applyGeneration;

    public static (bool ok, int result) Apply(int policy, double blurRadius = 9.0, int? abgrOverride = null)
    {
        var generation = Interlocked.Increment(ref _applyGeneration);
        var abgr = abgrOverride ?? (policy == 1 ? ToAbgr(0, 0, 0, 160) : 0);
        var radiusX10 = policy == 4 ? (int)((blurRadius / 3.0) * 10) : 0;
        // Right after injection the service answers NOT_READY until the taskbar has registered;
        // an apply sent before that would otherwise be reported as a success that changed nothing.
        var deadline = Environment.TickCount64 + 10000;
        while (true)
        {
            var (ok, result) = Send(CmdApply, policy == 4 ? 1 : 0, abgr, radiusX10);
            Log.Write($"Apply: policy={policy} ok={ok} result=0x{result:X8}\n");
            if (ok || result != NotReady || Environment.TickCount64 >= deadline) return (ok, result);
            if (generation != Volatile.Read(ref _applyGeneration)) return (false, NotReady);
            Thread.Sleep(100);
        }
    }

    public static (bool ok, int result) Restore() => Send(CmdRestore, 0, 0);
    public static (bool ok, int result) SetBorderVisibility(bool visible) => Send(CmdBorder, visible ? 1 : 0, 0);

    // K-09: живость сервиса по наличию командного MMF (создаётся StartServer в explorer).
    public static bool CommandChannelAlive()
    {
        try { using var _ = MemoryMappedFile.OpenExisting(SharedName); return true; }
        catch { return false; }
    }
    // packed: cpu | ram<<8 | gpu<<16.
    public static (bool ok, int result) SendStats(bool on, int cpu, int ram, int gpu) =>
        Send(CmdStats, on ? 1 : 0, cpu | (ram << 8) | (gpu << 16));

    private const string StatsMmfName = "Local\\KikiTbStats2";
    private static MemoryMappedFile? _statsMmf;

    // Магия 'KTB4' + 23 int32: [0..10] как KTB3 (cpu, ram, gpu, vram, down, up,
    // metric, blur, opacity, position); [12..23] — настройки dock-анимации:
    // enabled, type, maxScale%, radius, spacing%, bounceDelay, focusDuration,
    // noVertBounce, noBounce, lerpSpeed, labelsMode, excludeSystemMode.
    public static void WriteStats(int cpu, int ram, int gpu, int vram, int down, int up, int metric, int blur, int opacity, int position,
        int dockEnabled, int dockType, int dockMaxScale, int dockRadius, int dockSpacing,
        int dockBounceDelay, int dockFocus, int dockNoVertBounce, int dockNoBounce, int dockLerpSpeed,
        int dockLabels, int dockExcludeSystem)
    {
        try
        {
            _statsMmf ??= MemoryMappedFile.CreateOrOpen(StatsMmfName, 24 * sizeof(int), MemoryMappedFileAccess.ReadWrite);
            using var view = _statsMmf.CreateViewAccessor();
            view.Write(0, 0x4B544234); // 'KTB4'
            view.Write(sizeof(int), cpu);
            view.Write(2 * sizeof(int), ram);
            view.Write(3 * sizeof(int), gpu);
            view.Write(4 * sizeof(int), vram);
            view.Write(5 * sizeof(int), down);
            view.Write(6 * sizeof(int), up);
            view.Write(7 * sizeof(int), metric);
            view.Write(8 * sizeof(int), blur);
            view.Write(9 * sizeof(int), opacity);
            view.Write(10 * sizeof(int), position);
            view.Write(12 * sizeof(int), dockEnabled);
            view.Write(13 * sizeof(int), dockType);
            view.Write(14 * sizeof(int), dockMaxScale);
            view.Write(15 * sizeof(int), dockRadius);
            view.Write(16 * sizeof(int), dockSpacing);
            view.Write(17 * sizeof(int), dockBounceDelay);
            view.Write(18 * sizeof(int), dockFocus);
            view.Write(19 * sizeof(int), dockNoVertBounce);
            view.Write(20 * sizeof(int), dockNoBounce);
            view.Write(21 * sizeof(int), dockLerpSpeed);
            view.Write(22 * sizeof(int), dockLabels);
            view.Write(23 * sizeof(int), dockExcludeSystem);
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or ObjectDisposedException) { }
    }

    public static int ToAbgr(byte r, byte g, byte b, byte a) => (a << 24) | (b << 16) | (g << 8) | r;

    public static bool Inject(string injectorPath, string dllPath) => InjectWithExitCode(injectorPath, dllPath) == 0;

    public static int InjectWithExitCode(string injectorPath, string dllPath)
    {
        Log.Write($"Inject: injector={injectorPath} dll={dllPath}\n");
        var start = new ProcessStartInfo(injectorPath, $"\"{dllPath}\"")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = false,
            RedirectStandardError = false,
        };
        using var process = Process.Start(start);
        if (process is null) return -1;
        // K-02: единый бюджет 110 с (инжектор ждёт ready до 90 с + запас).
        if (!process.WaitForExit(110000)) { process.Kill(); return -1; }
        return process.ExitCode;
    }

        public static (bool ok, int result, string error) InjectSafe()
        {
            Log.Write("InjectSafe called\n");
            if (IsTranslucentTbRunning())
            return (false, 0, "TranslucentTB сейчас запущен. Закройте его перед применением KikiTB, чтобы не было конфликта.");
        if (IsWindhawkTranslucentModEnabled())
            return (false, 0, "В Windhawk включён мод translucent-windows. Отключите его (или Windhawk) перед применением KikiTB, иначе оба будут бороться за панель.");
        var dll = FindFile("KikiTbSvc.dll");
        var inj = FindFile("KikiTbInject.exe");
        if (dll is null || inj is null) return (false, -1, "Не найдены KikiTbSvc.dll / KikiTbInject.exe.");
        // K-06: инжектор различает «уже загружен и жив» (0), «загружен, но сервис мёртв» (5)
        // и реальную ошибку; код 5 — нужен рестарт explorer, повторная инъекция не поможет.
        var exitCode = InjectWithExitCode(inj, dll);
        if (exitCode == 5)
            return (false, -1, "Модуль KikiTB уже загружен в explorer, но сервис не отвечает. Перезапустите explorer (или перезайдите в сеанс) и повторите «Применить к Windows».");
        if (exitCode != 0) return (false, -1, "Инжектор не смог загрузить KikiTbSvc в explorer. Проверьте artifacts\\kikitb.");
        // Дождаться готовности сервиса (до 35 сек).
        for (var i = 0; i < 350; i++)
        {
            try { if (MemoryMappedFile.OpenExisting(SharedName) is not null) return (true, 0, string.Empty); }
            catch { }
            Thread.Sleep(100);
        }
        return (false, -2, "Сервис KikiTB не поднялся за 35 секунд. Панель не изменялась.");
    }
}
