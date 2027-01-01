namespace WinStatusBar.Core;

/// <summary>O Shell mantém uma cópia do ícone. O proprietário local só troca o handle após confirmação.</summary>
public sealed class TrayRegistration(Action<nint> release) : IDisposable
{
    private int _failures;
    private bool _disposed;
    private bool _attempted;
    private string? _shownTip;
    public bool Present { get; private set; }
    public nint Icon { get; private set; }
    public int RetryMilliseconds { get; private set; }

    public static nint SelectIcon(nint large, nint small, Action<nint> release)
    {
        if (small == 0) return large;
        if (large != 0 && large != small) release(large);
        return small;
    }

    public void Failed()
    {
        if (_disposed) return;
        Present = false;
        _shownTip = null;
        RetryMilliseconds = 1000 << Math.Min(_failures, 5);
        _failures = Math.Min(5, _failures + 1);
    }

    public void Publish(nint candidate, string tip, bool explorerRestarted,
        Func<nint, string, bool, bool> send)
    {
        if (_disposed) return;
        bool replacing = candidate != 0 && candidate != Icon;
        if (!explorerRestarted && !replacing && Present && tip == _shownTip) return;
        nint icon = replacing ? candidate : Icon;
        // NIM_MODIFY não duplica o registro se o último envio teve resultado incerto.
        bool added = !_attempted || explorerRestarted;
        _attempted = true;
        bool ok = icon != 0 && send(icon, tip, added);
        if (!ok && !added && !Present && icon != 0) ok = send(icon, tip, true);
        if (!ok)
        {
            if (replacing && Icon != 0) release(candidate);
            else if (replacing) Icon = candidate; // primeira carga válida, ainda sem ícone na bandeja
            Failed();
            return;
        }
        if (replacing && Icon != 0) release(Icon);
        Icon = icon;
        _shownTip = tip;
        Present = true;
        RetryMilliseconds = _failures = 0;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (Icon != 0) release(Icon);
        Icon = 0;
        Present = false;
        RetryMilliseconds = 0;
    }
}
