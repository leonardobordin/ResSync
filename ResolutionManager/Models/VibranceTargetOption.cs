namespace ResolutionManager.Models;

/// <summary>One entry of the "monitor affected by Digital Vibrance" picker.</summary>
public sealed class VibranceTargetOption
{
    public VibranceTargetMode Mode { get; init; }

    /// <summary>The monitor for <see cref="VibranceTargetMode.Specific"/> entries; otherwise null.</summary>
    public DisplayMonitor? Monitor { get; init; }

    public override string ToString() => Mode switch
    {
        VibranceTargetMode.SameAsResolution => "Mesmo monitor da resolução",
        VibranceTargetMode.All              => "Todos os monitores",
        _                                   => Monitor?.ToString() ?? "Monitor"
    };
}
