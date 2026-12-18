using System.IO;
using System.Text.Json;

namespace KikiShell.App;

internal enum TaskbarMode { System, Clear, Tint, Blur }
internal enum EditorTheme { Graphite, Light, KikiM3 }
internal sealed record TaskbarProfile(TaskbarMode Mode, double BlurRadius, bool UseSystemInTaskView, bool ShowBorder = true, string? PreviewTint = null, double? PreviewTintOpacity = null, string? PreviewLineColor = null, double? PreviewLineThickness = null)
{
    public static TaskbarProfile Default { get; } = new(TaskbarMode.System, 9, false, true);
    public bool IsValid => Enum.IsDefined(Mode) && double.IsFinite(BlurRadius) && BlurRadius is >= 0 and <= 40
        && IsPreviewColor(PreviewTint) && IsPreviewColor(PreviewLineColor)
        && (PreviewTintOpacity is null or >= 0 and <= 1)
        && (PreviewLineThickness is null or >= 1 and <= 4);

    internal static bool IsPreviewColor(string? text) => text is null ||
        (text.Length == 7 && text[0] == '#' && text.Skip(1).All(Uri.IsHexDigit));
}

public enum VolumeSliderAppearance { M3, Teeth, Ribbon }

internal sealed record EditorSettings(
    TaskbarProfile Taskbar, EditorTheme Theme, string? LogoVariant = null,
    double FlyoutOpacity = 0.94,
    bool MediaFlyout = true, bool LockKeysFlyout = true, bool NextUpFlyout = true, bool VolumeFlyout = true,
    int FlyoutBlurRadius = 9, VolumeSliderAppearance VolumeAppearance = VolumeSliderAppearance.M3,
    TaskbarProfile? LightWindowsProfile = null, TaskbarProfile? DarkWindowsProfile = null, string? WallpaperPreviewPath = null, string MonitorMetric = "RAM", bool MonitorIconEnabled = false,
    bool MonitorWallpaperWidget = false, double MonitorOpacity = .82, bool MonitorCardBlur = true, int MonitorCardBlurRadius = 3, string MonitorTrayPosition = "AfterNetwork",
    bool DockAnimation = false, int DockAnimationType = 0, int DockMaxScale = 120, int DockEffectRadius = 75,
    int DockSpacing = 50, int DockBounceDelay = 500, int DockFocusDuration = 150,
    bool DockDisableVerticalBounce = false, bool DockDisableBounce = false, int DockLerpSpeed = 60,
    bool DockLabelsMode = false, int DockExcludeSystemMode = 0,
    bool FlyoutTintEnabled = true, string? FlyoutTint = null, string[]? FlyoutTintRecent = null)
{
    public int MonitorTrayPositionIndex => MonitorTrayPosition switch { "BeforeLanguage" => 1, "BeforeClock" => 2, "End" => 3, _ => 0 };
    // K-30: вычисляемое, не отдельное состояние — в JSON не пишется.
    [System.Text.Json.Serialization.JsonIgnore]
    public bool FlyoutBackdropBlur => FlyoutBlurRadius > 0;
    public static EditorSettings Default { get; } = new(TaskbarProfile.Default, EditorTheme.Graphite);
    public TaskbarProfile ForWindowsTheme(bool light) => (light ? LightWindowsProfile : DarkWindowsProfile) ?? Taskbar;
    public bool IsValid => Taskbar is { IsValid: true }
        && (LightWindowsProfile is null or { IsValid: true }) && (DarkWindowsProfile is null or { IsValid: true }) && Enum.IsDefined(Theme) && Enum.IsDefined(VolumeAppearance)
        && MonitorMetric is ("RAM" or "CPU" or "GPU") && MonitorOpacity is >= 0 and <= 1 && MonitorCardBlurRadius is >= 0 and <= 40
        && double.IsFinite(FlyoutOpacity) && FlyoutOpacity is >= 0.30 and <= 1.0
        && DockAnimationType is >= 0 and <= 2 && DockMaxScale is >= 101 and <= 220 && DockEffectRadius is >= 1 and <= 300
        && DockSpacing is >= 0 and <= 200 && DockBounceDelay is >= 0 and <= 5000 && DockFocusDuration is >= 50 and <= 1000
        && DockLerpSpeed is >= 0 and <= 60 && DockExcludeSystemMode is >= 0 and <= 2
        && FlyoutBlurRadius is >= 0 and <= 40;
}

internal sealed class ProfileStore(string path)
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    public static ProfileStore Local() => new(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "KikiShell", "editor.json"));

    public EditorSettings Load()
    {
        try
        {
            var settings = JsonSerializer.Deserialize<EditorSettings>(File.ReadAllText(path));
            if (settings is not { IsValid: true }) throw new InvalidDataException("Неподдерживаемый профиль KikiShell.");
            // Профиль без полей KikiMon: конструктор записи даёт им default, а не значения параметров.
            if (settings.MonitorTrayPosition is null) settings = settings with { MonitorTrayPosition = "AfterNetwork", MonitorCardBlur = true };
            return settings.Theme == EditorTheme.KikiM3 ? settings with { Theme = EditorTheme.Light } : settings;
        }
        catch (FileNotFoundException) { return EditorSettings.Default; }
        catch (DirectoryNotFoundException) { return EditorSettings.Default; }
    }

    public void Save(EditorSettings settings)
    {
        if (!settings.IsValid) throw new InvalidDataException("Неподдерживаемый профиль KikiShell.");
        var folder = Path.GetDirectoryName(Path.GetFullPath(path))!;
        Directory.CreateDirectory(folder);
        var temp = Path.Combine(folder, $".{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(settings, Options));
            File.Move(temp, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
    }
}

internal static class TranslucentTbReader
{
    public static string LocalPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Packages",
        "28017CharlesMilette.TranslucentTB_v826wp6bftszj", "RoamingState", "settings.json");

    public static TaskbarProfile Read(string path)
    {
        using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var document = JsonDocument.Parse(stream, new JsonDocumentOptions
        {
            CommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
        });
        var root = document.RootElement;
        var desktop = root.GetProperty("desktop_appearance");
        var mode = desktop.GetProperty("accent").GetString() switch
        {
            "normal" => TaskbarMode.System,
            "clear" => TaskbarMode.Clear,
            "blur" => TaskbarMode.Blur,
            _ => throw new InvalidDataException("Этот режим TranslucentTB пока не переносится."),
        };
        var radius = mode == TaskbarMode.Blur && desktop.TryGetProperty("blur_radius", out var value)
            ? value.GetDouble() : TaskbarProfile.Default.BlurRadius;
        var taskView = false;
        if (root.TryGetProperty("task_view_opened_appearance", out var view)
            && view.TryGetProperty("enabled", out var enabled) && enabled.GetBoolean())
        {
            if (view.GetProperty("accent").GetString() != "normal")
                throw new InvalidDataException("Этот режим представления задач пока не переносится.");
            taskView = true;
        }
        var showLine = !desktop.TryGetProperty("show_line", out var line) || line.GetBoolean();
        var profile = new TaskbarProfile(mode, radius, taskView, showLine);
        if (!profile.IsValid) throw new InvalidDataException("Радиус размытия вне диапазона 0–40.");
        return profile;
    }
}
