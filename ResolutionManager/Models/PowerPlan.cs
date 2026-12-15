namespace ResolutionManager.Models;

/// <summary>A Windows power plan (power scheme).</summary>
public sealed class PowerPlan
{
    /// <summary>Value used by the pickers for "no power plan selected".</summary>
    public const string NoneId = "";

    /// <summary>Scheme GUID in the "D" format, or <see cref="NoneId"/> for the placeholder entry.</summary>
    public string Id { get; set; } = NoneId;

    public string Name { get; set; } = string.Empty;

    public override string ToString() => Name;
}
