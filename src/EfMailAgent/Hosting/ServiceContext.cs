namespace EfMailAgent.Hosting;

public static class ServiceContext
{
    /// <summary>True when this process was started by the Windows service manager (normally as LocalSystem).</summary>
    public static bool IsWindowsService { get; } =
        OperatingSystem.IsWindows() && Microsoft.Extensions.Hosting.WindowsServices.WindowsServiceHelpers.IsWindowsService();
}
