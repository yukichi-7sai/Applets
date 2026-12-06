using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using AppDock.SDK;

namespace at365.Frame;

internal static class AppletText
{
    private static ILocalizationService? service;
    private static readonly Lazy<Dictionary<string, string>> Japanese = new(() => {
        using var stream = typeof(AppletText).Assembly.GetManifestResourceStream("Frame.ja.json")!;
        return JsonSerializer.Deserialize<Dictionary<string, string>>(stream)!;
    });

    internal static void Use(ILocalizationService? value) => Volatile.Write(ref service, value);

    internal static string Text(string key, params (string Name, object? Value)[] variables)
    {
        var values = variables.Length == 0 ? null : variables.ToDictionary(pair => pair.Name, pair => pair.Value);
        var translated = Volatile.Read(ref service)?.Text(key, values);
        if (translated is not null && translated != key) return translated;
        // The WinForms engine can report diagnostics before activation and in standalone probes.
        var template = Japanese.Value.GetValueOrDefault(key, key);
        return values is null ? template : Regex.Replace(template, "{{([^{}]+)}}", match =>
            values.TryGetValue(match.Groups[1].Value, out var value)
                ? Convert.ToString(value, CultureInfo.InvariantCulture) ?? match.Value
                : match.Value);
    }
}
