using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Kiosk.Core;
using SkiaSharp;

namespace Kiosk.Web;

/// <summary>
/// Profilbilder: prüft Dateityp und Inhalt, schneidet quadratisch zu, verkleinert auf 256×256
/// und speichert neu kodiert als PNG (entfernt Metadaten und eingeschleusten Fremdinhalt).
/// Die Dateien liegen außerhalb von wwwroot und werden nur über die angemeldete API ausgeliefert.
/// </summary>
public sealed class AvatarStore
{
    public const long MaxBytes = 2 * 1024 * 1024;
    public const int Size = 256;
    private const int MaxDimension = 8000;   // Schutz vor „Dekompressionsbomben“
    private static readonly Regex SafeName = new("^[a-f0-9]{32}\\.png$", RegexOptions.Compiled);

    public string Folder { get; }

    public AvatarStore(string folder)
    {
        Folder = Path.GetFullPath(folder);
        Directory.CreateDirectory(Folder);
    }

    /// <summary>Erkennt JPG, PNG und WebP an den ersten Bytes (unabhängig von Dateiname und Browser-Angabe).</summary>
    public static bool HasAllowedSignature(ReadOnlySpan<byte> d) =>
        (d.Length >= 3 && d[0] == 0xFF && d[1] == 0xD8 && d[2] == 0xFF) ||                                   // JPG
        (d.Length >= 8 && d[..8].SequenceEqual(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A })) || // PNG
        (d.Length >= 12 && d[..4].SequenceEqual("RIFF"u8) && d[8..12].SequenceEqual("WEBP"u8));              // WebP

    public static Result<byte[]> Process(byte[] data)
    {
        const string invalid = "Die Datei ist kein gültiges JPG-, PNG- oder WebP-Bild.";
        if (data.Length == 0) return Result<byte[]>.Fail("Bitte ein Bild auswählen.");
        if (data.Length > MaxBytes) return Result<byte[]>.Fail("Das Bild ist größer als 2 MB.");
        if (!HasAllowedSignature(data)) return Result<byte[]>.Fail(invalid);

        try
        {
            using var codec = SKCodec.Create(new MemoryStream(data));
            if (codec is null || codec.EncodedFormat is not (SKEncodedImageFormat.Jpeg or SKEncodedImageFormat.Png or SKEncodedImageFormat.Webp))
                return Result<byte[]>.Fail(invalid);

            var info = codec.Info;
            if (info.Width < 16 || info.Height < 16) return Result<byte[]>.Fail("Das Bild ist zu klein (mindestens 16×16 Pixel).");
            if (info.Width > MaxDimension || info.Height > MaxDimension) return Result<byte[]>.Fail("Das Bild ist zu groß (maximal 8000×8000 Pixel).");

            using var bitmap = SKBitmap.Decode(codec);
            if (bitmap is null) return Result<byte[]>.Fail(invalid);

            // Mittig quadratisch zuschneiden
            var side = Math.Min(bitmap.Width, bitmap.Height);
            var src = SKRect.Create((bitmap.Width - side) / 2f, (bitmap.Height - side) / 2f, side, side);

            using var surface = SKSurface.Create(new SKImageInfo(Size, Size, SKColorType.Rgba8888, SKAlphaType.Premul));
            var canvas = surface.Canvas;
            canvas.Clear(SKColors.Transparent);

            // Handyfotos: Ausrichtung aus den EXIF-Daten berücksichtigen
            canvas.Translate(Size / 2f, Size / 2f);
            switch (codec.EncodedOrigin)
            {
                case SKEncodedOrigin.BottomRight: canvas.RotateDegrees(180); break;
                case SKEncodedOrigin.RightTop: canvas.RotateDegrees(90); break;
                case SKEncodedOrigin.LeftBottom: canvas.RotateDegrees(270); break;
            }
            canvas.Translate(-Size / 2f, -Size / 2f);

            using var paint = new SKPaint { FilterQuality = SKFilterQuality.High, IsAntialias = true };
            canvas.DrawBitmap(bitmap, src, new SKRect(0, 0, Size, Size), paint);
            canvas.Flush();

            using var image = surface.Snapshot();
            using var png = image.Encode(SKEncodedImageFormat.Png, 100);
            return png is null ? Result<byte[]>.Fail(invalid) : Result<byte[]>.Success(png.ToArray());
        }
        catch (Exception)
        {
            return Result<byte[]>.Fail(invalid);
        }
    }

    public async Task<string> SaveAsync(byte[] png)
    {
        var name = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant() + ".png";
        await File.WriteAllBytesAsync(Path.Combine(Folder, name), png);
        return name;
    }

    /// <summary>Vollständiger Pfad, aber nur für Namen im erwarteten Format (kein Pfad-Trick möglich).</summary>
    public string? PathFor(string? fileName) =>
        fileName is not null && SafeName.IsMatch(fileName) ? Path.Combine(Folder, fileName) : null;

    public void Delete(string? fileName)
    {
        var path = PathFor(fileName);
        try { if (path is not null && File.Exists(path)) File.Delete(path); }
        catch (IOException) { /* wird beim nächsten Mal erneut versucht; harmlos */ }
    }
}
