using ResolutionManager.Models;

namespace ResolutionManager.Services;

public interface IPowerPlanService
{
    /// <summary>Lists every power plan installed on the machine.</summary>
    IReadOnlyList<PowerPlan> GetPlans();

    /// <summary>Returns the GUID ("D" format) of the active power plan, or null when unknown.</summary>
    string? GetActivePlanId();

    /// <summary>Activates the power plan with the given GUID. Returns true on success.</summary>
    bool SetActivePlan(string planId);

    /// <summary>True when a plan with this GUID exists on the machine.</summary>
    bool PlanExists(string planId);
}
