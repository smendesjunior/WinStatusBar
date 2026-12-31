using System.Security.Cryptography;
using System.Text;

namespace WinStatusBar.Core.Metrics;

/// <summary>Shared across flyouts. Closing a flyout does not cancel the request already submitted to Windows.</summary>
public sealed class BluetoothPairing
{
    private string? active;
    public string? Active => Volatile.Read(ref active);
    public event Action<string>? Completed;

    public bool TryStart(string id) => Interlocked.CompareExchange(ref active, id, null) is null;

    public void Finish(string id, string message)
    {
        var current = Active;
        if (current is null || current != id || !ReferenceEquals(Interlocked.CompareExchange(ref active, null, current), current)) return;
        Completed?.Invoke(message);
    }

    public static string Label(string? name, string id)
    {
        string suffix = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(id)).AsSpan(0, 3));
        return $"{(string.IsNullOrWhiteSpace(name) ? "Dispositivo Bluetooth" : name)} · {suffix}";
    }

    public static string Description(bool? connected, bool paired, bool canPair) => connected switch
    {
        true => "Conectado",
        null => (paired ? "Pareado · " : canPair ? "Disponível para pareamento · " : "") + "Conexão não informada",
        _ when paired => "Pareado · não conectado",
        _ when canPair => "Disponível para pareamento",
        _ => "Pareamento indisponível"
    };
}
