using WinStatusBar.Core.Settings;

namespace WinStatusBar.Core.Ai;

/// <summary>Reserva do Enter. O compositor já pode receber outro texto e outros arquivos durante a preparação.</summary>
public sealed class ChatTurn(string prompt, string destination, object? conversation, IEnumerable<string> files,
    bool web, bool allowEdits, bool context, bool fromComposer)
{
    public string Prompt { get; } = prompt;
    public string Destination { get; } = destination;
    public IReadOnlyList<string> Files { get; } = Array.AsReadOnly(files.ToArray());
    public bool Web { get; } = web;
    public bool AllowEdits { get; } = allowEdits;
    public bool Context { get; } = context;
    public bool FromComposer { get; } = fromComposer;

    public bool IsCurrent(object? ticket, object? current, string selected, bool closing, CancellationToken ct) =>
        !closing && !ct.IsCancellationRequested && ReferenceEquals(this, ticket) &&
        ReferenceEquals(conversation, current) && Destination == selected;
}

/// <summary>Uma geração por ativação de Editar. Religar nunca reativa o token de uma operação revogada.</summary>
public sealed class ChatEditPermission : IDisposable
{
    // Criação e revogação na thread da interface. As ações e o STA recebem o token vinculado.
    private volatile CancellationTokenSource? _grant;
    public bool Enabled
    {
        get => _grant != null;
        set
        {
            if (value) { _grant ??= new(); return; }
            var old = _grant;
            _grant = null;
            old?.Cancel();
            old?.Dispose();
        }
    }

    public CancellationTokenSource StartCommand(bool writes) => writes
        ? CancellationTokenSource.CreateLinkedTokenSource(_grant?.Token ?? new CancellationToken(true))
        : new CancellationTokenSource();

    public void Dispose() => Enabled = false;
}

/// <summary>Identidade não secreta das configurações que podem invalidar um catálogo ou um envio.</summary>
public readonly record struct ChatProfile(string Kind, string Endpoint, string Resource, string Model, string GeminiAuth, int Generation)
{
    public static ChatProfile Capture(AppSettings settings, int generation) =>
        new(settings.ApiKind, settings.ApiBaseUrl, settings.ApiCredentialResource, settings.ApiDefaultModel, settings.GeminiAuth, generation);
}

public static class ChatSummary
{
    public const int MaxCalls = 3;
    public static bool CanRequest(AppSettings settings, ChatProfile? original, int generation, int calls) =>
        settings.CommandSaveHistory && settings.CommandAiHistorySummary && calls < MaxCalls &&
        original == ChatProfile.Capture(settings, generation);

    // Em APIs, reutiliza o limite de 256 tokens das chamadas curtas.
    public static AgentPrompt.Options Options(AgentPrompt.Target target) =>
        AgentPrompt.Options.None with { Ephemeral = true, TitleOnly = target == AgentPrompt.Target.Api };
}
