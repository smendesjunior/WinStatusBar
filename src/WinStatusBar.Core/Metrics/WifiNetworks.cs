using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using System.Xml.Linq;
namespace WinStatusBar.Core.Metrics;

public sealed record WifiNetwork(Guid Adapter, string Name, byte[] Ssid, string Profile, int Signal, bool Connected, bool Secure, int Auth, int Cipher, bool Connectable);
public static class WifiNetworks
{
    public sealed record ScanResult(IReadOnlyList<WifiNetwork> Networks, bool Fresh);

    public static IReadOnlyList<WifiNetwork> Read(bool scan)
        => ReadAsync(scan, default).GetAwaiter().GetResult().Networks;
    public static Task<ScanResult> ScanAsync(CancellationToken ct) => ReadAsync(true, ct);

    internal static async Task<ScanResult> ReadAfterScanAsync(IEnumerable<Task<bool>> scans,
        Func<IReadOnlyList<WifiNetwork>> read, TimeSpan timeout, CancellationToken ct)
    {
        bool fresh;
        try { fresh = (await Task.WhenAll(scans).WaitAsync(timeout, ct).ConfigureAwait(false)).All(ok => ok); }
        catch (TimeoutException) { fresh = false; }
        ct.ThrowIfCancellationRequested();
        return new(read(), fresh);
    }

