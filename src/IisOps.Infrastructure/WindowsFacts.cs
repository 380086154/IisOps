using System.Runtime.InteropServices;
using System.Security.Principal;

namespace IisOps.Infrastructure;

public static class WindowsFacts
{
    private const int TokenElevation = 20;
    private const int TokenGroups = 2;
    private const uint SeGroupEnabled = 0x00000004;
    private const uint SeGroupUseForDenyOnly = 0x00000010;
    private const uint ScManagerConnect = 0x0001;
    private const uint ServiceQueryStatus = 0x0004;
    private const int ScStatusProcessInfo = 0;
    private const int ErrorServiceDoesNotExist = 1060;

    public static string UserName()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return string.IsNullOrWhiteSpace(identity.Name) ? "未知" : identity.Name;
    }

    public static string AdministratorsRole()
    {
        using var identity = WindowsIdentity.GetCurrent();
        var principal = new WindowsPrincipal(identity);
        return principal.IsInRole(WindowsBuiltInRole.Administrator) ? "true" : "false";
    }

    public static string TokenElevated()
    {
        using var identity = WindowsIdentity.GetCurrent();
        if (!GetTokenInformation(identity.Token, TokenElevation, out var elevation, sizeof(int), out _))
        {
            return "未知";
        }

        return elevation != 0 ? "true" : "false";
    }

    public static string AdministratorMembership()
    {
        using var identity = WindowsIdentity.GetCurrent();
        if (!GetTokenInformation(identity.Token, TokenGroups, IntPtr.Zero, 0, out var needed) && needed <= 0)
        {
            return "未知";
        }

        var buffer = Marshal.AllocHGlobal(needed);
        try
        {
            if (!GetTokenInformation(identity.Token, TokenGroups, buffer, needed, out _))
            {
                return "未知";
            }

            var count = Marshal.ReadInt32(buffer);
            var arrayOffset = IntPtr.Size == 8 ? 8 : 4;
            var stride = IntPtr.Size * 2;
            var admin = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null).Value;
            for (var i = 0; i < count; i++)
            {
                var entry = IntPtr.Add(buffer, arrayOffset + (i * stride));
                var sid = SidToString(Marshal.ReadIntPtr(entry));
                if (!string.Equals(sid, admin, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var attributes = (uint)Marshal.ReadInt32(entry, IntPtr.Size);
                if ((attributes & SeGroupUseForDenyOnly) != 0)
                {
                    return "DenyOnly";
                }

                if ((attributes & SeGroupEnabled) != 0)
                {
                    return "Enabled";
                }

                return "Present";
            }

            return "Absent";
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    public static string ServiceStatus(string serviceName)
    {
        var manager = OpenSCManager(null, null, ScManagerConnect);
        if (manager == IntPtr.Zero)
        {
            return "Unavailable";
        }

        try
        {
            var service = OpenService(manager, serviceName, ServiceQueryStatus);
            if (service == IntPtr.Zero)
            {
                return Marshal.GetLastWin32Error() == ErrorServiceDoesNotExist ? "NotInstalled" : "Unavailable";
            }

            try
            {
                var size = 36;
                var buffer = Marshal.AllocHGlobal(size);
                try
                {
                    if (!QueryServiceStatusEx(service, ScStatusProcessInfo, buffer, size, out _))
                    {
                        return "Unavailable";
                    }

                    var state = (uint)Marshal.ReadInt32(buffer, 4);
                    return state switch
                    {
                        1 => "Stopped",
                        2 => "StartPending",
                        3 => "StopPending",
                        4 => "Running",
                        5 => "ContinuePending",
                        6 => "PausePending",
                        7 => "Paused",
                        _ => "Unknown",
                    };
                }
                finally
                {
                    Marshal.FreeHGlobal(buffer);
                }
            }
            finally
            {
                CloseServiceHandle(service);
            }
        }
        finally
        {
            CloseServiceHandle(manager);
        }
    }

    private static string? SidToString(IntPtr sid)
    {
        if (sid == IntPtr.Zero || !ConvertSidToStringSid(sid, out var text))
        {
            return null;
        }

        try
        {
            return Marshal.PtrToStringUni(text);
        }
        finally
        {
            _ = LocalFree(text);
        }
    }

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool GetTokenInformation(
        IntPtr tokenHandle,
        int tokenInformationClass,
        out int tokenInformation,
        int tokenInformationLength,
        out int returnLength);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool GetTokenInformation(
        IntPtr tokenHandle,
        int tokenInformationClass,
        IntPtr tokenInformation,
        int tokenInformationLength,
        out int returnLength);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool ConvertSidToStringSid(IntPtr sid, out IntPtr stringSid);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr handle);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr OpenSCManager(string? machineName, string? databaseName, uint desiredAccess);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr OpenService(IntPtr manager, string serviceName, uint desiredAccess);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool QueryServiceStatusEx(
        IntPtr service,
        int infoLevel,
        IntPtr buffer,
        int bufferSize,
        out int bytesNeeded);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool CloseServiceHandle(IntPtr handle);
}
