using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace KikiShell.App.Updates;

internal sealed record ReleaseInfo(Version Version, Uri Page, string Notes, bool HasPackage);

internal static partial class ReleaseChecker
{
    private static readonly HttpClient Client = new() { Timeout = TimeSpan.FromSeconds(10) };
    private const string PackageName = "KikiShell-win-x64.zip";

    public static async Task<ReleaseInfo?> CheckAsync(string repository, Version current, CancellationToken cancellationToken)
    {
        if (!RepositoryName().IsMatch(repository)) throw new ArgumentException("Укажите репозиторий в формате владелец/имя.");
        using var request = new HttpRequestMessage(HttpMethod.Get, $"https://api.github.com/repos/{repository}/releases/latest");
        request.Headers.UserAgent.ParseAdd("KikiShell-UpdateChecker");
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        using var response = await Client.SendAsync(request, cancellationToken);
        response.EnsureSuccessStatusCode();
        return Parse(await response.Content.ReadAsStringAsync(cancellationToken), repository, current);
    }

    public static ReleaseInfo? Parse(string json, string repository, Version current)
    {
        if (!RepositoryName().IsMatch(repository)) throw new ArgumentException("Некорректный репозиторий.", nameof(repository));
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (!root.TryGetProperty("tag_name", out var tagNode) || tagNode.ValueKind != JsonValueKind.String)
            throw new InvalidDataException("В ответе GitHub нет тега релиза.");
        if (Flag(root, "draft") || Flag(root, "prerelease")) return null;
        var tag = tagNode.GetString()!;
        var number = tag.StartsWith('v') || tag.StartsWith('V') ? tag[1..] : tag;
        if (!StableVersion().IsMatch(number) || !Version.TryParse(number, out var latest) || latest <= current) return null;
        var page = new Uri($"https://github.com/{repository}/releases/tag/{Uri.EscapeDataString(tag)}");
        var notes = root.TryGetProperty("body", out var body) && body.ValueKind == JsonValueKind.String ? body.GetString()! : "";
        var hasPackage = root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array
            && assets.EnumerateArray().Any(asset => asset.ValueKind == JsonValueKind.Object
                && asset.TryGetProperty("name", out var name) && name.ValueKind == JsonValueKind.String && name.GetString() == PackageName);
        return new(latest, page, notes, hasPackage);
    }

    private static bool Flag(JsonElement root, string name) => root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;

    [GeneratedRegex(@"\A[A-Za-z0-9][A-Za-z0-9-]{0,38}/[A-Za-z0-9_][A-Za-z0-9_.-]{0,99}\z")]
    private static partial Regex RepositoryName();

    [GeneratedRegex(@"\A[0-9]+\.[0-9]+\.[0-9]+\z")]
    private static partial Regex StableVersion();
}