    private static async Task<ScanResult> ReadAsync(bool scan, CancellationToken ct)
    {
        Check(WlanOpenHandle(2, IntPtr.Zero, out _, out var handle));
        NotificationCallback? callback = null;
        try
        {
            Check(WlanEnumInterfaces(handle, IntPtr.Zero, out var interfaces));
            var adapters = new List<Guid>();
            try
            {
                for (int i = 0; i < Marshal.ReadInt32(interfaces); i++)
                    adapters.Add(Marshal.PtrToStructure<Guid>(interfaces + 8 + i * 532));
            }
            finally { WlanFreeMemory(interfaces); }
            if (!scan) return new(ReadAvailable(handle, adapters), false);
            var pending = new System.Collections.Concurrent.ConcurrentDictionary<Guid, TaskCompletionSource<bool>>();
            callback = (ref Notification data, IntPtr _) =>
            {
                if (data.Source == Acm && data.Code is ScanComplete or ScanFail && pending.TryGetValue(data.Adapter, out var task))
                    task.TrySetResult(data.Code == ScanComplete);
            };
            Check(WlanRegisterNotification(handle, Acm, false, callback, IntPtr.Zero, IntPtr.Zero, out _));
            foreach (var adapter in adapters)
            {
                ct.ThrowIfCancellationRequested();
                Guid id = adapter;
                var completed = pending[id] = new(TaskCreationOptions.RunContinuationsAsynchronously);
                uint code = WlanScan(handle, ref id, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
                if (code == 5) Check(code);
                if (code != 0) completed.TrySetResult(false);
            }
            return await ReadAfterScanAsync(pending.Values.Select(v => v.Task), () => ReadAvailable(handle, adapters),
                TimeSpan.FromSeconds(6), ct).ConfigureAwait(false);
        }
        finally { WlanCloseHandle(handle, IntPtr.Zero); GC.KeepAlive(callback); }
    }

    private static IReadOnlyList<WifiNetwork> ReadAvailable(IntPtr handle, IEnumerable<Guid> adapters)
    {
        var result = new List<WifiNetwork>();
        foreach (var adapter in adapters)
        {
            Guid id = adapter;
            Check(WlanGetAvailableNetworkList(handle, ref id, 0, IntPtr.Zero, out var networks));
            try
            {
                for (int j = 0; j < Marshal.ReadInt32(networks); j++)
                {
                    var n = Marshal.PtrToStructure<Available>(networks + 8 + j * Marshal.SizeOf<Available>());
                    var ssid = n.Ssid.Bytes.Take((int)Math.Min(n.Ssid.Length, 32)).ToArray();
                    if (ssid.Length == 0) continue;
                    result.Add(new(id, Encoding.UTF8.GetString(ssid), ssid, n.Profile, (int)n.Signal, (n.Flags & 1) != 0,
                        n.Security != 0, n.Auth, n.Cipher, n.Connectable != 0));
                }
            }
            finally { WlanFreeMemory(networks); }
        }
        return result.GroupBy(n => (n.Adapter, Convert.ToHexString(n.Ssid), n.Auth, n.Cipher, n.Secure, n.Profile))
            .Select(g => g.OrderByDescending(n => n.Connected).First())
            .OrderByDescending(n => n.Connected).ThenByDescending(n => n.Signal).ToList();
    }
    public static bool NeedsWindowsSetup(WifiNetwork n) => n.Profile.Length == 0 && n.Secure && (n.Auth is not (4 or 7) || n.Cipher is not (2 or 4));
    public static string ProfileXml(WifiNetwork n, string password)
    {
        if (NeedsWindowsSetup(n)) throw new InvalidOperationException("Configure esta rede corporativa ou este tipo de segurança no Windows uma vez. Depois ela poderá ser selecionada aqui.");
        if (n.Secure && (password.Length < 8 || password.Length > 63)) throw new ArgumentException("A senha deve ter entre 8 e 63 caracteres.");
        XNamespace ns = "http://www.microsoft.com/networking/WLAN/profile/v1";
        XElement E(string name, params object[] content) => new(ns + name, content);
        var security = E("security", E("authEncryption", E("authentication", n.Secure ? n.Auth == 4 ? "WPAPSK" : "WPA2PSK" : "open"), E("encryption", n.Secure ? n.Cipher == 2 ? "TKIP" : "AES" : "none"), E("useOneX", "false")));
        if (n.Secure) security.Add(E("sharedKey", E("keyType", "passPhrase"), E("protected", "false"), E("keyMaterial", password)));
        return E("WLANProfile", E("name", n.Name), E("SSIDConfig", E("SSID", E("hex", Convert.ToHexString(n.Ssid)), E("name", n.Name))), E("connectionType", "ESS"), E("connectionMode", "manual"), E("MSM", security)).ToString(SaveOptions.DisableFormatting);
    }
    internal static bool MatchesConnection(WifiNetwork wanted, WifiNetwork actual) =>
        actual.Connected && wanted.Adapter == actual.Adapter && wanted.Ssid.SequenceEqual(actual.Ssid)
        && wanted.Auth == actual.Auth && wanted.Cipher == actual.Cipher && wanted.Secure == actual.Secure
        && (wanted.Profile.Length != 0 ? actual.Profile == wanted.Profile : actual.Profile.Length == 0 || actual.Profile == wanted.Name);

    public static async Task ConnectAsync(WifiNetwork network, string password, CancellationToken ct, Action? verifying = null)
    {
        ct.ThrowIfCancellationRequested();
        Check(WlanOpenHandle(2, IntPtr.Zero, out _, out var handle));
        NotificationCallback? callback = null;
        try
        {
            var id = network.Adapter;
            var parameters = new Connection { Mode = network.Profile.Length > 0 ? 0 : 1, Profile = network.Profile.Length > 0 ? network.Profile : ProfileXml(network, password), BssType = 1 };
            var result = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            int started = 0, issued = 0;
            callback = (ref Notification data, IntPtr context) =>
            {
                if (Volatile.Read(ref issued) == 0 || data.Source != Acm || data.Adapter != network.Adapter ||
                    data.Code is not (ConnectionStart or ConnectionComplete or ConnectionFailed) ||
                    data.Data == IntPtr.Zero || data.Size < Marshal.SizeOf<ConnectionEvent>()) return;
                try
                {
                    var e = Marshal.PtrToStructure<ConnectionEvent>(data.Data);
                    if (e.Mode != parameters.Mode || !MatchesSsid(network.Ssid, e.Ssid)
                        || network.Profile.Length > 0 && e.Profile != network.Profile) return;
                    if (data.Code == ConnectionStart) Volatile.Write(ref started, 1);
                    // Uma tentativa de associação pode falhar e o Windows tentar outra.
                    else if (data.Code == ConnectionComplete && Volatile.Read(ref started) != 0)
                        result.TrySetResult(e.Reason == 0);
                }
                catch (Exception) { result.TrySetResult(false); } // Never unwind through a native callback.
            };
            Check(WlanRegisterNotification(handle, Acm, false, callback, IntPtr.Zero, IntPtr.Zero, out _));
            ct.ThrowIfCancellationRequested();
            // Mesmo após o nosso prazo o Windows pode estar associando ou autenticando.
            // Uma nova tentativa só começa com o adaptador em estado estável.
            if (!CanStartConnection(handle, id)) throw new TimeoutException();
            Volatile.Write(ref issued, 1);
            Check(WlanConnect(handle, ref id, ref parameters, IntPtr.Zero));
            bool complete;
            try { complete = await result.Task.WaitAsync(TimeSpan.FromSeconds(30), ct).ConfigureAwait(false); }
            catch (TimeoutException)
            {
                verifying?.Invoke();
                // O pedido continua no Windows. Não liberar outra tentativa durante a confirmação tardia.
                complete = await result.Task.WaitAsync(TimeSpan.FromSeconds(15), ct).ConfigureAwait(false);
            }
            if (complete && ConfirmActive(handle, network, parameters.Mode)) return;
            throw new InvalidOperationException("O Windows não confirmou a conexão ao perfil e à rede solicitados. Confira a segurança, a senha e o sinal.");
        }
        finally { WlanCloseHandle(handle, IntPtr.Zero); GC.KeepAlive(callback); }
    }

    private static bool CanStartConnection(IntPtr handle, Guid adapter)
    {
        Check(WlanEnumInterfaces(handle, IntPtr.Zero, out var interfaces));
        try
        {
            for (int i = 0; i < Marshal.ReadInt32(interfaces); i++)
            {
                // WLAN_INTERFACE_INFO: GUID, descrição WCHAR[256], WLAN_INTERFACE_STATE.
                var info = interfaces + 8 + i * 532;
                if (Marshal.PtrToStructure<Guid>(info) == adapter)
                    return Marshal.ReadInt32(info, 528) is 1 or 4; // connected / disconnected
            }
            return false;
        }
        finally { WlanFreeMemory(interfaces); }
    }

    private static bool MatchesSsid(byte[] expected, Ssid ssid) =>
        ssid.Length == expected.Length && ssid.Length <= 32 && expected.AsSpan().SequenceEqual(ssid.Bytes.AsSpan(0, expected.Length));

    private static bool ConfirmActive(IntPtr handle, WifiNetwork wanted, int mode)
    {
        Guid id = wanted.Adapter;
        Check(WlanQueryInterface(handle, ref id, 7 /* current_connection */, IntPtr.Zero, out uint size, out var data, IntPtr.Zero));
        try
        {
            if (size < Marshal.SizeOf<ConnectionAttributes>()) return false;
            var current = Marshal.PtrToStructure<ConnectionAttributes>(data);
            return current.Mode == mode && MatchesSsid(wanted.Ssid, current.Ssid) && MatchesConnection(wanted,
                new WifiNetwork(id, wanted.Name, wanted.Ssid, current.Profile, 0, current.State == 1, current.Security != 0,
                    current.Auth, current.Cipher, true));
        }
        finally { WlanFreeMemory(data); }
    }

    private const uint Acm = 8, ScanComplete = 7, ScanFail = 8, ConnectionStart = 9, ConnectionComplete = 10, ConnectionFailed = 11;
    private delegate void NotificationCallback(ref Notification data, IntPtr context);
    [StructLayout(LayoutKind.Sequential)] private struct Notification
    {
        public uint Source, Code; public Guid Adapter; public uint Size; public IntPtr Data;
    }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] private struct ConnectionEvent
    {
        public int Mode;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string Profile;
        public Ssid Ssid; public int BssType, Security; public uint Reason, Flags;
    }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] private struct ConnectionAttributes
    {
        public int State, Mode;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string Profile;
        public Ssid Ssid; public int BssType;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 6)] public byte[] Bssid;
        public uint Phy, PhyIndex, Quality, RxRate, TxRate;
        public int Security, OneX, Auth, Cipher;
    }
    [DllImport("wlanapi.dll")] private static extern uint WlanRegisterNotification(IntPtr handle, uint source,
        [MarshalAs(UnmanagedType.Bool)] bool ignoreDuplicates, NotificationCallback callback, IntPtr context, IntPtr reserved, out uint previous);
    [DllImport("wlanapi.dll")] private static extern uint WlanQueryInterface(IntPtr handle, ref Guid id, int opcode,
        IntPtr reserved, out uint size, out IntPtr data, IntPtr valueType);

    private static void Check(uint code)
    {
        if (code == 5) throw new InvalidOperationException("O Windows negou acesso às redes. Confira a permissão de localização para aplicativos da área de trabalho nas configurações do Windows.");
        if (code != 0) throw new Win32Exception((int)code);
    }
    [StructLayout(LayoutKind.Sequential)] private struct Ssid { public uint Length; [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)] public byte[] Bytes; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] private struct Available
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string Profile;
        public Ssid Ssid; public int BssType; public uint Bssids; public int Connectable; public uint Reason; public uint PhyCount;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 8)] public int[] Phy;
        public int MorePhy; public uint Signal; public int Security, Auth, Cipher; public uint Flags, Reserved;
    }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] private struct Connection
    {
        public int Mode; [MarshalAs(UnmanagedType.LPWStr)] public string Profile; public IntPtr Ssid, Bssid; public int BssType; public uint Flags;
    }
    [DllImport("wlanapi.dll")] private static extern uint WlanOpenHandle(uint version, IntPtr reserved, out uint negotiated, out IntPtr handle);
    [DllImport("wlanapi.dll")] private static extern uint WlanCloseHandle(IntPtr handle, IntPtr reserved);
    [DllImport("wlanapi.dll")] private static extern void WlanFreeMemory(IntPtr pointer);
    [DllImport("wlanapi.dll")] private static extern uint WlanEnumInterfaces(IntPtr handle, IntPtr reserved, out IntPtr list);
    [DllImport("wlanapi.dll")] private static extern uint WlanScan(IntPtr handle, ref Guid id, IntPtr ssid, IntPtr ie, IntPtr reserved);
    [DllImport("wlanapi.dll")] private static extern uint WlanGetAvailableNetworkList(IntPtr handle, ref Guid id, uint flags, IntPtr reserved, out IntPtr list);
    [DllImport("wlanapi.dll", CharSet = CharSet.Unicode)] private static extern uint WlanConnect(IntPtr handle, ref Guid id, ref Connection parameters, IntPtr reserved);
}
