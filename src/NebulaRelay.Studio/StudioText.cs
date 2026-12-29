using System.Globalization;
using System.Windows;

namespace NebulaRelay.Studio;

internal sealed class StudioText(Application application)
{
    private ResourceDictionary? current;

    public CultureInfo Culture { get; private set; } = CultureInfo.GetCultureInfo("en-US");

    public static ResourceDictionary Load(string language) => new()
    {
        Source = new Uri($"/NebulaRelay.Studio;component/Localization/Strings.{language}.xaml", UriKind.Relative)
    };

    public void SetLanguage(string language)
    {
        var next = Load(language);
        Culture = CultureInfo.GetCultureInfo(language == "es" ? "es-MX" : "en-US");
        CultureInfo.CurrentUICulture = Culture;
        if (current is not null) application.Resources.MergedDictionaries.Remove(current);
        current = next;
        application.Resources.MergedDictionaries.Add(next);
    }

    public string this[string key] => (string)(current?[key] ?? throw new InvalidOperationException(key));
}
