namespace WinStatusBar.Core.Ai;

/// <summary>Progresso do plano registrado, sem estimar tempo ou inventar etapas.</summary>
public sealed record ActivityProgress(int Completed, int Total, double? Percent)
{
    public static ActivityProgress From(IReadOnlyList<ActivityStep> steps, bool inferred = false, bool active = false)
    {
        int completed = steps.Count(s => s.Status == "completed");
        double ceiling = inferred && active ? 99 : 100;
        return new(completed, steps.Count, steps.Count == 0 ? null : Math.Min(ceiling, completed * 100.0 / steps.Count));
    }
}
