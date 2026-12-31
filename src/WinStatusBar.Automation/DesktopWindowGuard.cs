using System.Diagnostics;

namespace WinStatusBar.Automation;

internal static class DesktopWindowGuard
{
    internal readonly record struct Identity(nint Window, uint Pid, Rectangle Bounds);

    internal static bool ValidObservation(Identity current, Identity? observed, DateTime observedAt, DateTime now) =>
        observed == current && current.Window != 0 && current.Pid != 0 && current.Bounds.Width > 0 && current.Bounds.Height > 0
        && now >= observedAt && now - observedAt < TimeSpan.FromMinutes(2);

    internal static void Check(Identity expected, Func<Identity> foreground, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (foreground() != expected || expected.Window == 0 || expected.Pid == 0)
            throw new InvalidOperationException("A janela, o foco ou a geometria mudou. Interrompi a entrada. Observe novamente antes de continuar.");
        ct.ThrowIfCancellationRequested();
    }

    internal static string? Selection(Identity expected, Func<Identity> foreground, Func<string?> read, CancellationToken ct)
    {
        Check(expected, foreground, ct);
        string? text = read();
        Check(expected, foreground, ct);
        return text;
    }

    internal static bool ConfirmedOpen(ProcessStartInfo start, int? launched, uint owner, string process, string title, bool changed)
    {
        if (owner == 0 || !changed || process.Equals("OpenWith", StringComparison.OrdinalIgnoreCase)) return false;
        string target = start.FileName.Trim('"');
        if (Uri.TryCreate(target, UriKind.Absolute, out var uri) && !uri.IsFile) return false;
        string name = Path.GetFileName(target);
        bool application = name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            || !Path.HasExtension(name) && !Path.IsPathRooted(target);
        // Uma janela do mesmo aplicativo não identifica, por si só, um arquivo ou URL.
        if (application && start.ArgumentList.Count == 0)
            return launched == owner || process.Equals(Path.GetFileNameWithoutExtension(name), StringComparison.OrdinalIgnoreCase);
        if (application)
        {
            if (start.ArgumentList.Count != 1 || !Path.IsPathFullyQualified(start.ArgumentList[0])) return false;
            name = Path.GetFileName(start.ArgumentList[0]);
        }
        return launched == owner && name.Length > 0
            && (title.Equals(name, StringComparison.OrdinalIgnoreCase)
                || title.StartsWith(name + " - ", StringComparison.OrdinalIgnoreCase)
                || title.StartsWith(name + " — ", StringComparison.OrdinalIgnoreCase));
    }
}
