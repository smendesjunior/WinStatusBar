namespace WinStatusBar.Core.Metrics;

public readonly record struct WindowsUpdateIdentity(string Id, int Revision)
{
    public static WindowsUpdateIdentity FromNative(string raw)
    {
        int i = raw.LastIndexOf(':');
        return i > 0 && int.TryParse(raw.AsSpan(i + 1), out int rev) && rev >= 0
            ? new(raw[..i], rev) : new(raw, 0);
    }

    public static string DriverKey(string id, int revision)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(revision);
        return FormattableString.Invariant($"{Guid.Parse(id):D}:{revision}");
    }
}
