namespace IisOps.Core;

public static class PoolOwnership
{
    public static bool IsExclusive(string siteName, string poolName, IEnumerable<(string Site, string Pool)> applications)
    {
        var users = applications
            .Where(application => application.Pool.EqualsIgnoreCase(poolName))
            .Select(application => application.Site)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        return users.Length > 0 && users.All(name => name.EqualsIgnoreCase(siteName));
    }
}
