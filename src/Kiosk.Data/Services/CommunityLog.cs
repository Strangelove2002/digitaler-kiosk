using Kiosk.Core.Models;

namespace Kiosk.Data.Services;

/// <summary>Hilfen für Neuigkeiten (öffentlich) und persönliche Nachrichten. Gespeichert wird mit dem nächsten SaveChanges.</summary>
public static class CommunityLog
{
    public static void Activity(KioskDbContext db, string kind, string text, int? userId = null, int? articleId = null) =>
        db.Activities.Add(new Activity { Kind = kind, Text = Cut(text, 300), UserId = userId, ArticleId = articleId });

    public static void Notify(KioskDbContext db, int userId, string kind, string text) =>
        db.Notifications.Add(new Notification { UserId = userId, Kind = kind, Text = Cut(text, 300) });

    private static string Cut(string s, int max) => s.Length <= max ? s : s[..(max - 1)] + "…";

    public static string Stars(int n) => new string('★', n) + new string('☆', 5 - n);
}
