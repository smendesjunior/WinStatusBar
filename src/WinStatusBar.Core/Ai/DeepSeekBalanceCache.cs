using System.Security.Cryptography;
using System.Text;

namespace WinStatusBar.Core.Ai;

/// <summary>Somente a impressão digital fica no cache. A geração também distingue remoção e reinclusão da mesma chave.</summary>
public sealed class DeepSeekBalanceCache
{
    private readonly Lock _gate = new();
    private string? _identity;
    private long _generation;
    private DateTimeOffset _expires;
    private string? _text;

    public void Invalidate()
    {
        lock (_gate) Reset(null);
    }

    private void Reset(string? identity)
    {
        _identity = identity;
        _generation++;
        _text = null;
        _expires = DateTimeOffset.MinValue;
    }

    private static string? Identity(string? key) => string.IsNullOrWhiteSpace(key)
        ? null : Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)));

    public string Read(string? key, DateTimeOffset now, out long? request)
    {
        var identity = Identity(key);
        lock (_gate)
        {
            request = null;
            if (_identity != identity) Reset(identity);
            if (identity is null) return "Saldo: sem chave salva";
            if (now >= _expires)
            {
                request = ++_generation;
                _expires = now.AddMinutes(5);
            }
            return _text ?? "Saldo: consultando…";
        }
    }

    public bool Publish(long request, string? currentKey, string text, DateTimeOffset now)
    {
        var identity = Identity(currentKey);
        lock (_gate)
        {
            if (request != _generation) return false;
            if (_identity != identity || identity is null) { Reset(identity); return false; }
            _text = text;
            _expires = now.AddMinutes(5);
            _generation++;
            return true;
        }
    }
}
