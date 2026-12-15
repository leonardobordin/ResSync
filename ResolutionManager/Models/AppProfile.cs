namespace ResolutionManager.Models;

/// <summary>Which monitor(s) Digital Vibrance / Extra Saturation is applied to.</summary>
public enum VibranceTargetMode
{
    /// <summary>The same monitor that receives the resolution change (default, legacy behaviour).</summary>
    SameAsResolution = 0,

    /// <summary>One specific monitor, chosen independently from the resolution monitor.</summary>
    Specific = 1,

    /// <summary>Every connected monitor.</summary>
    All = 2
}

public class AppProfile
{
    public string Id { get; set; } = Guid.NewGuid().ToString();
    public string Name { get; set; } = string.Empty;
    public string ExecutablePath { get; set; } = string.Empty;
    public string ExecutableName { get; set; } = string.Empty;
    public DisplayResolution? TargetResolution { get; set; }
    public DisplayResolution? ExitResolution { get; set; }

    /// <summary>DeviceName of target monitor, e.g. "\\\\.\\DISPLAY1". Null = primary.</summary>
    public string? TargetMonitorDeviceName { get; set; }

    /// <summary>Stable monitor identity used to survive Windows DISPLAY renumbering.</summary>
    public string? TargetMonitorStableId { get; set; }

    /// <summary>Digital Vibrance 0–100 (mapped to driver range). -1 = do not change.</summary>
    public int DigitalVibrance { get; set; } = -1;

    /// <summary>Extra Saturation intensity 0–100. -1 = do not change.</summary>
    public int ExtraSaturation { get; set; } = -1;

    /// <summary>Which monitor(s) the vibrance / saturation settings are applied to.</summary>
    public VibranceTargetMode VibranceTargetMode { get; set; } = VibranceTargetMode.SameAsResolution;

    /// <summary>Device name of the vibrance monitor when <see cref="VibranceTargetMode"/> is Specific.</summary>
    public string? VibranceMonitorDeviceName { get; set; }

    /// <summary>Stable identity of the vibrance monitor when <see cref="VibranceTargetMode"/> is Specific.</summary>
    public string? VibranceMonitorStableId { get; set; }

    /// <summary>GUID of the power plan activated when the app opens. Null/empty = do not change.</summary>
    public string? PowerPlanOnOpen { get; set; }

    /// <summary>
    /// GUID of the power plan activated when the app closes. Null/empty = go back to the plan
    /// that was active before <see cref="PowerPlanOnOpen"/> was applied.
    /// </summary>
    public string? PowerPlanOnClose { get; set; }

    public bool IsEnabled { get; set; } = true;
    public DateTime CreatedAt { get; set; } = DateTime.Now;
}
