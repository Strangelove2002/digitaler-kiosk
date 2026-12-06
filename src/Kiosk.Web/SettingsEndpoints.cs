using System.Security.Claims;
using Kiosk.Core.Models;
using Kiosk.Data.Services;
using Microsoft.AspNetCore.Http.Features;

namespace Kiosk.Web;

public record ThemeRequest(string? Theme);
public record DisplayNameRequest(string? DisplayName);

/// <summary>Persönliche Einstellungen: Darstellung und Profilbild. Jeder Nutzer ändert nur sein eigenes Konto.</summary>
internal static class SettingsEndpoints
{
    private static int UserId(HttpContext ctx) => int.Parse(ApiEndpoints.ClaimValue(ctx.User, ClaimTypes.NameIdentifier)!);
    private static string Actor(HttpContext ctx) => ApiEndpoints.ClaimValue(ctx.User, ClaimTypes.Name) ?? "";

    private static IResult Fail(string? message, int status = StatusCodes.Status400BadRequest) =>
        Results.Json(new ErrorResponse(message ?? "Das hat leider nicht geklappt."), statusCode: status);

    public static void Map(WebApplication app)
    {
        var g = app.MapGroup("/api").RequireAuthorization();

        g.MapPost("/settings/display-name", async (DisplayNameRequest r, UserService users, HttpContext ctx) =>
        {
            var res = await users.ChangeOwnDisplayNameAsync(UserId(ctx), r.DisplayName);
            return res.Ok ? Results.NoContent() : Fail(res.Error);
        });

        g.MapPost("/settings/theme", async (ThemeRequest r, UserService users, HttpContext ctx) =>
        {
            ThemePreference? theme = (r.Theme ?? "").ToLowerInvariant() switch
            {
                "system" => ThemePreference.System,
                "light" => ThemePreference.Light,
                "dark" => ThemePreference.Dark,
                _ => null
            };
            if (theme is null) return Fail("Unbekannte Darstellung.");
            var res = await users.SetThemeAsync(UserId(ctx), theme.Value);
            return res.Ok ? Results.Ok(new { theme = r.Theme!.ToLowerInvariant() }) : Fail(res.Error);
        });

        // Eigenes Profilbild abrufen (nur angemeldet, nur das eigene)
        g.MapGet("/avatar", async (UserService users, AvatarStore store, HttpContext ctx) =>
        {
            var u = await users.GetAsync(UserId(ctx));
            var path = store.PathFor(u?.AvatarFile);
            if (path is null || !File.Exists(path)) return Results.NotFound();
            return Results.Bytes(await File.ReadAllBytesAsync(path), "image/png");
        });

        // Hochladen oder ersetzen
        g.MapPost("/avatar", async (UserService users, AvatarStore store, HttpContext ctx) =>
        {
            const long limit = AvatarStore.MaxBytes + 64 * 1024;   // Bild + Formular-Overhead
            var sizeFeature = ctx.Features.Get<IHttpMaxRequestBodySizeFeature>();
            if (sizeFeature is { IsReadOnly: false }) sizeFeature.MaxRequestBodySize = limit;
            if (ctx.Request.ContentLength > limit) return Fail("Das Bild ist größer als 2 MB.", StatusCodes.Status413PayloadTooLarge);
            if (!ctx.Request.HasFormContentType) return Fail("Bitte ein Bild auswählen.");

            IFormFile? file;
            try
            {
                var form = await ctx.Request.ReadFormAsync();
                file = form.Files.GetFile("file");
            }
            catch (Exception ex) when (ex is BadHttpRequestException or InvalidDataException or IOException)
            {
                return Fail("Das Bild ist größer als 2 MB.", StatusCodes.Status413PayloadTooLarge);
            }
            if (file is null || file.Length == 0) return Fail("Bitte ein Bild auswählen.");
            if (file.Length > AvatarStore.MaxBytes) return Fail("Das Bild ist größer als 2 MB.", StatusCodes.Status413PayloadTooLarge);

            byte[] data;
            using (var ms = new MemoryStream())
            {
                await file.CopyToAsync(ms);
                data = ms.ToArray();
            }

            var processed = AvatarStore.Process(data);
            if (!processed.Ok) return Fail(processed.Error);

            var id = UserId(ctx);
            var name = await store.SaveAsync(processed.Value!);
            var res = await users.SetAvatarAsync(id, name, Actor(ctx));
            if (!res.Ok)
            {
                store.Delete(name);
                return Fail(res.Error);
            }
            store.Delete(res.Value);   // altes Bild entfernen
            return Results.Ok(ApiEndpoints.Profile((await users.GetAsync(id))!));
        });

        g.MapDelete("/avatar", async (UserService users, AvatarStore store, HttpContext ctx) =>
        {
            var id = UserId(ctx);
            var res = await users.SetAvatarAsync(id, null, Actor(ctx));
            if (!res.Ok) return Fail(res.Error);
            store.Delete(res.Value);
            return Results.Ok(ApiEndpoints.Profile((await users.GetAsync(id))!));
        });
    }
}
