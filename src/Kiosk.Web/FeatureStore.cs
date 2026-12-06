using System.Text.Json;

namespace Kiosk.Web;

/// <summary>Ein-/Ausschalter für die Social-Funktionen (Datei features.json im Datenordner). Standard: alles an.
/// Ausgeschaltet heißt: für Nutzer unsichtbar und gesperrt – vorhandene Daten bleiben erhalten.</summary>
public sealed record Features(
    bool Ratings = true, bool Wishes = true, bool Gifts = true, bool Birthdays = true, bool Goals = true,
    bool Polls = true, bool Board = true, bool PongBoard = true, bool News = true, bool Profiles = true)
{
    public static readonly (string Key, string Title, string Description)[] Catalog =
    {
        ("ratings", "Bewertungen", "Sterne und Kommentare zu Artikeln"),
        ("wishes", "Wünsche", "Wunschliste mit Likes"),
        ("gifts", "Einen ausgeben", "Etwas für andere kaufen, mit Nachricht"),
        ("birthdays", "Geburtstage", "Hinweis am Geburtstag im Shop und Treffpunkt"),
        ("goals", "Gemeinschaftsziele", "Ziel mit Fortschrittsbalken und Belohnung"),
        ("polls", "Umfragen", "Abstimmungen im Treffpunkt"),
        ("board", "Pinnwand", "Beiträge mit Reaktionen"),
        ("pongBoard", "Pong-Bestenliste", "Ergebnisse eintragen und Bestenliste (Pong selbst bleibt)"),
        ("news", "Neuigkeiten", "Verlauf im Treffpunkt"),
        ("profiles", "Profile & Abzeichen", "Profilseiten mit Abzeichen und Lieblingsprodukt"),
    };
}

public sealed class FeatureStore
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private readonly string _file;
    private readonly object _lock = new();
    private Features? _cache;

    public FeatureStore(string dataFolder) => _file = Path.Combine(dataFolder, "features.json");

    public Features Get()
    {
        lock (_lock)
        {
            if (_cache is not null) return _cache;
            try { _cache = File.Exists(_file) ? JsonSerializer.Deserialize<Features>(File.ReadAllText(_file), Json) ?? new() : new(); }
            catch { _cache = new(); }
            return _cache;
        }
    }

    public void Save(Features f)
    {
        lock (_lock)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
            var tmp = _file + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(f, Json));
            File.Move(tmp, _file, overwrite: true);
            _cache = f;
        }
    }
}

internal static class FeatureGate
{
    public static IResult Off() =>
        Results.Json(new ErrorResponse("Diese Funktion ist zurzeit ausgeschaltet."), statusCode: StatusCodes.Status403Forbidden);

    /// <summary>Endpunkt(e) nur erreichbar, wenn die Funktion eingeschaltet ist.</summary>
    public static TBuilder RequireFeature<TBuilder>(this TBuilder builder, Func<Features, bool> isOn) where TBuilder : IEndpointConventionBuilder =>
        builder.AddEndpointFilter(async (ctx, next) =>
            isOn(ctx.HttpContext.RequestServices.GetRequiredService<FeatureStore>().Get()) ? await next(ctx) : Off());

    /// <summary>Welche Funktion ein Eintrag in den Neuigkeiten braucht, um angezeigt zu werden.</summary>
    public static bool ActivityVisible(Features f, string kind) => kind switch
    {
        "rating" => f.Ratings, "wish" => f.Wishes, "gift" => f.Gifts, "goal" => f.Goals,
        "poll" => f.Polls, "pong" => f.PongBoard, _ => true
    };
}
