using System.Net;
using System.Net.Sockets;
using WinStatusBar.Core.Ai.Local;

namespace CodexIAs;

/// <summary>Obtém o usuário do processo no outro lado da conexão. O navegador e o Office não mudam de protocolo.</summary>
internal sealed record GatewayPeer(uint Pid, bool IsComponent)
{
    internal static uint? ClientPid(IEnumerable<TcpConn> table, int clientPort, int serverPort)
    {
        var pids = table.Where(c => c.Established && c.Loopback && c.LocalPort == clientPort && c.RemotePort == serverPort)
            .Select(c => c.Pid).Distinct().Take(2).ToArray();
        return pids.Length == 1 && pids[0] > 0 ? pids[0] : null;
    }

    internal static GatewayPeer? Resolve(Socket socket)
    {
        try
        {
            if (socket.RemoteEndPoint is not IPEndPoint client || !IPAddress.IsLoopback(client.Address)
                || socket.LocalEndPoint is not IPEndPoint server) return null;
            // A tabela pode ter crescido entre a consulta do tamanho e a leitura.
            for (int attempt = 0; attempt < 2; attempt++)
            {
                if (ClientPid(SystemSnapshot.ReadTcp(), client.Port, server.Port) is not { } pid) continue;
                if (!SystemSnapshot.OwnedByCurrentUser(pid)) return null;
                bool component = Environment.ProcessPath is { } exe &&
                    string.Equals(SystemSnapshot.ImagePath(pid), exe, StringComparison.OrdinalIgnoreCase);
                return new(pid, component);
            }
        }
        catch { }
        return null;
    }
}

/// <summary>Reserva de corpos em trânsito. Conta o limite da expansão zstd antes de receber os bytes.</summary>
internal sealed class GatewayBudget
{
    private const long MiB = 1L << 20;
    private readonly Lock _gate = new();
    private readonly List<Reservation> _active = [];
    private readonly Queue<(long At, uint Pid)> _recent = [];

    private sealed class Reservation(GatewayBudget owner, uint pid, long memory, long disk) : IDisposable
    {
        internal uint Pid => pid;
        internal long Memory => memory;
        internal long Disk => disk;
        public void Dispose() { lock (owner._gate) owner._active.Remove(this); }
    }

    public int Active { get { lock (_gate) return _active.Count; } }

    internal IDisposable? TryReserve(uint pid, long bytes, bool compressed)
    {
        long disk = bytes > Gateway.MaxBody ? bytes : 0;
        long memory = disk > 0 ? 4 * MiB : bytes + (compressed ? Gateway.MaxBody : 0);
        lock (_gate)
        {
            long now = Environment.TickCount64;
            while (_recent.TryPeek(out var first) && now - first.At >= 10000) _recent.Dequeue();
            if (_recent.Count >= 240 || _recent.Count(e => e.Pid == pid) >= 100) return null;
            var client = _active.Where(r => r.Pid == pid).ToList();
            if (client.Count >= 6 || client.Sum(r => r.Memory) + memory > 128 * MiB || client.Sum(r => r.Disk) + disk > 2048 * MiB ||
                _active.Sum(r => r.Memory) + memory > 192 * MiB || _active.Sum(r => r.Disk) + disk > 3072 * MiB) return null;
            _recent.Enqueue((now, pid));
            var reservation = new Reservation(this, pid, memory, disk);
            _active.Add(reservation);
            return reservation;
        }
    }
}
