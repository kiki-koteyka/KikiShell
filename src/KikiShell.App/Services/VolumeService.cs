using System.Diagnostics;
using NAudio.CoreAudioApi;
using System.Windows.Threading;

namespace KikiShell.App.Services;

internal sealed record VolumeSnapshot(double Master, bool Muted, IReadOnlyList<SessionVolume> Sessions);
internal sealed record SessionVolume(string Id, string Name, double Volume, bool Muted, int ProcessId = 0);

/// <summary>
/// Master volume and per-app sessions over NAudio (MIT). Own implementation —
/// no code shared with FluentFlyout. Poll-based (the native change callbacks
/// moved around across NAudio versions; a light ticker is version-proof).
/// All events marshalled to the UI thread.
/// </summary>
internal sealed class VolumeService : IDisposable
{
    public static VolumeService Instance { get; } = new();

    private MMDeviceEnumerator? _enumerator;
    private MMDevice? _device;
    private AudioSessionManager? _sessions;
    private DispatcherTimer? _ticker;
    private IReadOnlyList<SessionVolume>? _lastSessions;
    private double _master = -1;
    private bool _muted;

    /// <summary>Raised on the UI thread after volume/mute/sessions change.</summary>
    public event Action<VolumeSnapshot>? Updated;

    private Dispatcher? _worker;
    private VolumeSnapshot? _latest;
    private int _generation;
    private bool _starting;
    private bool _disposed;

