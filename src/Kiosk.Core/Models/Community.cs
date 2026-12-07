namespace Kiosk.Core.Models;

/// <summary>Persönliche Nachricht (Glocke): Geschenk erhalten, Wunsch erfüllt, Ziel erreicht …</summary>
public class Notification
{
    public int Id { get; set; }
    public int UserId { get; set; }
    public string Kind { get; set; } = "";
    public string Text { get; set; } = "";
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? ReadAt { get; set; }
}

/// <summary>Eintrag im öffentlichen Verlauf („Neuigkeiten“). Enthält nie Käufe ohne Zustimmung.</summary>
public class Activity
{
    public int Id { get; set; }
    public string Kind { get; set; } = "";
    public string Text { get; set; } = "";
    public int? UserId { get; set; }
    public int? ArticleId { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

/// <summary>Gemeinschaftsziel: X verkaufte Stück (optional einer Kategorie) im Zeitraum → Belohnung.</summary>
public class CommunityGoal
{
    public int Id { get; set; }
    public string Title { get; set; } = "";
    public string Reward { get; set; } = "";
    public int Target { get; set; }
    public int? CategoryId { get; set; }
    public DateTime StartAt { get; set; }
    public DateTime EndAt { get; set; }
    public string CreatedBy { get; set; } = "";
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? ReachedAt { get; set; }
}

public class Poll
{
    public int Id { get; set; }
    public string Question { get; set; } = "";
    public string CreatedBy { get; set; } = "";
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public bool IsClosed { get; set; }
    public List<PollOption> Options { get; set; } = new();
}

public class PollOption
{
    public int Id { get; set; }
    public int PollId { get; set; }
    public string Text { get; set; } = "";
    public int Sort { get; set; }
}

public class PollVote
{
    public int PollId { get; set; }
    public int UserId { get; set; }
    public int OptionId { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

/// <summary>Beitrag auf der Pinnwand.</summary>
public class Post
{
    public int Id { get; set; }
    public int UserId { get; set; }
    public User? User { get; set; }
    public string Text { get; set; } = "";
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public List<PostReaction> Reactions { get; set; } = new();
}

public class PostReaction
{
    public int PostId { get; set; }
    public int UserId { get; set; }
    public string Emoji { get; set; } = "";
}

/// <summary>Freiwillig eingetragenes Pong-Ergebnis für die Bestenliste.</summary>
public class PongResult
{
    public int Id { get; set; }
    public int UserId { get; set; }
    public int Points { get; set; }
    public int CpuPoints { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public bool Won => Points > CpuPoints;
}

/// <summary>Ein als Kiosk-Tablet eingerichtetes Gerät. Das Geräte-Token wird nur als SHA-256 gespeichert.</summary>
public class TabletDevice
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public string TokenHash { get; set; } = "";
    public string CreatedBy { get; set; } = "";
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? LastSeenAt { get; set; }
    public bool Revoked { get; set; }
}
