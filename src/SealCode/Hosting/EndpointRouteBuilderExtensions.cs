using Abstractions;

using Microsoft.Extensions.Options;

using Models;
using Models.Configuration;

using SealCode.Security;

namespace SealCode.Hosting;

/// <summary>
/// Maps the application's HTTP endpoints.
/// </summary>
internal static class EndpointRouteBuilderExtensions
{
    /// <summary>
    /// Maps the public application endpoints and antiforgery token endpoint.
    /// </summary>
    /// <param name="app">The application whose public HTTP endpoints are mapped.</param>
    public static void MapSealCodeEndpoints(this WebApplication app)
    {
        var applicationVersion = ApplicationVersion.From(typeof(Program).Assembly);
        _ = app.MapGet("/admin/token", (HttpContext context, Microsoft.AspNetCore.Antiforgery.IAntiforgery antiforgery) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            return Results.Json(new
            {
                Token = antiforgery.GetAndStoreTokens(context).RequestToken
            });
        });

        _ = app.MapGet("/languages", (ILanguageValidator validator)
            => Results.Json(validator.Languages));

        _ = app.MapGet("/features", (IOptions<ApplicationConfiguration> settings)
            => Results.Json(new
            {
                settings.Value.CollaborativeUndoEnabled,
                ObserversEnabled = settings.Value.Observers.Enabled,
                MaxYjsMessageBytes = RoomLimits.MaxSignalRMessageBytes,
                settings.Value.Limits
            }));

        _ = app.MapGet("/room/{roomId:ShortGuid}", (RoomId roomId, IRoomRegistry registry, IWebHostEnvironment env, HttpContext context) =>
        {
            if (!registry.TryGetRoom(roomId, out var room))
            {
                return Results.NotFound("Room not found");
            }

            var path = Path.Combine(env.WebRootPath, room.Kind == RoomKind.Whiteboard ? "whiteboard.html" : "room.html");
            StaticAssetCaching.Apply(context.Response, path);
            return Results.File(path, "text/html");
        });

        _ = app.MapGet("/room/{roomId:ShortGuid}/permissions",
            (RoomId roomId, IRoomManager roomManager, IAdminUserManager adminUserManager, HttpContext context) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            // Guests need a normal response when deciding whether to show admin controls.
            var isAdmin = adminUserManager.TryGetAdminUser(out var adminUser);
            var canDelete = isAdmin && roomManager.CanDelete(roomId, adminUser) == true;
            return Results.Json(new { CanDelete = canDelete, CanExportBoardImage = isAdmin });
        });

        _ = app.MapGet("/health", () => Results.Ok("ok"));

        _ = app.MapGet("/watch", (IWebHostEnvironment env, HttpContext context) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            context.Response.Headers["Referrer-Policy"] = "no-referrer";
            return Results.File(Path.Combine(env.WebRootPath, "watch.html"), "text/html");
        });

        _ = app.MapGet("/version", (HttpContext context) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            return Results.Json(applicationVersion);
        });
    }
}
