using System.Text.Json;
using Kiosk.Data;

namespace Kiosk.Web;

/// <summary>Webserver-Einstellungen, gespeichert in %LOCALAPPDATA%\DigitalerKiosk\settings.json.</summary>
public class ServerSettings
{
    public int Port { get; set; } = 5080;

    /// <summary>false = nur dieser PC (127.0.0.1), true = auch andere Geräte im Netzwerk.</summary>
    public bool LanAccess { get; set; }

    private static string FilePath =>
        Path.Combine(Path.GetDirectoryName(DatabaseBootstrapper.DefaultDbPath())!, "settings.json");

    public static ServerSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<ServerSettings>(File.ReadAllText(FilePath)) ?? new ServerSettings();
        }
        catch { /* defekte Datei: Standardwerte */ }
        return new ServerSettings();
    }

    public void Save() =>
        File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
}
