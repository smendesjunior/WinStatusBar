using System.Text.Json;
using WinStatusBar.Core.Ai;

namespace WinStatusBar.ExecutorExpansion;

/// <summary>Read-only structured recipes. Unknown resources remain with the original AI executor.</summary>
public sealed class WindowsQueryCatalog
{
    private readonly Func<string, CancellationToken, Task<ProcessOutput>> run;
    public WindowsQueryCatalog(Func<string, CancellationToken, Task<ProcessOutput>>? runner = null)
        => run = runner ?? HiddenProcess.PowerShellAsync;
    private static readonly IReadOnlyDictionary<string, string> Queries = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["system.version"] = "Get-CimInstance Win32_OperatingSystem | Select-Object Caption,Version,BuildNumber,OSArchitecture,LastBootUpTime",
        ["display.adapters"] = "Get-CimInstance Win32_VideoController | Select-Object Name,DriverVersion,VideoModeDescription,CurrentHorizontalResolution,CurrentVerticalResolution",
        ["display.monitors"] = "Get-CimInstance -Namespace root/wmi -ClassName WmiMonitorID | Select-Object InstanceName,Active,ManufacturerName,UserFriendlyName",
        ["audio.devices"] = "Get-CimInstance Win32_SoundDevice | Select-Object Name,Status,DeviceID",
        ["power.battery"] = "Get-CimInstance Win32_Battery | Select-Object Name,BatteryStatus,EstimatedChargeRemaining,EstimatedRunTime",
        ["storage.disks"] = "Get-Disk | Select-Object Number,FriendlyName,BusType,PartitionStyle,OperationalStatus,HealthStatus,Size,IsOffline,IsReadOnly",
        ["storage.volumes"] = "Get-Volume | Select-Object DriveLetter,FileSystemLabel,FileSystem,HealthStatus,Size,SizeRemaining",
        ["storage.partitions"] = "Get-Partition | Select-Object DiskNumber,PartitionNumber,DriveLetter,Type,Size",
        ["bluetooth.devices"] = "Get-PnpDevice -Class Bluetooth | Select-Object Status,Class,FriendlyName,InstanceId",
        ["usb.devices"] = "Get-PnpDevice -Class USB | Select-Object Status,Class,FriendlyName,InstanceId",
        ["camera.devices"] = "Get-PnpDevice | Where-Object { $_.Class -in 'Camera','Image' } | Select-Object Status,Class,FriendlyName,InstanceId",
        ["input.devices"] = "Get-PnpDevice | Where-Object { $_.Class -in 'Keyboard','Mouse','HIDClass' } | Select-Object Status,Class,FriendlyName,InstanceId",
        ["printing.queues"] = "Get-Printer | Select-Object Name,DriverName,PortName,PrinterStatus,Shared,Published",
        ["printing.drivers"] = "Get-PrinterDriver | Select-Object Name,Manufacturer,PrinterEnvironment,MajorVersion",
        ["network.adapters"] = "Get-NetAdapter | Select-Object Name,InterfaceDescription,ifIndex,Status,LinkSpeed,MacAddress",
        ["network.ip"] = "Get-NetIPAddress | Select-Object InterfaceIndex,InterfaceAlias,AddressFamily,IPAddress,PrefixLength,AddressState,PrefixOrigin",
        ["network.dns"] = "Get-DnsClientServerAddress | Select-Object InterfaceIndex,InterfaceAlias,AddressFamily,ServerAddresses",
        ["network.routes"] = "Get-NetRoute | Select-Object InterfaceIndex,DestinationPrefix,NextHop,RouteMetric,Protocol",
        ["network.profiles"] = "Get-NetConnectionProfile | Select-Object Name,InterfaceAlias,InterfaceIndex,NetworkCategory,IPv4Connectivity,IPv6Connectivity",
        ["network.vpn"] = "Get-VpnConnection | Select-Object Name,ServerAddress,TunnelType,ConnectionStatus,SplitTunneling",
        ["network.shares"] = "Get-SmbShare | Select-Object Name,Path,Description,ScopeName,Special",
        ["accounts.users"] = "Get-LocalUser | Select-Object Name,Enabled,LastLogon,PasswordRequired,PrincipalSource",
        ["accounts.groups"] = "Get-LocalGroup | Select-Object Name,Description,PrincipalSource",
        ["locale.timezone"] = "Get-TimeZone | Select-Object Id,DisplayName,BaseUtcOffset,SupportsDaylightSavingTime",
        ["locale.languages"] = "Get-WinUserLanguageList | Select-Object LanguageTag,LocalizedName,EnglishName,InputMethodTips,Spellchecking,Handwriting",
        ["locale.culture"] = "Get-Culture | Select-Object Name,DisplayName,EnglishName",
        ["security.firewall"] = "Get-NetFirewallProfile | Select-Object Name,Enabled,DefaultInboundAction,DefaultOutboundAction",
        ["security.defender"] = "Get-MpComputerStatus | Select-Object AMServiceEnabled,AntivirusEnabled,RealTimeProtectionEnabled,AntivirusSignatureVersion,AntivirusSignatureLastUpdated",
        ["security.certificates"] = "Get-ChildItem Cert:\\CurrentUser\\My | Select-Object Subject,Issuer,Thumbprint,NotBefore,NotAfter,HasPrivateKey",
        ["security.bitlocker"] = "Get-BitLockerVolume | Select-Object MountPoint,VolumeStatus,ProtectionStatus,EncryptionPercentage,EncryptionMethod",
        ["services.status"] = "Get-Service | Select-Object Name,DisplayName,Status,StartType",
        ["tasks.scheduler"] = "Get-ScheduledTask | Select-Object TaskName,TaskPath,State,Author",
        ["processes.list"] = "Get-Process | Select-Object Id,ProcessName,Responding,CPU,WorkingSet64,StartTime",
        ["events.channels"] = "Get-WinEvent -ListLog Application,System | Select-Object LogName,RecordCount,IsEnabled,LastWriteTime,FileSize,MaximumSizeInBytes",
        ["apps.startup"] = "Get-CimInstance Win32_StartupCommand | Select-Object Name,Command,Location",
        ["system.features"] = "Get-WindowsOptionalFeature -Online | Select-Object FeatureName,State",
        ["virtualization.host"] = "Get-CimInstance Win32_ComputerSystem | Select-Object Manufacturer,Model,HypervisorPresent,TotalPhysicalMemory",
        ["development.wsl"] = "Get-ItemProperty HKCU:\\Software\\Microsoft\\Windows\\CurrentVersion\\Lxss\\* | Select-Object DistributionName,Version,BasePath"
    };
    public static IReadOnlyCollection<string> Names => Queries.Keys.ToArray();
    private const int MaxBytes = 12000, MaxItems = 500;
    private static readonly JsonSerializerOptions Relaxed = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private static JsonElement StartupSummary(JsonElement item)
    {
        static string? Field(JsonElement item, string name) =>
            item.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        string command = Field(item, "Command")?.Trim() ?? "";
        // Em caso de dúvida não repassar a linha de comando. O nome do executável basta para o inventário.
        string? executable = null;
        var match = System.Text.RegularExpressions.Regex.Match(command,
            """(?i)^(?:"(?<exe>[^"]+\.exe)"|(?<exe>[^\s"]+\.exe))(?:\s|$)""");
        if (match.Success) executable = Path.GetFileName(match.Groups["exe"].Value);
        return JsonSerializer.SerializeToElement(new { Name = Field(item, "Name"), Executable = executable, Location = Field(item, "Location") });
    }

    private static DesktopActionResult Page(JsonElement root, bool startup, int offset)
    {
        const string method = "Windows/PowerShell/query";
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("available", out var available)
            || available.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) throw new JsonException();
        if (!available.GetBoolean())
            return new("""{"available":false,"error":"Consulta indisponível."}""", Success: false, Status: DesktopStatus.Blocked, Method: method);
        if (!root.TryGetProperty("data", out var rows) || rows.ValueKind != JsonValueKind.Array) throw new JsonException();
        int count = rows.GetArrayLength();
        bool limited = root.TryGetProperty("truncated", out var cut) && cut.ValueKind == JsonValueKind.True;
        bool known = root.TryGetProperty("total", out var size);
        int total = known ? size.GetInt32() : checked(offset + count + (limited ? 1 : 0));
        if (total < 0 || count > Math.Max(0, total - offset)) throw new JsonException();

        var data = new List<JsonElement>();
        int bytes = 256; // folga para os campos do envelope e o cursor
        foreach (var row in rows.EnumerateArray())
        {
            if (row.ValueKind != JsonValueKind.Object) throw new JsonException();
            var item = startup ? StartupSummary(row) : row;
            bytes += JsonSerializer.SerializeToUtf8Bytes(item, Relaxed).Length + 1;
            if (bytes > MaxBytes || data.Count >= MaxItems) break;
            data.Add(item);
        }
        int omitted = Math.Max(0, total - offset - data.Count);
        bool partial = limited || omitted > 0;
        int? next = omitted > 0 && data.Count > 0 ? offset + data.Count : null;
        var text = JsonSerializer.Serialize(new { available = true, truncated = partial, offset, total,
            totalIsMinimum = !known && limited, omitted, next, data }, Relaxed);
        return new(text, Success: !partial, Status: partial ? DesktopStatus.Partial : DesktopStatus.Done, Method: method);
    }

    public async Task<DesktopActionResult?> TryExecuteAsync(DesktopActionRequest request, CancellationToken ct)
    {
        if (request.Action != "system") return null;
        if (request.Op == "windows_query_catalog")
            return new(JsonSerializer.Serialize(Names), Method: "Windows/query-catalog");
        if (request.Op != "windows_query" || request.Name is null || !Queries.TryGetValue(request.Name, out var query))
            return null;
        // "value" pode repetir o cursor numérico "next". Nenhum texto livre entra no script.
        int offset = 0;
        if (request.Value is { Length: > 0 } cursor && (!int.TryParse(cursor, System.Globalization.NumberStyles.None,
            System.Globalization.CultureInfo.InvariantCulture, out offset) || offset > 1_000_000))
            return new("Cursor de consulta inválido.", Success: false, Status: DesktopStatus.Blocked, Method: "Windows/PowerShell/query");
        string script = "try { $offset=" + offset.ToString(System.Globalization.CultureInfo.InvariantCulture) +
            ";$total=0;$data=@(& { " + query + " } | ForEach-Object { $total++; if ($total -gt $offset -and $total -le ($offset+500)) { $_ } });" +
            "@{available=$true;total=$total;data=$data} | ConvertTo-Json -Depth 6 -Compress } " +
            "catch { @{available=$false;errorType=$_.Exception.GetType().Name;errorId=$_.FullyQualifiedErrorId} | ConvertTo-Json -Compress }";
        var result = await run(script, ct).ConfigureAwait(false);
        if (result.ExitCode != 0 || result.Truncated)
            return new("Consulta Windows não produziu resultado completo. Use ferramentas gerais para diagnosticar.",
                Success: false, Status: DesktopStatus.Blocked, Method: "Windows/PowerShell/query");
        try
        {
            using var json = JsonDocument.Parse(result.Stdout);
            return Page(json.RootElement, request.Name == "apps.startup", offset);
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException or OverflowException)
        {
            return new("Resposta da consulta não foi validada; nenhuma configuração foi alterada.",
                Success: false, Status: DesktopStatus.Failed, Method: "Windows/PowerShell/query");
        }
    }
}
