using IisOps.Core;

namespace IisOps.Data;

public sealed partial class OpsDatabase
{
    public IReadOnlyList<UserRow> ListUsers()
    {
        lock (_gate)
        {
            return Use(db => db.Users.OrderBy(user => user.Email).AsEnumerable().Select(ToRow).ToArray());
        }
    }

    public UserMutation CreateAccount(string email, string password, bool admin, string? actor)
    {
        var address = email.Trim();
        if (address.Length == 0 || !address.Contains('@') || password.Length < 8)
        {
            return new UserMutation(false, "user.email");
        }

        lock (_gate)
        {
            return Use(db =>
            {
                if (db.Users.Any(user => user.Email == address))
                {
                    return new UserMutation(false, "user.exists");
                }

                db.Users.Add(new UserAccount
                {
                    Email = address,
                    PasswordHash = PasswordHasher.Hash(password),
                    IsAdmin = admin,
                    CreatedBy = string.IsNullOrWhiteSpace(actor) ? null : actor.Trim(),
                    CreatedAt = DateTimeOffset.UtcNow,
                });
                db.SaveChanges();
                return new UserMutation(true, null);
            });
        }
    }

    public UserMutation SetPassword(long id, string password, string actor)
    {
        if (password.Length < 8)
        {
            return new UserMutation(false, "user.password");
        }

        return ChangeUser(id, actor, allowOwner: true, static user => user.IsBuiltIn, "user.builtin", user =>
        {
            user.PasswordHash = PasswordHasher.Hash(password);
        });
    }

    public UserMutation SetRole(long id, bool admin, string actor) =>
        ChangeUser(id, actor, allowOwner: false, user => user.IsBuiltIn, "user.builtin", (user, db) =>
        {
            if (user.IsAdmin && !admin && !AnotherAdmin(db, user.Id))
            {
                return "user.lastAdmin";
            }

            user.IsAdmin = admin;
            return null;
        });

    public UserMutation SetDisabled(long id, bool disabled, string actor) =>
        ChangeUser(id, actor, allowOwner: false, user => user.IsBuiltIn, "user.builtin", (user, db) =>
        {
            if (disabled && user.IsAdmin && !AnotherAdmin(db, user.Id))
            {
                return "user.lastAdmin";
            }

            user.IsDisabled = disabled;
            return null;
        });

    public UserMutation RemoveUser(long id, string actor)
    {
        lock (_gate)
        {
            return Use(db =>
            {
                var user = db.Users.FirstOrDefault(item => item.Id == id);
                if (user is null)
                {
                    return new UserMutation(false, "user.missing");
                }

                if (string.Equals(user.Email, actor, StringComparison.OrdinalIgnoreCase))
                {
                    return new UserMutation(false, "user.self");
                }

                if (user.IsBuiltIn)
                {
                    return new UserMutation(false, "user.builtin");
                }

                if (user.IsAdmin && !AnotherAdmin(db, user.Id))
                {
                    return new UserMutation(false, "user.lastAdmin");
                }

                db.Users.Remove(user);
                db.SaveChanges();
                return new UserMutation(true, null);
            });
        }
    }

    public UserMutation SetPreferences(string email, string? language, string? timeZone)
    {
        var zone = CleanZone(timeZone, out var zoneOk);
        if (!zoneOk)
        {
            return new UserMutation(false, "user.zone");
        }

        var lang = string.IsNullOrWhiteSpace(language) ? null : language.Trim().ToLowerInvariant();
        if (lang is not null && (lang.Length is < 2 or > 8 || lang.Any(ch => !char.IsAsciiLetter(ch))))
        {
            return new UserMutation(false, "language.code");
        }

        lock (_gate)
        {
            return Use(db =>
            {
                var user = db.Users.FirstOrDefault(item => item.Email == email);
                if (user is null)
                {
                    return new UserMutation(false, "user.missing");
                }

                user.Language = lang;
                user.TimeZone = zone;
                Touch(user, email);
                db.SaveChanges();
                return new UserMutation(true, null);
            });
        }
    }

    private LoginResult LoginAccount(string email, string password)
    {
        lock (_gate)
        {
            return Use(db =>
            {
                var row = db.Users.FirstOrDefault(user => user.Email == email.Trim());
                if (row is null || !PasswordHasher.Verify(password, row.PasswordHash))
                {
                    return new LoginResult(false, false, "auth.invalid");
                }

                if (row.IsDisabled)
                {
                    return new LoginResult(false, false, "auth.disabled");
                }

                return new LoginResult(true, row.IsAdmin, null, row.Language, row.TimeZone);
            });
        }
    }

    private UserMutation ChangeUser(long id, string actor, bool allowOwner, Func<UserAccount, bool> blocked, string blockedCode, Action<UserAccount> change)
    {
        return ChangeUser(id, actor, allowOwner, blocked, blockedCode, (user, _) =>
        {
            change(user);
            return null;
        });
    }

    private UserMutation ChangeUser(long id, string actor, bool allowOwner, Func<UserAccount, bool> blocked, string blockedCode, Func<UserAccount, OpsDb, string?> change)
    {
        lock (_gate)
        {
            return Use(db =>
            {
                var user = db.Users.FirstOrDefault(item => item.Id == id);
                if (user is null)
                {
                    return new UserMutation(false, "user.missing");
                }

                var owner = string.Equals(user.Email, actor, StringComparison.OrdinalIgnoreCase);
                if (blocked(user) && !(allowOwner && owner))
                {
                    return new UserMutation(false, blockedCode);
                }

                var error = change(user, db);
                if (error is not null)
                {
                    return new UserMutation(false, error);
                }

                Touch(user, actor);
                db.SaveChanges();
                return new UserMutation(true, null);
            });
        }
    }

    private void MarkBuiltIn()
    {
        Use(db =>
        {
            if (db.Users.Any(user => user.IsBuiltIn))
            {
                return 0;
            }

            var first = db.Users.OrderBy(user => user.Id).FirstOrDefault();
            if (first is null)
            {
                return 0;
            }

            first.IsBuiltIn = true;
            db.SaveChanges();
            return 0;
        });
    }

    private static bool AnotherAdmin(OpsDb db, long exceptId) =>
        db.Users.Any(user => user.Id != exceptId && user.IsAdmin && !user.IsDisabled);

    private static void Touch(UserAccount user, string? actor)
    {
        user.ModifiedAt = DateTimeOffset.UtcNow;
        user.ModifiedBy = string.IsNullOrWhiteSpace(actor) ? null : actor.Trim();
    }

    private static UserRow ToRow(UserAccount user) => new(
        user.Id,
        user.Email,
        user.IsAdmin,
        user.IsBuiltIn,
        user.IsDisabled,
        user.CreatedBy,
        user.CreatedAt,
        user.ModifiedBy,
        user.ModifiedAt,
        user.Language,
        user.TimeZone);

    private static string? CleanZone(string? zone, out bool ok)
    {
        ok = true;
        if (string.IsNullOrWhiteSpace(zone))
        {
            return null;
        }

        var text = zone.Trim();
        if (text.Length > 80 || text.Any(ch => !(char.IsAsciiLetterOrDigit(ch) || ch is '/' or '_' or '-' or '+')))
        {
            ok = false;
            return null;
        }

        return text;
    }
}
