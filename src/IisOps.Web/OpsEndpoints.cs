using System.Security.Claims;
using System.Text.Json;
using IisOps.Core;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.SignalR;

namespace IisOps.Web;

public sealed record OpsRuntime(
    IisService Service,
    UploadStore Uploads,
    FileLog Log,
    DateTimeOffset StartedAt,
    string Version);

public static class OpsEndpoints
{
    private const string Ndjson = "application/x-ndjson";

    public static WebApplication MapOpsEndpoints(this WebApplication app, OpsRuntime runtime)
    {
        var service = runtime.Service;
        var uploads = runtime.Uploads;
        var log = runtime.Log;

        app.Use(async (context, next) =>
        {
            try
            {
                await next();
            }
            catch (ServiceUnavailableException ex) when (!context.Response.HasStarted)
            {
                log.Write("Error", "Service", ex.InnerException?.GetType().Name ?? "ServiceUnavailable");
                await Results.Json(StatusMapper.ErrorBody(IisFailure.For(IisErrorCodes.ServiceUnavailable)), statusCode: StatusCodes.Status503ServiceUnavailable).ExecuteAsync(context);
            }
            catch (HubException ex) when (!context.Response.HasStarted)
            {
                log.Write("Error", "Service", "服务端方法失败");
                log.WriteException(ex);
                await Results.Json(StatusMapper.ErrorBody(IisFailure.For(IisErrorCodes.Unexpected)), statusCode: StatusCodes.Status500InternalServerError).ExecuteAsync(context);
            }
        });

        app.MapGet("/login", () => Results.File(Path.Combine(app.Environment.WebRootPath, "login.html"), "text/html"));
        app.MapPost("/api/login", async (LoginBody body, HttpContext http, CancellationToken ct) =>
        {
            var result = await service.LoginAsync(body.Email ?? "", body.Password ?? "", ct);
            if (!result.Ok)
            {
                var code = result.Code ?? "auth.invalid";
                return Results.Json(new { code, message = Copy.Zh(code) }, statusCode: StatusCodes.Status401Unauthorized);
            }

            var claims = new List<Claim>
            {
                new(ClaimTypes.Name, body.Email!.Trim()),
                new(ClaimTypes.Role, result.Admin ? "admin" : "user"),
            };
            await http.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, new ClaimsPrincipal(new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme)));
            return Results.Json(new { language = result.Language, timeZone = result.TimeZone, admin = result.Admin });
        });
        app.MapPost("/api/logout", async (HttpContext http) =>
        {
            await http.SignOutAsync();
            return Results.Ok();
        });
        app.MapGet("/api/deploy-paths", async (bool? full, long? since, CancellationToken ct) =>
        {
            var complete = full == true || since is null;
            var feed = await service.ReadDeployPathsAsync(complete, since ?? 0, ct);
            return Results.Json(new
            {
                revision = feed.Revision,
                full = feed.Full,
                defaults = feed.Full
                    ? DeployTargetRules.Defaults(null, null).Select(target => new { name = target.Name, path = target.Path, restart = target.Restart, sort = target.Sort })
                    : null,
                sites = feed.Sites.Select(row => new
                {
                    siteId = row.Group.SiteId,
                    site = row.Group.Site,
                    change = row.Change,
                    paths = row.Group.Paths.Select(item => new
                    {
                        id = item.Id,
                        name = item.Name,
                        path = item.Path,
                        restart = item.Restart,
                        sort = item.Sort,
                        versionRule = item.VersionRule,
                    }),
                }),
            });
        });
        app.MapGet("/api/deployments/latest", async (long? siteId, CancellationToken ct) =>
        {
            var row = await service.LatestDeploymentAsync(siteId ?? 0, ct);
            if (row is null)
            {
                return Results.NotFound();
            }

            return Results.Json(new
            {
                id = row.Id.ToString(),
                archive = row.Archive,
                siteName = row.SiteName,
                target = row.Target,
                succeeded = row.Succeeded,
                createdAt = row.CreatedAt,
            });
        });
        app.MapGet("/api/deployments", async (int? skip, int? take, CancellationToken ct) =>
        {
            var page = await service.DeploymentsAsync(skip ?? 0, take ?? 20, ct);
            return Results.Json(new
            {
                total = page.Total,
                maxId = page.MaxId.ToString(),
                items = page.Items.Select(item => new
                {
                    id = item.Id.ToString(),
                    actor = item.Actor,
                    terminal = item.Terminal,
                    siteId = item.SiteId,
                    siteName = item.SiteName,
                    target = item.Target,
                    destination = item.Destination,
                    archive = item.Archive,
                    succeeded = item.Succeeded,
                    fileCount = item.FileCount,
                    seconds = item.Seconds,
                    createdAt = item.CreatedAt,
                    package = PackageFiles.State(item.Archive),
                    retainUntil = PackageFiles.RetainUntil(item.Archive, uploads.Retention),
                }),
            });
        });
        app.MapGet("/api/self", async (CancellationToken ct) =>
        {
            var read = await service.SnapshotAsync(false, null, ct);
            var name = read.Snapshot?.Sites.FirstOrDefault(SelfSite.Is)?.Name;
            return Results.Json(new { name });
        });
        app.MapPost("/api/deployments/{id:long}/redeploy", async (long id, HttpContext http, CancellationToken ct) =>
        {
            var change = await service.RedeployAsync(id, Actor(http), TerminalOf(http), CancellationToken.None);
            return Results.Json(new { ok = change.Ok, lines = change.Lines });
        });
        app.MapGet("/api/deployments/{id:long}/log", async (long id, CancellationToken ct) =>
        {
            var text = await service.TranscriptAsync(id, ct);
            return text is null ? Results.NotFound() : Results.Text(text, "text/plain; charset=utf-8");
        });
        app.MapGet("/api/users", async (HttpContext http, CancellationToken ct) =>
        {
            if (!IsAdmin(http))
            {
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            }

            return Results.Json((await service.UsersAsync(ct)).Select(UserJson));
        });
        app.MapGet("/api/me", async (HttpContext http, CancellationToken ct) =>
        {
            var email = Actor(http);
            var users = await service.UsersAsync(ct);
            var me = users.FirstOrDefault(user => user.Email.Equals(email, StringComparison.OrdinalIgnoreCase));
            if (me is null || me.Disabled)
            {
                return Results.Unauthorized();
            }

            return Results.Json(UserJson(me));
        });
        app.MapPut("/api/me", async (PreferenceBody body, HttpContext http, CancellationToken ct) =>
        {
            var saved = await service.SetPreferencesAsync(Actor(http), body.Language, body.TimeZone, ct);
            return Mutation(saved);
        });
        app.MapPost("/api/users", async (UserBody body, HttpContext http, CancellationToken ct) =>
        {
            if (!IsAdmin(http))
            {
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            }

            var result = await service.CreateUserAsync(body.Email ?? "", body.Password ?? "", body.Admin, Actor(http), ct);
            return result.Ok
                ? Results.Ok()
                : Results.Json(new { code = result.Code, message = result.Error }, statusCode: StatusCodes.Status400BadRequest);
        });
        app.MapPost("/api/users/{id:long}/password", async (long id, PasswordBody body, HttpContext http, CancellationToken ct) =>
        {
            var users = await service.UsersAsync(ct);
            var mine = users.FirstOrDefault(user => user.Id == id);
            var self = mine is not null && mine.Email.Equals(Actor(http), StringComparison.OrdinalIgnoreCase);
            if (!IsAdmin(http) && !self)
            {
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            }

            return Mutation(await service.SetPasswordAsync(id, body.Password ?? "", Actor(http), ct));
        });
        app.MapPost("/api/users/{id:long}", async (long id, UserChangeBody body, HttpContext http, CancellationToken ct) =>
        {
            if (!IsAdmin(http))
            {
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            }

            var kind = body.Admin is not null ? "admin" : "disabled";
            var value = body.Admin ?? body.Disabled ?? false;
            return Mutation(await service.UpdateUserAsync(id, kind, value, Actor(http), ct));
        });
        app.MapDelete("/api/users/{id:long}", async (long id, HttpContext http, CancellationToken ct) =>
        {
            if (!IsAdmin(http))
            {
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            }

            return Mutation(await service.DeleteUserAsync(id, Actor(http), ct));
        });

        foreach (var action in new[] { "start", "stop", "restart" })
        {
            app.MapPost($"/api/sites/{{name}}/{action}", async (string name, HttpContext http) =>
            {
                var change = await service.ChangeAsync(action, name, Actor(http), TerminalOf(http), CancellationToken.None);
                return Results.Json(new { ok = change.Ok, lines = change.Lines });
            });
        }

        app.MapGet("/api/sites/{name}/resolve", async (string name, CancellationToken ct) =>
            Results.Json(new { site = await service.ResolveSiteAsync(name, ct) }));
        app.MapGet("/api/sites/{name}/inspect", async (string name, CancellationToken ct) =>
            Results.Json(new { lines = await service.InspectAsync(name, ct) }));
        app.MapGet("/api/sites/{name}/root", async (string name, CancellationToken ct) =>
            Results.Json(new { path = await service.RootPathAsync(name, ct) }));
        app.MapGet("/api/site-names", async (CancellationToken ct) => Results.Json(await service.SiteNamesAsync(ct)));
        app.MapGet("/api/sites/{name}/deploy-path", async (string name, bool? frontend, CancellationToken ct) =>
            Results.Json(new { path = await service.DeployPathAsync(name, frontend == true, ct) }));
        app.MapGet("/api/sites/{name}/id", async (string name, CancellationToken ct) =>
            Results.Json(new { id = await service.SiteIdAsync(name, ct) }));
        app.MapGet("/api/sites/{siteId:long}/targets", async (long siteId, CancellationToken ct) =>
            Results.Json((await service.TargetsAsync(siteId, ct)).Select(target => new { id = target.Id, name = target.Name, path = target.Path, restart = target.Restart, sort = target.Sort, versionRule = target.VersionRule })));
        app.MapPost("/api/sites/{siteId:long}/targets", async (long siteId, TargetBody body, HttpContext http, CancellationToken ct) =>
            TargetResult(await service.SaveTargetAsync(siteId, new DeployTarget(body.Name ?? "", body.Path, body.Restart, body.Sort, 0, body.VersionRule), Actor(http), ct)));
        app.MapPut("/api/targets/sort", async (TargetOrder[] body, HttpContext http, CancellationToken ct) =>
        {
            var error = await service.ReorderTargetsAsync(body, Actor(http), ct);
            return error is null
                ? Results.Ok()
                : Results.Json(new { message = error }, statusCode: StatusCodes.Status400BadRequest);
        });
        app.MapPut("/api/targets/{id:long}", async (long id, TargetBody body, HttpContext http, CancellationToken ct) =>
            TargetResult(await service.SaveTargetAsync(0, new DeployTarget(body.Name ?? "", body.Path, body.Restart, body.Sort, id, body.VersionRule), Actor(http), ct)));
        app.MapDelete("/api/targets/{id:long}", async (long id, HttpContext http, CancellationToken ct) =>
            await service.DeleteTargetAsync(id, Actor(http), ct)
                ? Results.Ok()
                : Results.Json(new { message = "没有这条部署项。" }, statusCode: StatusCodes.Status404NotFound));
        app.MapPut("/api/sites/{name}/deploy-path", async (string name, DeployPathBody body, HttpContext http, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(body.Path))
            {
                return Results.Json(new { message = "需要目录。" }, statusCode: StatusCodes.Status400BadRequest);
            }

            await service.SetDeployPathAsync(name, body.Frontend, body.Path.Trim(), Actor(http), ct);
            return Results.Ok();
        });

        app.MapPost("/api/uploads/batch", () => Results.Json(new { id = uploads.NewBatch().ToString() }));
        app.MapPost("/api/uploads", (UploadBody body, HttpContext http) =>
        {
            var ticket = uploads.Create(body.FileName, body.Size, Actor(http), body.BatchId, body.Path, out var error);
            return error is null
                ? Results.Json(ticket, StatusMapper.Json)
                : Results.Json(new { message = error }, statusCode: StatusCodes.Status400BadRequest);
        });
        app.MapPut("/api/uploads/{id}/chunks/{index:int}", async (string id, int index, HttpContext http, CancellationToken ct) =>
        {
            if (http.Request.ContentLength > uploads.ChunkBytes)
            {
                return Results.Json(new { message = "切片超过上限。" }, statusCode: StatusCodes.Status413PayloadTooLarge);
            }

            var error = await uploads.WriteChunkAsync(id, index, http.Request.Body, ct);
            return error is null ? Results.Ok() : Results.Json(new { message = error }, statusCode: StatusCodes.Status400BadRequest);
        });
        app.MapPost("/api/uploads/{id}/complete", (string id) =>
        {
            var path = uploads.Complete(id, out var error);
            return path is null
                ? Results.Json(new { message = error }, statusCode: StatusCodes.Status400BadRequest)
                : Results.Json(new { id });
        });

        app.MapPost("/api/sites/{name}/deploy", async (string name, DeployBody body, HttpContext http, CancellationToken ct) =>
        {
            var target = body.Target?.Trim().ToLowerInvariant() switch
            {
                "frontend" => "frontend",
                "path" => "path",
                _ => "backend",
            };
            if (target == "path" && (!IsAdmin(http) || string.IsNullOrWhiteSpace(body.Destination)))
            {
                return Results.Json(new { message = "指定部署目录需要管理员帐号。" }, statusCode: StatusCodes.Status403Forbidden);
            }

            string archive = "";
            IReadOnlyList<DeployFile>? files = null;
            if (body.Files is { Length: > 0 })
            {
                var staged = new List<DeployFile>();
                foreach (var item in body.Files)
                {
                    var relative = DeployFiles.SafeRelative(item.Path);
                    var source = string.IsNullOrWhiteSpace(item.UploadId) ? null : uploads.ArchivePath(item.UploadId.Trim());
                    if (relative is null || source is null)
                    {
                        return Results.Json(new { message = "有文件还没有上传完成，或路径不能用。" }, statusCode: StatusCodes.Status400BadRequest);
                    }

                    staged.Add(new DeployFile(relative, source));
                }

                files = staged;
            }
            else if (!string.IsNullOrWhiteSpace(body.UploadId))
            {
                var uploaded = uploads.ArchivePath(body.UploadId.Trim());
                if (uploaded is null)
                {
                    return Results.Json(new { message = "上传的压缩包不存在或还没有合并。" }, statusCode: StatusCodes.Status400BadRequest);
                }

                archive = uploaded;
            }
            else if (!string.IsNullOrWhiteSpace(body.Archive))
            {
                archive = body.Archive.Trim();
            }
            else
            {
                return Results.Json(new { message = "需要上传文件，或填写压缩包路径、URL。" }, statusCode: StatusCodes.Status400BadRequest);
            }

            long.TryParse(body.DeploymentId, out var deploymentId);
            var request = new DeployRequest(name, archive, body.Target, target == "path" ? body.Destination!.Trim() : null, body.WarnDll, Actor(http), TerminalOf(http), files, deploymentId);
            var events = service.DeployAsync(request, ct);
            if (http.Request.Headers.Accept.ToString().Contains(Ndjson, StringComparison.OrdinalIgnoreCase))
            {
                await StreamAsync(http, events, ct);
                return Results.Empty;
            }

            var lines = new List<string>();
            await foreach (var item in events)
            {
                if (item.Replace && lines.Count > 0)
                {
                    lines[^1] = item.Line;
                }
                else
                {
                    lines.Add(item.Line);
                }
            }

            return Results.Json(new { lines });
        });

        app.MapGet("/api/health", () => Results.Json(new
        {
            version = runtime.Version,
            startedAt = runtime.StartedAt,
            service = service.Client.Connected,
        }));
        app.MapGet("/api/service", async (CancellationToken ct) =>
        {
            var info = await service.HelloAsync(ct);
            return Results.Json(new
            {
                web = runtime.Version,
                service = info.Version,
                machineName = info.MachineName,
                startedAt = info.StartedAt,
                chunkBytes = uploads.ChunkBytes,
            });
        });
        app.MapGet("/api/snapshot", async (bool? force, double? maxAge, CancellationToken ct) =>
            Results.Json(await service.SnapshotAsync(force == true, maxAge, ct), StatusMapper.Json));
        // full=true 返回整份缓存。since 只返回修订号更大的站点。两者都不传时返回整份，避免旧页面把增量误当成全量。
        // force 不再触发 IIS 采集，只是整份缓存的别名。
        app.MapGet("/api/status", async (bool? full, bool? force, long? since, CancellationToken ct) =>
        {
            var complete = full == true || force == true || since is null;
            var feed = await service.ReadStatusAsync(complete, since ?? 0, ct);
            return feed.Ready
                ? Results.Json(StatusMapper.FromFeed(feed), StatusMapper.Json)
                : Problem(feed.Error);
        });
        app.MapGet("/api/sites", async (CancellationToken ct) =>
        {
            var read = await service.SnapshotAsync(false, null, ct);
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
        app.MapGet("/api/sites/{id:long}", async (long id, CancellationToken ct) =>
        {
            var read = await service.SnapshotAsync(false, null, ct);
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
        app.MapGet("/api/app-pools", async (CancellationToken ct) =>
        {
            var read = await service.SnapshotAsync(false, null, ct);
            return read.Snapshot is null
                ? Problem(read.Error)
                : Results.Json(StatusMapper.Document(read.Snapshot, read.Stale, read.Error), StatusMapper.Json);
        });
        app.MapGet("/api/deployments/{id:long}/package", async (long id, CancellationToken ct) =>
        {
            var row = await service.FindDeploymentAsync(id, ct);
            return row is null ? Results.NotFound() : PackageFiles.Download(row);
        });
        app.MapGet("/api/keepalive", async (bool? full, long? since, CancellationToken ct) =>
        {
            var complete = full == true || since is null;
            return Results.Json(await service.ReadKeepaliveAsync(complete, since ?? 0, ct));
        });
        app.MapPost("/api/keepalive/enabled", async (ToggleBody body, HttpContext http, CancellationToken ct) =>
        {
            if (!IsAdmin(http))
            {
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            }

            await service.KeepaliveSetEnabledAsync(body.Enabled, ct);
            return Results.Ok();
        });
        app.MapPut("/api/keepalive/paths", async (PathBody body, HttpContext http, CancellationToken ct) =>
        {
            if (!IsAdmin(http))
            {
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            }

            var code = await service.KeepaliveSetPathsAsync(body.Paths ?? [], ct);
            return code is null ? Results.Ok() : Results.Json(new { code, message = Copy.Zh(code) }, statusCode: StatusCodes.Status400BadRequest);
        });
        app.MapPost("/api/keepalive/interval", async (IntervalBody body, HttpContext http, CancellationToken ct) =>
        {
            if (!IsAdmin(http))
            {
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            }

            var code = await service.KeepaliveSetIntervalAsync(body.SiteId, body.AppPath ?? "/", body.Seconds, ct);
            return code is null ? Results.Ok() : Results.Json(new { code, message = Copy.Zh(code) }, statusCode: StatusCodes.Status400BadRequest);
        });
        app.MapPost("/api/keepalive/probe", async (KeepaliveTargetBody body, HttpContext http, CancellationToken ct) =>
        {
            if (!IsAdmin(http))
            {
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            }

            await service.KeepaliveProbeAsync(body.SiteId, body.AppPath ?? "/", ct);
            return Results.Ok();
        });
        app.MapPost("/api/keepalive/reidentify", async (KeepaliveTargetBody body, HttpContext http, CancellationToken ct) =>
        {
            if (!IsAdmin(http))
            {
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            }

            await service.KeepaliveReidentifyAsync(body.SiteId, body.AppPath ?? "/", ct);
            return Results.Ok();
        });
        app.MapGet("/api/languages", (LanguageStore languages) => Results.Json(languages.Installed()));
        app.MapGet("/api/languages/template", (LanguageStore languages) =>
        {
            var english = languages.English();
            var chinese = ReadFlat(languages.Read("zh"));
            var strings = english.ToDictionary(
                item => item.Key,
                item => new { zh = chinese.GetValueOrDefault(item.Key), en = item.Value, text = "" },
                StringComparer.Ordinal);
            return Results.Json(new { code = "", name = "", strings });
        });
        app.MapGet("/api/languages/{code}", (string code, LanguageStore languages) =>
        {
            var text = languages.Read(code);
            return text is null ? Results.NotFound() : Results.Text(text, "application/json; charset=utf-8");
        });
        app.MapPost("/api/languages", async (HttpContext http, LanguageStore languages, CancellationToken ct) =>
        {
            if (!IsAdmin(http))
            {
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            }

            using var reader = new StreamReader(http.Request.Body);
            var json = await reader.ReadToEndAsync(ct);
            if (!LanguagePack.TryRead(json, languages.English(), out var document, out var error) || document is null)
            {
                var code = error ?? "language.file";
                return Results.Json(new { code, message = Copy.Zh(code) }, statusCode: StatusCodes.Status400BadRequest);
            }

            languages.Save(document);
            return Results.Json(new { code = document.Code, name = document.Name, missing = document.Missing });
        });
        app.MapDelete("/api/languages/{code}", (string code, HttpContext http, LanguageStore languages) =>
        {
            if (!IsAdmin(http))
            {
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            }

            return languages.Delete(code) ? Results.Ok() : Results.NotFound();
        });
        return app;
    }

    private static async Task StreamAsync(HttpContext http, IAsyncEnumerable<DeployEvent> events, CancellationToken ct)
    {
        http.Features.Get<IHttpResponseBodyFeature>()?.DisableBuffering();
        http.Response.ContentType = Ndjson + "; charset=utf-8";
        http.Response.Headers.CacheControl = "no-cache";
        await http.Response.StartAsync(ct);
        try
        {
            await foreach (var item in events.WithCancellation(ct))
            {
                await WriteLineAsync(http, item, ct);
            }
        }
        catch (Exception ex) when (ex is ServiceUnavailableException or HubException)
        {
            await WriteLineAsync(http, new DeployEvent(IisFailure.For(IisErrorCodes.ServiceUnavailable).Message, false), ct);
        }
    }

    private static async Task WriteLineAsync(HttpContext http, DeployEvent item, CancellationToken ct)
    {
        await JsonSerializer.SerializeAsync(http.Response.Body, item, StatusMapper.Json, ct);
        await http.Response.Body.WriteAsync("\n"u8.ToArray(), ct);
        await http.Response.Body.FlushAsync(ct);
    }

    private static IResult Problem(IisFailure? failure)
    {
        var body = failure ?? IisFailure.For(IisErrorCodes.Unexpected);
        var status = body.ExitCode == IisErrorCodes.AccessDenied
            ? StatusCodes.Status403Forbidden
            : StatusCodes.Status503ServiceUnavailable;
        return Results.Json(StatusMapper.ErrorBody(body), statusCode: status);
    }

    private static IResult TargetResult(TargetSave saved) =>
        saved.Error is null
            ? Results.Json(new { id = saved.Id })
            : Results.Json(new { message = saved.Error }, statusCode: StatusCodes.Status400BadRequest);


    private static bool IsAdmin(HttpContext http) => http.User.IsInRole("admin");

    private static IResult Mutation(UserMutation saved) =>
        saved.Ok ? Results.Ok() : Results.Json(new { code = saved.Code, message = Copy.Zh(saved.Code) }, statusCode: StatusCodes.Status400BadRequest);

    private static object UserJson(UserRow user) => new
    {
        id = user.Id,
        email = user.Email,
        admin = user.Admin,
        builtIn = user.BuiltIn,
        disabled = user.Disabled,
        createdBy = user.CreatedBy,
        createdAt = user.CreatedAt,
        modifiedBy = user.ModifiedBy,
        modifiedAt = user.ModifiedAt,
        language = user.Language,
        timeZone = user.TimeZone,
    };

    private static Dictionary<string, string> ReadFlat(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return new Dictionary<string, string>();
        }

        using var document = JsonDocument.Parse(json);
        var strings = document.RootElement.TryGetProperty("strings", out var node) ? node : document.RootElement;
        return strings.EnumerateObject().ToDictionary(item => item.Name, item => item.Value.GetString() ?? "", StringComparer.Ordinal);
    }

    private static string Actor(HttpContext http) => http.User.Identity?.Name ?? "";

    private static string TerminalOf(HttpContext http) =>
        http.Request.Headers[ServiceHub.TerminalHeader].ToString().Equals(TerminalKind.Desktop, StringComparison.OrdinalIgnoreCase)
            ? TerminalKind.Desktop
            : TerminalKind.Web;
}
