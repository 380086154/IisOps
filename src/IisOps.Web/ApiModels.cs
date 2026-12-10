namespace IisOps.Web;

public sealed record LoginBody(string? Email, string? Password);

public sealed record UserBody(string? Email, string? Password, bool Admin);

public sealed record PasswordBody(string? Password);

public sealed record UserChangeBody(bool? Admin, bool? Disabled);

public sealed record PreferenceBody(string? Language, string? TimeZone);

public sealed record ToggleBody(bool Enabled);

public sealed record PathBody(string[]? Paths);

public sealed record IntervalBody(long SiteId, string? AppPath, int? Seconds);

public sealed record KeepaliveTargetBody(long SiteId, string? AppPath);

public sealed record DeployFileBody(string? UploadId, string? Path);

public sealed record DeployBody(string? Archive, string? Target, string? UploadId = null, bool WarnDll = false, string? Destination = null, DeployFileBody[]? Files = null, string? DeploymentId = null);

public sealed record UploadBody(string? FileName, long Size, string? BatchId = null, string? Path = null);

public sealed record DeployPathBody(bool Frontend, string? Path);

public sealed record TargetBody(string? Name, string? Path, bool Restart, int Sort, string? VersionRule = null);
