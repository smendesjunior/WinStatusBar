using System.Diagnostics;
using System.Globalization;
using System.Xml.Linq;

namespace WinStatusBar.Core.Metrics;

public sealed record WindowsBatterySpan(DateTimeOffset Start, DateTimeOffset End, double Percent, double EndPercent, bool Plugged, string State)
{
    public bool Charging => Plugged && EndPercent > Percent;
    public double LevelAt(DateTimeOffset time) => End <= Start ? Percent : Percent + (EndPercent - Percent) * Math.Clamp((time - Start).TotalSeconds / (End - Start).TotalSeconds, 0, 1);
}

public readonly record struct BatteryInterval(double? Percent, TimeSpan Covered, TimeSpan Charging, TimeSpan Plugged)
{
    public bool OnlyCharging => Covered > TimeSpan.Zero && Charging == Covered;
    public bool Mixed => (Charging > TimeSpan.Zero && !OnlyCharging) || (Plugged > TimeSpan.Zero && Plugged < Covered);
}

public readonly record struct BatteryActivity(DateTimeOffset Start, DateTimeOffset End, string State);

public sealed record WindowsBatteryReport(DateTimeOffset Generated, WindowsBatterySpan[] Spans)
{
    public BatteryActivity[] Activity { get; private init; } = Spans.Select(s => new BatteryActivity(s.Start, s.End, s.State)).ToArray();

    public static WindowsBatteryReport Parse(string xml)
    {
        var doc = XDocument.Parse(xml);
        XNamespace ns = "http://schemas.microsoft.com/battery/2012";
        static DateTimeOffset? Time(string? s) =>
            DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var d)
                && d.Year > 1 ? d : null;
        static double? Number(XElement e, string name) =>
            double.TryParse((string?)e.Attribute(name), NumberStyles.Float, CultureInfo.InvariantCulture, out var d)
                && double.IsFinite(d) && Math.Abs(d) < uint.MaxValue ? d : null;
        var generated = Time(doc.Root?.Element(ns + "ReportInformation")?.Element(ns + "ScanTime")?.Value)
            ?? throw new FormatException("Data do relatório de bateria inválida.");
        var entries = doc.Descendants(ns + "UsageEntry")
            .Select(e => (Entry: e, Start: Time((string?)e.Attribute("Timestamp"))))
            .Where(e => e.Start.HasValue && e.Start < generated).OrderBy(e => e.Start).ToArray();
        var spans = new List<WindowsBatterySpan>();
        var activity = new List<BatteryActivity>();
        for (int i = 0; i < entries.Length; i++)
        {
            var e = entries[i].Entry;
            string state = (string?)e.Attribute("EntryType") ?? "";
            if (state is not ("Active" or "Suspend" or "ConnectedStandby" or "ScreenOff")) continue;
            var start = entries[i].Start!.Value;
            if (!long.TryParse((string?)e.Attribute("Duration"), NumberStyles.Integer, CultureInfo.InvariantCulture, out long duration)
                || duration <= 0 || duration > TimeSpan.FromDays(8).Ticks) continue;
            // Recorte antes da soma para eliminar sobreposições e não ultrapassar o limite do calendário.
            var next = i + 1 < entries.Length ? entries[i + 1].Start!.Value : generated;
            long covered = Math.Min(duration, (next - start).Ticks);
            if (covered <= 0) continue;
            activity.Add(new(start, start.AddTicks(covered), state));
            if (Number(e, "FullChargeCapacity") is not double full || full <= 0 ||
                Number(e, "ChargeCapacity") is not double capacity || capacity < 0 || capacity > full ||
                Number(e, "Discharge") is not double discharge || capacity - discharge < 0 || capacity - discharge > full ||
                (string?)e.Attribute("Ac") is not ("0" or "1")) continue;
            double endCapacity = capacity - discharge * ((double)covered / duration);
            spans.Add(new(start, start.AddTicks(covered), capacity / full * 100, endCapacity / full * 100,
                (string?)e.Attribute("Ac") == "1", state));
        }
        return new(generated, spans.ToArray()) { Activity = activity.ToArray() };
    }

    public BatteryInterval Summarize(DateTimeOffset start, DateTimeOffset end)
    {
        long covered = 0, charging = 0, plugged = 0;
        double weighted = 0;
        foreach (var span in Spans)
        {
            var a = Max(span.Start, start);
            var b = Min(span.End, end);
            if (a >= b) continue;
            long ticks = (b - a).Ticks;
            weighted += (span.LevelAt(a) + span.LevelAt(b)) * 0.5 * ticks;
            covered += ticks;
            if (span.Charging) charging += ticks;
            if (span.Plugged) plugged += ticks;
        }
        return new(covered == 0 ? null : weighted / covered, TimeSpan.FromTicks(covered),
            TimeSpan.FromTicks(charging), TimeSpan.FromTicks(plugged));
    }

    public TimeSpan Duration(string? state, DateTimeOffset start, DateTimeOffset end)
        => TimeSpan.FromTicks(Activity.Where(s => state is null || s.State == state).Sum(s => Math.Max(0, (Min(s.End, end) - Max(s.Start, start)).Ticks)));
    private static DateTimeOffset Min(DateTimeOffset a, DateTimeOffset b) => a < b ? a : b;
    private static DateTimeOffset Max(DateTimeOffset a, DateTimeOffset b) => a > b ? a : b;
}

public static class WindowsBatteryHistory
{
    private static readonly HardwareCache<WindowsBatteryReport> Cache = new(TimeSpan.FromMinutes(2));
    public static Task<WindowsBatteryReport> ReadAsync() => Cache.GetAsync(ReadReportAsync);

    private static async Task<WindowsBatteryReport> ReadReportAsync()
    {
        string path = Path.Combine(Path.GetTempPath(), "WinStatusBar-battery-" + Guid.NewGuid().ToString("N") + ".xml");
        try
        {
            var start = new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "powercfg.exe"))
                { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (string arg in new[] { "/batteryreport", "/xml", "/duration", "7", "/output", path }) start.ArgumentList.Add(arg);
            using var process = Process.Start(start) ?? throw new IOException("Não foi possível consultar o histórico do Windows.");
            var output = process.StandardOutput.ReadToEndAsync();
            var error = process.StandardError.ReadToEndAsync();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            try { await process.WaitForExitAsync(timeout.Token); }
            catch (OperationCanceledException) { try { process.Kill(); } catch { } throw new IOException("A consulta do histórico do Windows excedeu o tempo limite."); }
            await Task.WhenAll(output, error);
            if (process.ExitCode != 0 || !File.Exists(path)) throw new IOException("O Windows não disponibilizou o relatório de bateria.");
            return WindowsBatteryReport.Parse(await File.ReadAllTextAsync(path));
        }
        finally { try { File.Delete(path); } catch { } }
    }
}
