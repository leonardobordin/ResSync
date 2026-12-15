using System.Runtime.InteropServices;
using ResolutionManager.Models;

namespace ResolutionManager.Services;

/// <summary>
/// Reads and switches Windows power plans through powrprof.dll. Using the API (instead of
/// parsing "powercfg" output) keeps it independent from the system language.
/// </summary>
public sealed class PowerPlanService : IPowerPlanService
{
    private const uint ACCESS_SCHEME = 16;
    private const uint ERROR_SUCCESS = 0;
    private const uint ERROR_NO_MORE_ITEMS = 259;

    [DllImport("powrprof.dll")]
    private static extern uint PowerEnumerate(
        IntPtr rootPowerKey, IntPtr schemeGuid, IntPtr subGroupOfPowerSettingsGuid,
        uint accessFlags, uint index, IntPtr buffer, ref uint bufferSize);

    [DllImport("powrprof.dll")]
    private static extern uint PowerReadFriendlyName(
        IntPtr rootPowerKey, ref Guid schemeGuid, IntPtr subGroupOfPowerSettingsGuid,
        IntPtr powerSettingGuid, IntPtr buffer, ref uint bufferSize);

    [DllImport("powrprof.dll")]
    private static extern uint PowerGetActiveScheme(IntPtr userRootPowerKey, out IntPtr activePolicyGuid);

    [DllImport("powrprof.dll")]
    private static extern uint PowerSetActiveScheme(IntPtr userRootPowerKey, ref Guid schemeGuid);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr hMem);

    public IReadOnlyList<PowerPlan> GetPlans()
    {
        var plans = new List<PowerPlan>();

        try
        {
            for (uint index = 0; index < 64; index++)
            {
                uint size = (uint)Marshal.SizeOf<Guid>();
                IntPtr buffer = Marshal.AllocHGlobal((int)size);
                try
                {
                    uint rc = PowerEnumerate(IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, ACCESS_SCHEME, index, buffer, ref size);
                    if (rc == ERROR_NO_MORE_ITEMS)
                        break;
                    if (rc != ERROR_SUCCESS)
                        continue;

                    Guid id = Marshal.PtrToStructure<Guid>(buffer);
                    plans.Add(new PowerPlan { Id = id.ToString("D"), Name = ReadFriendlyName(id) });
                }
                finally
                {
                    Marshal.FreeHGlobal(buffer);
                }
            }
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"Could not enumerate power plans: {ex.Message}");
        }

        return plans.OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    public string? GetActivePlanId()
    {
        try
        {
            if (PowerGetActiveScheme(IntPtr.Zero, out IntPtr guidPtr) != ERROR_SUCCESS || guidPtr == IntPtr.Zero)
                return null;

            try
            {
                return Marshal.PtrToStructure<Guid>(guidPtr).ToString("D");
            }
            finally
            {
                LocalFree(guidPtr);
            }
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"Could not read the active power plan: {ex.Message}");
            return null;
        }
    }

    public bool SetActivePlan(string planId)
    {
        if (!Guid.TryParse(planId, out Guid id))
            return false;

        try
        {
            uint rc = PowerSetActiveScheme(IntPtr.Zero, ref id);
            if (rc != ERROR_SUCCESS)
            {
                AppLogger.Warn($"PowerSetActiveScheme({id}) failed: {rc}");
                return false;
            }

            return true;
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"Could not set the power plan: {ex.Message}");
            return false;
        }
    }

    public bool PlanExists(string planId)
        => Guid.TryParse(planId, out Guid id)
           && GetPlans().Any(p => Guid.TryParse(p.Id, out Guid other) && other == id);

    private static string ReadFriendlyName(Guid id)
    {
        uint size = 0;
        PowerReadFriendlyName(IntPtr.Zero, ref id, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, ref size);
        if (size == 0)
            return id.ToString("D");

        IntPtr buffer = Marshal.AllocHGlobal((int)size);
        try
        {
            if (PowerReadFriendlyName(IntPtr.Zero, ref id, IntPtr.Zero, IntPtr.Zero, buffer, ref size) != ERROR_SUCCESS)
                return id.ToString("D");

            string? name = Marshal.PtrToStringUni(buffer);
            return string.IsNullOrWhiteSpace(name) ? id.ToString("D") : name;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }
}
