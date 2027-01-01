using System.Globalization;
using System.Text.RegularExpressions;

namespace WinStatusBar.Core.Ai;

/// <summary>
/// Tempo que o modelo da IA local fica carregado depois do último uso, no formato do keep_alive do Ollama, que a barra
/// envia em cada pedido. O próprio Ollama faz o resto: carrega sob demanda, só começa a contar quando a resposta termina,
/// reinicia a contagem a cada uso e libera a GPU (ou a memória) quando o tempo acaba.
///  • "0" libera logo após responder; valor negativo ("-1") mantém carregado; padrão de 5 minutos;
///  • formato: "30s", "5m", "1h", "1h30m"; número puro = segundos.
/// </summary>
public static class LocalKeepAlive
{
    public const string DefaultValue = "5m";
    public static readonly TimeSpan Default = TimeSpan.FromMinutes(5);

    /// <summary>Opções oferecidas nas configurações (valores no formato do Ollama).</summary>
    public static readonly IReadOnlyList<string> Choices = ["0", "1m", "5m", "15m", "30m", "1h", "-1"];

    private static readonly Regex Part = new(@"\G([0-9]+(?:\.[0-9]+)?)(ms|s|m|h)", RegexOptions.CultureInvariant);

    /// <summary>Converte no formato do Ollama. null = manter carregado; valor inválido = padrão (5 min).</summary>
    public static TimeSpan? Parse(string? value) => TryParse(value, out var result) ? result : Default;

    /// <summary>Valor guardado nas configurações: válido no formato do Ollama, senão o padrão.</summary>
    public static string Normalize(string? value) => TryParse(value, out _) ? value!.Trim().ToLowerInvariant() : DefaultValue;

    private static bool TryParse(string? value, out TimeSpan? result)
    {
        result = Default;
        string text = (value ?? "").Trim().ToLowerInvariant();
        if (text.Length == 0) return false;
        bool negative = text.StartsWith('-');
        string body = negative ? text[1..] : text;
        long ticks = 0;
        bool Append(decimal value, long unit)
        {
            if (value < 0 || value > (long.MaxValue - ticks) / (decimal)unit) return false;
            ticks += (long)(value * unit);
            return true;
        }
        if (decimal.TryParse(body, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out decimal seconds))
        {
            if (!Append(seconds, TimeSpan.TicksPerSecond)) return false;
        }
        else
        {
            int end = 0;
            foreach (Match m in Part.Matches(body))
            {
                long unit = m.Groups[2].Value switch
                {
                    "ms" => TimeSpan.TicksPerMillisecond, "s" => TimeSpan.TicksPerSecond,
                    "m" => TimeSpan.TicksPerMinute, _ => TimeSpan.TicksPerHour
                };
                if (!decimal.TryParse(m.Groups[1].Value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var n)
                    || !Append(n, unit)) return false;
                end += m.Length;
            }
            if (end == 0 || end != body.Length) return false;
        }
        result = negative && ticks > 0 ? null : TimeSpan.FromTicks(ticks);
        return true;
    }

    public static string Describe(string? value) => Parse(value) switch
    {
        null => "Sempre carregado",
        { Ticks: 0 } => "Libera logo após responder",
        var t => Short(t.Value) + " sem uso",
    };

    public static string Short(TimeSpan t) =>
        t.TotalHours >= 1 && t.TotalMinutes % 60 == 0 ? $"{t.TotalHours:0} h"
        : t.TotalMinutes >= 1 && t.TotalSeconds % 60 == 0 ? $"{t.TotalMinutes:0} min"
        : $"{t.TotalSeconds:0} s";

    /// <summary>Valor para o campo keep_alive da API do Ollama: número = segundos; texto = duração ("5m", "-1").</summary>
    public static object OllamaValue(string? value)
    {
        string text = Normalize(value);
        return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double seconds) ? seconds : text;
    }
}
