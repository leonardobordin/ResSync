namespace ResolutionManager.Models;

public class AppConfiguration
{
    public List<AppProfile> Profiles { get; set; } = [];
    public bool StartWithWindows { get; set; } = false;
    public bool MinimizeToTray { get; set; } = true;
    public bool StartMinimized { get; set; } = false;
    public bool MonitoringEnabled { get; set; } = false;
    public bool MonitorExeAlwaysEnabled { get; set; } = true;
    public bool CheckForUpdatesOnStartup { get; set; } = true;
    public AppliedDisplayState AppliedState { get; set; } = new();
}

/// <summary>Vibrance level of one monitor before ResSync changed it.</summary>
public class SavedVibranceLevel
{
    public string? DeviceName { get; set; }
    public string? StableId { get; set; }
    public int RawLevel { get; set; }
}

public class AppliedDisplayState
{
    public string? ProfileId { get; set; }
    public string? TargetMonitorDeviceName { get; set; }
    public string? TargetMonitorStableId { get; set; }
    public DisplayResolution? OriginalResolution { get; set; }

    /// <summary>Original vibrance level of every monitor the saturation was applied to.</summary>
    public List<SavedVibranceLevel> OriginalVibranceLevels { get; set; } = [];

    public bool ResolutionApplied { get; set; }
    public bool SaturationApplied { get; set; }

    /// <summary>True while a profile's "power plan on open" is active and has not been reverted.</summary>
    public bool PowerPlanApplied { get; set; }

    /// <summary>Profile that activated the power plan.</summary>
    public string? PowerPlanProfileId { get; set; }

    /// <summary>Power plan that was active before ResSync switched it.</summary>
    public string? OriginalPowerPlanId { get; set; }

    public DateTime? UpdatedAt { get; set; }
}
