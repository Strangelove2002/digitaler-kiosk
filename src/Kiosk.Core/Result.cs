namespace Kiosk.Core;

/// <summary>Einheitliches Ergebnis für Geschäftsvorgänge: Erfolg oder verständliche Fehlermeldung.</summary>
public record Result(bool Ok, string? Error)
{
    public static Result Success() => new(true, null);
    public static Result Fail(string error) => new(false, error);
}

public record Result<T>(bool Ok, string? Error, T? Value)
{
    public static Result<T> Success(T value) => new(true, null, value);
    public static Result<T> Fail(string error) => new(false, error, default);
}

public class KioskOptions
{
    /// <summary>Wenn false (Standard), sind negative Bestände ausgeschlossen.</summary>
    public bool AllowNegativeStock { get; set; }
}
