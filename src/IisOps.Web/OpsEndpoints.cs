using System.Security.Claims;
using IisOps.Core;
using IisOps.Data;
using IisOps.Infrastructure;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;

namespace IisOps.Web;

public sealed record OpsRuntime(
    OpsDatabase Database,
    SnapshotCache Cache,
    IisSiteOperations Sites,
    FileLog Log,
    DateTimeOffset StartedAt,
    string Version);

public static class OpsEndpoints
{
    public static WebApplication MapOpsEndpoints(this WebApplication app, OpsRuntime runtime)
    {
        var database = runtime.Database;
        var cache = runtime.Cache;
        var sites = runtime.Sites;
        var log = runtime.Log;

        app.MapGet("/login", () => Results.File(Path.Combine(app.Environment.WebRootPath, "login.html"), "text/html"));
        app.MapPost("/api/login", async (LoginBody body, HttpContext http) =>
        {
            if (!database.TryLogin(body.Email ?? "", body.Password ?? "", out var admin))
            {
                return Results.Json(new { message = "邮箱或密码不对。" }, statusCode: StatusCodes.Status401Unauthorized);
            }

            var claims = new List<Claim>
            {
                new(ClaimTypes.Name, body.Email!.Trim()),
                new(ClaimTypes.Role, admin ? "admin" : "user"),
            };
            await http.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, new ClaimsPrincipal(new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme)));
            return Results.Ok();
        });
        app.MapPost("/api/logout", async (HttpContext http) =>
        {
            await http.SignOutAsync();
            return Results.Ok();
        });
        app.MapGet("/api/deploy-paths", () => Results.Json(database.All().Select(item => new
        {
            site = item.SiteName,
            path = item.SitePath,
            frontend = item.Frontend,
            backend = item.Backend,
        })));
        app.MapGet("/api/deployments", () => Results.Json(database.Recent(200)));
        app.MapGet("/api/deployments/{id:long}/log", (long id) =>
        {
            var text = database.ReadTranscript(id);
            return text is null ? Results.NotFound() : Results.Text(text, "text/plain; charset=utf-8");
        });
        app.MapGet("/api/users", (HttpContext http) =>
        {
            if (!IsAdmin(http))
            {
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            }

            return Results.Json(database.Users().Select(user => new { id = user.Id, email = user.Email, admin = user.IsAdmin }));
        });
        app.MapPost("/api/users", (UserBody body, HttpContext http) =>
        {
            if (!IsAdmin(http))
            {
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            }

            return database.TryCreateUser(body.Email ?? "", body.Password ?? "", body.Admin, out var error)
                ? Results.Ok()
                : Results.Json(new { message = error }, statusCode: StatusCodes.Status400BadRequest);
        });
        app.MapPost("/api/sites/{name}/restart", (string name, HttpContext http) =>
        {
            var change = sites.Restart(name);
            database.Save(new DeploymentNote(name, "restart", sites.RootPath(name) ?? "", "", change.Ok, 0, 0, Actor(http), change.Lines));
            return Results.Json(new { ok = change.Ok, lines = change.Lines });
        });
        app.MapPost("/api/sites/{name}/deploy", async (string name, DeployBody body, HttpContext http, CancellationToken cancellationToken) =>
        {
            var frontend = body.Target?.EqualsIgnoreCase("frontend") == true;
            var destination = sites.DeployPath(name, frontend);
            if (string.IsNullOrWhiteSpace(destination))
            {
                return Results.Json(new { message = "还没有为当前站点目录设置这条部署路径。" }, statusCode: StatusCodes.Status400BadRequest);
            }

            if (string.IsNullOrWhiteSpace(body.Archive))
            {
                return Results.Json(new { message = "需要压缩包路径或 URL。" }, statusCode: StatusCodes.Status400BadRequest);
            }

            var lines = await sites.DeployAsync(new DeployCall(name, body.Archive.Trim(), destination, !frontend, false, null, frontend ? "frontend" : "backend", null, Actor(http)), cancellationToken);
            return Results.Json(new { lines });
        });
        app.MapGet("/api/health", () => Results.Json(new
        {
            version = runtime.Version,
            startedAt = runtime.StartedAt,
        }));
        app.MapGet("/api/status", async (bool? force, CancellationToken cancellationToken) =>
            await ReadStatusAsync(cache, log, force == true, cancellationToken));
        app.MapGet("/api/sites", async (CancellationToken cancellationToken) =>
        {
            var read = await cache.ReadAsync(false, cancellationToken);
            LogRead(log, read);
            if (read.Snapshot is null)
            {
                return Problem(read.Error);
            }

            return Results.Json(new
            {
                stale = read.Stale,
                error = read.Error is null ? null : StatusMapper.ErrorBody(read.Error.Value),
                sites = read.Snapshot.Sites.Select(StatusMapper.One).ToArray(),
            }, StatusMapper.Json);
        });
        app.MapGet("/api/sites/{id:long}", async (long id, CancellationToken cancellationToken) =>
        {
            var read = await cache.ReadAsync(false, cancellationToken);
            LogRead(log, read);
            if (read.Snapshot is null)
            {
                return Problem(read.Error);
            }

            var site = read.Snapshot.Sites.FirstOrDefault(item => item.Id == id);
            if (site is null)
            {
                return Results.Json(new { code = "NotFound", message = "没有这个站点。" }, statusCode: StatusCodes.Status404NotFound);
            }

            return Results.Json(new
            {
                stale = read.Stale,
                error = read.Error is null ? null : StatusMapper.ErrorBody(read.Error.Value),
                site = StatusMapper.One(site),
            }, StatusMapper.Json);
        });
        app.MapGet("/api/app-pools", async (CancellationToken cancellationToken) =>
        {
            var read = await cache.ReadAsync(false, cancellationToken);
            LogRead(log, read);
            if (read.Snapshot is null)
            {
                return Problem(read.Error);
            }

            var document = StatusMapper.Document(read.Snapshot, read.Stale, read.Error);
            return Results.Json(document, StatusMapper.Json);
        });
        return app;
    }

    private static async Task<IResult> ReadStatusAsync(SnapshotCache cache, FileLog log, bool force, CancellationToken cancellationToken)
    {
        var read = await cache.ReadAsync(force, cancellationToken);
        LogRead(log, read);
        if (read.Snapshot is null)
        {
            return Problem(read.Error);
        }

        return Results.Json(StatusMapper.Document(read.Snapshot, read.Stale, read.Error), StatusMapper.Json);
    }

    private static void LogRead(FileLog log, SnapshotRead read)
    {
        if (read.FromCache)
        {
            return;
        }

        if (read.Snapshot is not null)
        {
            SnapshotLog.Write(log, read.Snapshot);
        }

        if (read.Error is IisFailure failure)
        {
            log.Write("Error", "Collection", $"硬性失败 {failure.Code}");
        }
    }

    private static IResult Problem(IisFailure? failure)
    {
        var body = failure ?? IisFailure.For(IisErrorCodes.Unexpected);
        var status = body.ExitCode == IisErrorCodes.AccessDenied
            ? StatusCodes.Status403Forbidden
            : StatusCodes.Status503ServiceUnavailable;
        return Results.Json(StatusMapper.ErrorBody(body), statusCode: status);
    }

    private static bool IsAdmin(HttpContext http) => http.User.IsInRole("admin");

    private static string Actor(HttpContext http) => http.User.Identity?.Name ?? "";
}
