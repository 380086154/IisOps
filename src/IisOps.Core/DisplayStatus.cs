namespace IisOps.Core;

public enum DisplayStatus
{
    Unknown,
    Starting,
    Stopping,
    Stopped,
    Idle,
    Running,
    Mixed,
}

public static class DisplayStatusRules
{
    public const string Missing = "-";

    public static DisplayStatus ForApplication(string? siteState, string? poolState, int? workerCount)
    {
        if (siteState is null
            || poolState is null
            || (siteState == "Started" && poolState == "Started" && workerCount is null))
        {
            return DisplayStatus.Unknown;
        }

        if (siteState == "Starting" || poolState == "Starting")
        {
            return DisplayStatus.Starting;
        }

        if (siteState == "Stopping" || poolState == "Stopping")
        {
            return DisplayStatus.Stopping;
        }

        if (siteState == "Stopped" || poolState == "Stopped")
        {
            return DisplayStatus.Stopped;
        }

        if (siteState == "Started" && poolState == "Started" && workerCount == 0)
        {
            return DisplayStatus.Idle;
        }

        if (siteState == "Started" && poolState == "Started" && workerCount > 0)
        {
            return DisplayStatus.Running;
        }

        return DisplayStatus.Unknown;
    }

    public static DisplayStatus ForSite(IReadOnlyList<DisplayStatus> applications)
    {
        if (applications.Count == 0)
        {
            return DisplayStatus.Unknown;
        }

        var first = applications[0];
        for (var i = 1; i < applications.Count; i++)
        {
            if (applications[i] != first)
            {
                return DisplayStatus.Mixed;
            }
        }

        return first;
    }
}
