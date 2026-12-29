using System.Reflection;

namespace NebulaRelay.Studio;

internal static class StudioBuild
{
    public static string Version { get; } = typeof(StudioBuild).Assembly
        .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+', 2)[0]
        ?? typeof(StudioBuild).Assembly.GetName().Version!.ToString();
}
