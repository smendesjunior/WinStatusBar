using System.Security.Cryptography;
using System.Text.Json;

namespace CodexIAs;

/// <summary>Compara o conteúdo e o escopo sem reter as mensagens na sessão do provedor.</summary>
internal static class ConversationIdentity
{
    // O JSON preserva os limites entre os campos mesmo que o conteúdo inclua quebras de linha ou separadores.
    internal static string Hash(object value) => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value)));

    internal static string Scope(Conversation c) => Hash(new { c.Cwd, c.Rules, c.Actions, c.PermissionScope });

    internal static string History(string model, Conversation c) => Hash(new
    {
        model, c.Key, scope = Scope(c), messages = c.History.Select(h => new { h.Role, h.Content }),
    });

    /// <summary>Histórico que o Codex deve devolver após confirmar este turno, inclusive quando a resposta é uma ação.</summary>
    internal static string After(string model, Conversation c, string answer)
    {
        var history = c.History.ToList();
        if (c.PromptIsResult)
            history.Add((ConversationReader.Result, c.Prompt.StartsWith(ConversationReader.ResultPrefix, StringComparison.Ordinal)
                ? c.Prompt[ConversationReader.ResultPrefix.Length..] : c.Prompt));
        else history.Add(("user", c.Prompt));
        if (c.Actions && ActionProtocol.Parse(answer) is { } step)
        {
            var call = ActionProtocol.CallItem(step.Action, c.Cwd);
            string description = ConversationReader.DescribeCall(call["name"]!.GetValue<string>(), call["arguments"]!.GetValue<string>());
            history.Add((ConversationReader.Action, step.Text.Length == 0 ? description : step.Text + "\n" + description));
        }
        else history.Add(("assistant", answer.Trim()));
        return History(model, c with { History = history });
    }
}