    public void Start()
    {
        if (_worker is not null || _starting || _disposed) return;
        _starting = true;
        var generation = Interlocked.Increment(ref _generation);
        var ui = Dispatcher.CurrentDispatcher;
        var thread = new Thread(() =>
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            ui.BeginInvoke(() =>
            {
                if (generation != _generation)
                {
                    _starting = false;
                    dispatcher.BeginInvokeShutdown(DispatcherPriority.Normal);
                    return;
                }
                _worker = dispatcher;
                _starting = false;
                dispatcher.BeginInvoke(() =>
                {
                    try
                    {
                        _enumerator = new MMDeviceEnumerator();
                        Tick();
                        _ticker = CreateTicker();
                        _ticker.Start();
                    }
                    catch (Exception ex) { Debug.WriteLine(ex); }
                });
            });
            Dispatcher.Run();
        }) { IsBackground = true, Name = "KikiShell Core Audio" };
        thread.SetApartmentState(ApartmentState.MTA);
        thread.Start();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _starting = false;
        Interlocked.Increment(ref _generation);
        var worker = _worker;
        _worker = null;
        Volatile.Write(ref _latest, null);
        worker?.BeginInvoke(() =>
        {
            _ticker?.Stop();
            _ticker = null;
            DetachDevice();
            _enumerator?.Dispose();
            _enumerator = null;
            worker.BeginInvokeShutdown(DispatcherPriority.Normal);
        });
    }

    private void OnSessionCreated(object sender, AudioSessionControl session)
    {
        _worker?.BeginInvoke(Publish);
    }

    private DispatcherTimer CreateTicker()
    {
        var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(250) };
        timer.Tick += (_, _) => Tick();
        return timer;
    }

    private void Tick()
    {
        EnsureDevice();
        Publish();
    }

    private void EnsureDevice()
    {
        try
        {
            if (_enumerator is not { } enumerator) return;
            var current = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
            if (current is null) return;
            if (_device is not null)
            {
                // устройство по умолчанию могло смениться (наушники/динамики) — переподключаемся
                if (string.Equals(current.ID, _device.ID, StringComparison.OrdinalIgnoreCase))
                {
                    current.Dispose();
                    return;
                }
                DetachDevice();
            }
            _device = current;
            _sessions = current.AudioSessionManager;
            _sessions.OnSessionCreated += OnSessionCreated;
            _lastSessions = null;
        }
        catch { _device = null; _sessions = null; _lastSessions = null; }
    }

    private void DetachDevice()
    {
        if (_sessions is not null)
        {
            _sessions.OnSessionCreated -= OnSessionCreated;
            _sessions = null;
        }
        _device?.Dispose();
        _device = null;
        _lastSessions = null;
    }

    // --- Read ---------------------------------------------------------------

    public VolumeSnapshot? Snapshot(bool refreshSessions = true) => Volatile.Read(ref _latest);

    /// <summary>Свежий снапшот: синхронный Tick на воркере (для показа флайаута без лага).
    /// С таймаутом: застрявший CoreAudio-вызов не заморозит UI-поток — вернём кэш.</summary>
    public VolumeSnapshot? SnapshotLive()
    {
        var worker = _worker;
        if (worker is null || _disposed) return Volatile.Read(ref _latest);
        VolumeSnapshot? fresh = null;
        var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            worker.BeginInvoke(() =>
            {
                try { TickCore(); } finally { done.TrySetResult(true); }
            });
        }
        catch { return Volatile.Read(ref _latest); }
        try { done.Task.Wait(TimeSpan.FromMilliseconds(250)); }
        catch { }
        fresh = Volatile.Read(ref _latest);
        return fresh;
    }

    private void TickCore()
    {
        EnsureDevice();
        // тихая публикация: пишем _latest и уведомляем UI без изменений логики Publish
        Publish();
    }

    private VolumeSnapshot? ReadSnapshot()
    {
        try
        {
            if (_device is not { } device) return null;
            var master = device.AudioEndpointVolume;
            return new VolumeSnapshot(master.MasterVolumeLevelScalar, master.Mute, ReadSessions());
        }
        catch { return null; }
    }

    private SessionVolume[] ReadSessions()
    {
        if (_sessions?.Sessions is not { } collection) return [];
        var list = new List<SessionVolume>();
        for (var i = 0; i < collection.Count; i++)
        foreach (var session in new[] { collection[i] })
        {
            try
            {
                var simple = session.SimpleAudioVolume;
                list.Add(new SessionVolume(
                    session.GetSessionInstanceIdentifier,
                    GetSessionName(session),
                    simple.Volume,
                    simple.Mute, (int)session.GetProcessID));
            }
            catch { }
        }
        return list.OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private static string GetSessionName(AudioSessionControl session)
    {
        try
        {
            var pid = (int)session.GetProcessID;
            if (pid > 0)
            {
                using var process = Process.GetProcessById(pid);
                return string.IsNullOrWhiteSpace(process.ProcessName) ? "Приложение" : process.ProcessName;
            }
        }
        catch { }
        return "Приложение";
    }

    // --- Write --------------------------------------------------------------

    public void SetMaster(double value) => _worker?.BeginInvoke(() => SetMasterCore(value));

    private void SetMasterCore(double value)
    {
        try { if (_device is { } d) d.AudioEndpointVolume.MasterVolumeLevelScalar = (float)Math.Clamp(value, 0, 1); } catch { }
    }

    public void ToggleMute() => _worker?.BeginInvoke(() => ToggleMuteCore());

    private void ToggleMuteCore()
    {
        try { if (_device is { } d) d.AudioEndpointVolume.Mute = !d.AudioEndpointVolume.Mute; } catch { }
    }

    public void SetSession(string id, double value) => _worker?.BeginInvoke(() => SetSessionCore(id, value));

    private void SetSessionCore(string id, double value)
    {
        var session = FindSession(id);
        if (session is null) return;
        try { session.SimpleAudioVolume.Volume = (float)Math.Clamp(value, 0, 1); } catch { }
    }

    public void ToggleSessionMute(string id) => _worker?.BeginInvoke(() => ToggleSessionMuteCore(id));

    private void ToggleSessionMuteCore(string id)
    {
        var session = FindSession(id);
        if (session is null) return;
        try { session.SimpleAudioVolume.Mute = !session.SimpleAudioVolume.Mute; } catch { }
    }

    private AudioSessionControl? FindSession(string id)
    {
        if (_sessions?.Sessions is not { } collection) return null;
        for (var i = 0; i < collection.Count; i++)
        foreach (var session in new[] { collection[i] })
        {
            try { if (session.GetSessionInstanceIdentifier == id) return session; }
            catch { }
        }
        return null;
    }

    // --- Publish ------------------------------------------------------------

    private void Publish()
    {
        var snapshot = ReadSnapshot();
        if (snapshot is not { } snap)
        {
            // устройство сдохло или отсоединено: отцепляемся — следующий тик переподключится
            if (_device is not null) DetachDevice();
            return;
        }
        // Only re-notify the UI when something actually changed (the ticker runs often).
        if (_lastSessions is { } previous && snap.Sessions.Count == previous.Count
            && snap.Sessions.Zip(previous).All(p => p.First.Id == p.Second.Id && p.First.Name == p.Second.Name && Math.Abs(p.First.Volume - p.Second.Volume) < 0.005 && p.First.Muted == p.Second.Muted)
            && Math.Abs(_master - snap.Master) < 0.005 && _muted == snap.Muted)
        {
            _lastSessions = snap.Sessions;
            return;
        }
        _master = snap.Master;
        _muted = snap.Muted;
        _lastSessions = snap.Sessions;
        // Кэш пишется сразу на воркере: даже если UI-маршал не успеет (shutdown,
        // повторный Start) — следующий показ флайаута возьмёт свежие данные.
        Volatile.Write(ref _latest, snap);
        if (_disposed) return;
        var generation = Volatile.Read(ref _generation);
        var app = System.Windows.Application.Current;
        if (app is null || app.Dispatcher.HasShutdownStarted) return;
        app.Dispatcher.BeginInvoke(() =>
        {
            if (generation != _generation || _disposed) return;
            Updated?.Invoke(snap);
        });
    }
}
