using Windows.Security.Credentials;
using WinStatusBar.Core.Ai;
using WinStatusBar.Core.Settings;

namespace WinStatusBar.Services;

/// <summary>Chaves do cofre local. Apenas serviços fixos admitem leitura sem o perfil e o endereço.</summary>
internal static class ApiKeyStore
{
    private static int _generation;
    public static int Generation => Volatile.Read(ref _generation);
    public static event Action<string>? Changed;

    public static string? Get(string resource) => ApiCredentials.FixedKey(resource);
    public static string? Get(CustomApi api) => ApiCredentials.IsCustom(api.Resource)
        ? ApiCredentials.Resolve(api.Resource, api.Kind, api.BaseUrl)?.Key : null;

    /// <summary>Há credencial para o recurso? Não lê a senha (só a lista do Cofre).</summary>
    public static bool Exists(string resource)
    {
        try { return new PasswordVault().FindAllByResource(resource).Any(c => c.UserName == "api-key"); }
        catch { return false; }
    }

    public static bool Exists(CustomApi api) => ApiCredentials.Exists(api);

    public static void Set(string? key, string resource) => Set(key, resource, null, null);

    public static void Set(string? key, string resource, string? kind, string? baseUrl)
    {
        ApiCredentials.Write(resource, kind, baseUrl, key);
        Interlocked.Increment(ref _generation);
        if (resource is not ("WinStatusBar.OpenAiBilling" or "WinStatusBar.AnthropicAdmin"))
            CodexIasComponent.NotifyModelsChanged();
        Changed?.Invoke(resource);
    }
}
