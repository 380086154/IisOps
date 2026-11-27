namespace IisOps.Web;

public sealed record LoginBody(string? Email, string? Password);

public sealed record UserBody(string? Email, string? Password, bool Admin);

public sealed record DeployBody(string? Archive, string? Target);
