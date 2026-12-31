namespace WinStatusBar.Core;

/// <summary>Compara valores de exibição, inclusive registros vindos de uma nova leitura do mesmo dado.</summary>
public sealed class RenderState
{
    private object?[]? _previous;
    public bool Changed(object?[] values)
    {
        if (_previous is not null && _previous.SequenceEqual(values)) return false;
        _previous = values;
        return true;
    }
}
