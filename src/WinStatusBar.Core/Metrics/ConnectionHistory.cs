using System.Text.Json;
using System.Text.Json.Serialization;

namespace WinStatusBar.Core.Metrics;

[Flags]
public enum ConnectionMedia { Disconnected = 0, Wifi = 1, Ethernet = 2, Other = 4, Gap = 8 }
public readonly record struct ConnectionPeriod(DateTimeOffset Start, DateTimeOffset End, ConnectionMedia Media);
internal sealed record ConnectionLog(bool Enabled, List<ConnectionPeriod> Periods);

[JsonSerializable(typeof(ConnectionLog))]
internal partial class ConnectionLogJson : JsonSerializerContext;

/// <summary>Somente intervalos e tipos de conexão. Não persiste detalhes da rede nem faz novas consultas.</summary>
public sealed class ConnectionHistory
{
    private readonly Lock _gate = new();
    private readonly string _file;
    private readonly List<ConnectionPeriod> _periods = [];
    private DateTimeOffset _saved;
    private bool _gap = true, _enabled, _error;

    public ConnectionHistory(string file, DateTimeOffset now)
    {
        _file = file;
        if (!File.Exists(_file)) return;
        try
        {
            if (new FileInfo(file).Length > 64 * 1024) throw new InvalidDataException();
            var log = JsonSerializer.Deserialize(File.ReadAllBytes(file), ConnectionLogJson.Default.ConnectionLog);
            if (log?.Periods is null) throw new InvalidDataException();
            _periods.AddRange(log.Periods.Where(p => p.Start <= p.End && p.End <= now &&
                (int)p.Media is >= 0 and <= 8).OrderBy(p => p.End).TakeLast(100));
            _enabled = log.Enabled;
            if (Trim(now)) Save(now);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        {
            _error = true;
        }
    }

    public void SetEnabled(bool enabled, DateTimeOffset now)
    {
        lock (_gate)
        {
            _enabled = enabled;
            _gap = true;
            Trim(now);
            Save(now);
        }
    }

    public void Clear(DateTimeOffset now)
    {
        lock (_gate)
        {
            _periods.Clear();
            Save(now);
        }
    }

    public (bool Enabled, bool Error, ConnectionPeriod[] Periods) Snapshot(DateTimeOffset now)
    {
        lock (_gate)
        {
            if (Trim(now) && !_enabled) Save(now);
            return (_enabled, _error, _periods.ToArray());
        }
    }

    public void Observe(NetworkSample sample, DateTimeOffset now, bool resumed)
    {
        lock (_gate)
        {
            if (!_enabled)
            {
                if (_periods.Count > 0 && now - _saved >= TimeSpan.FromMinutes(1) && Trim(now)) Save(now);
                return;
            }
            ConnectionMedia media = sample.AllInterfaces.Count == 0 ? ConnectionMedia.Gap : ConnectionMedia.Disconnected;
            foreach (var link in sample.AllInterfaces)
                if (link.IsUp && link.IsHardware && !link.IsFilter && link.ConnectorPresent && link.Type is not (24 or 131))
                    media |= link.Type switch { 71 => ConnectionMedia.Wifi, 6 => ConnectionMedia.Ethernet, _ => ConnectionMedia.Other };

            if (_periods.Count > 0 && now < _periods[^1].End) _periods.Clear();
            var previous = _periods.Count == 0 ? (ConnectionPeriod?)null : _periods[^1];
            bool interrupted = _gap || resumed || (previous is { } p && (now - p.End).TotalSeconds > 20);
            _gap = false;
            bool changed = interrupted || previous?.Media != media;
            if (previous is { } last)
            {
                if (interrupted && now > last.End)
                    Append(last.End, now, ConnectionMedia.Gap);
                else _periods[^1] = last with { End = now };
            }
            Append(now, now, media);
            Trim(now);
            if (changed || (now - _saved).TotalMinutes >= 1) Save(now);
        }
    }

    private void Append(DateTimeOffset start, DateTimeOffset end, ConnectionMedia media)
    {
        if (_periods.Count > 0 && _periods[^1].Media == media)
            _periods[^1] = _periods[^1] with { End = end };
        else _periods.Add(new(start, end, media));
    }

    private bool Trim(DateTimeOffset now)
    {
        DateTimeOffset cutoff = now.AddHours(-24);
        int before = _periods.Count;
        _periods.RemoveAll(p => p.End < cutoff);
        if (_periods.Count > 100) _periods.RemoveRange(0, _periods.Count - 100);
        if (_periods.Count == 0 || _periods[0].Start >= cutoff) return before != _periods.Count;
        _periods[0] = _periods[0] with { Start = cutoff };
        return true;
    }

    private void Save(DateTimeOffset now)
    {
        string temp = _file + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
            File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(new ConnectionLog(_enabled, _periods),
                ConnectionLogJson.Default.ConnectionLog));
            File.Move(temp, _file, overwrite: true);
            _error = false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _error = true;
            try { File.Delete(temp); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
        _saved = now;
    }
}
