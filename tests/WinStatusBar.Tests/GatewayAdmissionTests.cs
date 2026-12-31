using System.Text;
using CodexIAs;
using WinStatusBar.Core.Ai.Codex;
using WinStatusBar.Core.Ai.Local;
using Xunit;

namespace WinStatusBar.Tests;

public class GatewayAdmissionTests
{
    private const long MiB = 1L << 20;
    private static readonly GatewayPeer Client = new(100, false);
    private static readonly GatewayPeer Admin = new(200, true);

    [Fact]
    public void WindowsIdentityCanBeReadForThisTestProcess() =>
        Assert.True(SystemSnapshot.OwnedByCurrentUser((uint)Environment.ProcessId));

    [Fact]
    public async Task TruncatedBodyReturnsReservationAndNextRequestCompletes()
    {
        var budget = new GatewayBudget();
        const string headers = "POST /v1/responses HTTP/1.1\r\nHost: localhost\r\nContent-Length: 2\r\n\r\n";
        using var timeout = new CancellationTokenSource();
        using var partial = new MemoryStream(Encoding.ASCII.GetBytes(headers + "{"));
        Assert.Equal(400, (await Gateway.ReadAsync(partial, () => Client, budget, timeout)).Code);
        Assert.Equal(0, budget.Active);
        using var ok = new MemoryStream(Encoding.ASCII.GetBytes(headers + "{}"));
        var (request, code) = await Gateway.ReadAsync(ok, () => Client, budget, timeout);
        using var reservation = request?.Reservation;
        Assert.Equal(0, code);
        Assert.Equal("{}", Encoding.ASCII.GetString(request!.Body));
        Assert.Equal(1, budget.Active);
    }

    [Fact]
    public void MissingIdentityAndOtherClientsCannotExecuteAdminRequests()
    {
        Gateway.Request Request(string path, string method) => new(method, path,
            [new("Host", "127.0.0.1:11435"), new(CodexIntegration.CommandHeader, CodexIntegration.CommandValue)], []);
        var admin = Request("/codexias/verificar", "POST");
        Assert.Equal(403, Gateway.Validate(admin, null, out _));
        Assert.Equal(403, Gateway.Validate(admin, Client, out _));
        Assert.Equal(0, Gateway.Validate(admin, Admin, out _));
        Assert.Equal(0, Gateway.Validate(Request("/codexias/modelos", "GET"), Client, out _));
        Assert.Equal(0, Gateway.Validate(Request("/health", "GET"), null, out _));
        Assert.Equal(403, Gateway.Validate(Request("/v1/responses", "POST"), null, out _));
        Assert.Equal(0, Gateway.Validate(Request("/v1/responses", "POST"), Client, out _));
    }

    [Fact]
    public void ClientIdentityComesFromTheOppositeTcpEndpoint()
    {
        TcpConn server = new(99, 11435, 53400, false, true, true);
        TcpConn client = new(98, 53400, 11435, false, true, true);
        Assert.Equal((uint)98, GatewayPeer.ClientPid([server, client], 53400, 11435));
        Assert.Null(GatewayPeer.ClientPid([server, client with { Loopback = false }], 53400, 11435));
        Assert.Null(GatewayPeer.ClientPid([server, client, client with { Pid = 97 }], 53400, 11435));
    }

    [Fact]
    public void ConcurrentReservationsAreBoundedAndReturnedOnFailure()
    {
        var budget = new GatewayBudget();
        var a = budget.TryReserve(1, 64 * MiB, false)!;
        using var b = budget.TryReserve(1, 64 * MiB, false);
        using var c = budget.TryReserve(2, 64 * MiB, false);
        Assert.NotNull(a);
        Assert.NotNull(b);
        Assert.NotNull(c);
        Assert.Null(budget.TryReserve(1, MiB, false));
        Assert.Null(budget.TryReserve(3, MiB, false));
        a.Dispose();
        a.Dispose();
        using var spool = budget.TryReserve(1, 2048 * MiB, false);
        Assert.NotNull(spool);
        Assert.Null(budget.TryReserve(2, 2048 * MiB, false));
        Assert.Null(budget.TryReserve(1, 100 * MiB, false));
        Assert.Null(budget.TryReserve(3, 2 * MiB, true));
        using var small = budget.TryReserve(3, 32, false);
        Assert.NotNull(small);
    }

    [Fact]
    public async Task InvalidRequestOrRejectedBudgetDoesNotReadAnyBodyBytes()
    {
        var budget = new GatewayBudget();
        using var hold = budget.TryReserve(Client.Pid, 2048 * MiB, false);
        async Task<int> Send(string host, string extra)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            using var stream = new HeadersOnly($"POST /v1/responses HTTP/1.1\r\nHost: {host}\r\nContent-Length: {100 * MiB}\r\n{extra}\r\n");
            var (_, code) = await Gateway.ReadAsync(stream, () => Client, budget, timeout);
            return code;
        }
        Assert.Equal(403, await Send("example.invalid", ""));
        Assert.Equal(403, await Send("localhost", "Origin: https://example.invalid\r\n"));
        Assert.Equal(400, await Send("localhost", "Content-Length: 9\r\n"));
        Assert.Equal(429, await Send("localhost", ""));
    }

    private sealed class HeadersOnly(string headers) : MemoryStream(Encoding.ASCII.GetBytes(headers))
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
            => Position == Length ? throw new InvalidOperationException("Corpo lido antes da autorização.") : base.ReadAsync(buffer, ct);
    }
}
