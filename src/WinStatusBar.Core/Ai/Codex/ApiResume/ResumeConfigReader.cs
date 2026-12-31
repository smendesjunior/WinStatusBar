using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace WinStatusBar.Core.Ai.Codex.ApiResume;

/// <summary>
/// Leitor conservador do subconjunto TOML usado pelo Codex. Lê chaves pontuadas, tabelas, listas e textos
/// com comentários. Recusa estruturas não reconhecidas em vez de substituir exclusões por uma lista incompleta.
/// </summary>
internal sealed class ResumeConfigReader(string text)
{
    private readonly Dictionary<string, object> _values = new(StringComparer.Ordinal);
    private readonly HashSet<string> _tables = new(StringComparer.Ordinal);
    private int _pos;
    private char Current => _pos < text.Length ? text[_pos] : '\0';
    private static FormatException Invalid() => new("config.toml");

    public CodexConfigFacts Read()
    {
        string table = "";
        while (true)
        {
            Skip(lines: true);
            if (_pos == text.Length) break;
            if (Take('['))
            {
                bool array = Take('[');
                table = Key();
                Require(']');
                if (array)
                {
                    Require(']');
                    if (table is "shell_environment_policy" or "profiles" || table.StartsWith("profiles\0", StringComparison.Ordinal))
                        throw Invalid();
                    table += "\0" + _pos;
                }
                if (!_tables.Add(table)) throw Invalid();
                table += "\0";
            }
            else ReadEntry(table, 0);
            Skip(lines: false);
            if (_pos != text.Length && !Take('\n')) throw Invalid();
        }

        string? Get(string key) => !_values.TryGetValue(key, out var value) ? null :
            value is string s && !string.IsNullOrWhiteSpace(s) && !s.Any(char.IsControl) ? s : throw Invalid();
        string? profile = Get("profile");
        var exclusions = new List<string>();
        bool forced = false;
        foreach (var prefix in profile is null ? new[] { "" } : new[] { "", "profiles\0" + profile + "\0" })
        {
            if (Get(prefix + "forced_login_method") is { } method)
            {
                if (method.Equals("chatgpt", StringComparison.OrdinalIgnoreCase)) forced = true;
                else if (method != "api") throw Invalid();
            }
            if (_values.ContainsKey(prefix + "shell_environment_policy")) throw Invalid();
            if (!_values.TryGetValue(prefix + "shell_environment_policy\0exclude", out var list)) continue;
            if (list is not List<object> array) throw Invalid();
            foreach (var item in array)
            {
                if (item is not string name || name.Any(char.IsControl)) throw Invalid();
                if (!exclusions.Contains(name, StringComparer.Ordinal)) exclusions.Add(name);
            }
        }
        return new CodexConfigFacts(exclusions, forced) { Profile = profile, ModelProvider = Get("model_provider") };
    }

    private void ReadEntry(string prefix, int depth)
    {
        string key = prefix + Key();
        Require('=');
        Skip(false);
        if (Current == '{')
        {
            if (!_tables.Add(key)) throw Invalid();
            Value(key + "\0", depth);
        }
        else if (!_values.TryAdd(key, Value(key + "\0", depth))) throw Invalid();
    }

    private string Key()
    {
        var parts = new List<string>();
        do
        {
            Skip(false);
            if (Current is '"' or '\'') parts.Add(Quoted());
            else
            {
                int start = _pos;
                while (char.IsAsciiLetterOrDigit(Current) || Current is '_' or '-') _pos++;
                if (_pos == start) throw Invalid();
                parts.Add(text[start.._pos]);
            }
            Skip(false);
        } while (Take('.'));
        return string.Join('\0', parts);
    }

    private object Value(string path, int depth)
    {
        if (depth > 48) throw Invalid();
        if (Current is '"' or '\'') return Quoted();
        if (Take('['))
        {
            var values = new List<object>();
            Skip(true);
            while (!Take(']'))
            {
                values.Add(Value(path + values.Count + "\0", depth + 1));
                Skip(true);
                if (Take(']')) break;
                Require(',');
                Skip(true);
            }
            return values;
        }
        if (Take('{'))
        {
            Skip(false);
            if (Take('}')) return false;
            while (true)
            {
                ReadEntry(path, depth + 1);
                Skip(false);
                if (Take('}')) return false;
                Require(',');
            }
        }
        int start = _pos;
        while (Current is not ('\0' or '\n' or '\r' or '#' or ',' or ']' or '}')) _pos++;
        string token = text[start.._pos].Trim();
        if (token is not ("true" or "false") && !Regex.IsMatch(token,
            @"^[+-]?(?:\d[\d_]*(?:\.[\d_]+)?(?:[eE][+-]?\d+)?|0x[\da-fA-F_]+|0o[0-7_]+|0b[01_]+|\d{4}-\d\d-\d\d(?:[Tt ][\d:.+-]+[Zz]?)?)$",
            RegexOptions.CultureInvariant)) throw Invalid();
        return false;
    }

    private string Quoted()
    {
        char quote = text[_pos++];
        bool multiline = _pos + 1 < text.Length && text[_pos] == quote && text[_pos + 1] == quote;
        if (multiline) _pos += 2;
        var output = new StringBuilder();
        while (_pos < text.Length)
        {
            char c = text[_pos++];
            if (c == quote)
            {
                if (!multiline) return output.ToString();
                if (_pos + 1 < text.Length && text[_pos] == quote && text[_pos + 1] == quote)
                {
                    _pos += 2;
                    return output.ToString();
                }
            }
            if (c == '\0' || !multiline && c is '\n' or '\r') throw Invalid();
            if (quote != '"' || c != '\\') { output.Append(c); continue; }
            if (_pos >= text.Length) throw Invalid();
            char escape = text[_pos++];
            if (escape is 'u' or 'U')
            {
                int count = escape == 'u' ? 4 : 8;
                if (text.Length - _pos < count || !int.TryParse(text.AsSpan(_pos, count), NumberStyles.HexNumber,
                    CultureInfo.InvariantCulture, out int scalar) || !Rune.IsValid(scalar) || scalar == 0) throw Invalid();
                output.Append(char.ConvertFromUtf32(scalar));
                _pos += count;
            }
            else if (multiline && escape is '\n' or '\r') Skip(true);
            else output.Append(escape switch
            {
                '"' or '\\' => escape, 'n' => '\n', 'r' => '\r', 't' => '\t', 'b' => '\b', 'f' => '\f',
                _ => throw Invalid(),
            });
        }
        throw Invalid();
    }

    private void Skip(bool lines)
    {
        while (true)
        {
            while (Current is ' ' or '\t' or '\r') _pos++;
            if (Current == '#') while (_pos < text.Length && Current != '\n') _pos++;
            if (!lines || !Take('\n')) return;
        }
    }

    private bool Take(char expected)
    {
        if (Current != expected) return false;
        _pos++;
        return true;
    }

    private void Require(char expected) { if (!Take(expected)) throw Invalid(); }
}
