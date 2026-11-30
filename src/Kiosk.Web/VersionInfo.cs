using System.Reflection;

namespace Kiosk.Web;

/// <summary>
/// Programmversion. Beim Release setzt GitHub sie aus dem Tag (z. B. v1.2.0 → 1.2.0), sonst aus der laufenden Nummer.
/// Lokale Builds heißen „dev“.
/// </summary>
public static class VersionInfo
{
    public static string Current { get; } = Read();

    private static string Read()
    {
        var asm = Assembly.GetEntryAssembly() ?? typeof(VersionInfo).Assembly;
        var info = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (string.IsNullOrWhiteSpace(info)) return "dev";
        var plus = info.IndexOf('+');        // angehängte Commit-Kennung entfernen
        return plus > 0 ? info[..plus] : info;
    }
}
