using System.Security.Cryptography;
using System.Text;
using Windows.Security.Credentials;
using WinStatusBar.Core.Settings;

namespace WinStatusBar.Core.Ai;

/// <summary>O vínculo fica no nome da entrada do cofre. O settings.json só indica o perfil solicitado.</summary>
public static class ApiCredentials
{
    private const string Prefix = "WinStatusBar.CommandApi";
    private const string Legacy = "api-key";
    private const string Bound = "api-key-bound-";
    private static readonly object Gate = new();
    private static readonly IVault WindowsVault = new Vault();

    public static bool IsCustom(string? resource) => resource == Prefix ||
        (resource is { Length: <= 128 } && resource.StartsWith(Prefix + ".", StringComparison.Ordinal)
         && resource.Length > Prefix.Length + 1 && resource[(Prefix.Length + 1)..].All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-'));

    public static bool IsOpenAi(string? kind, string? baseUrl) =>
        kind == "openai" && Endpoint(baseUrl) == "https://api.openai.com/v1";

    public static string? Endpoint(string? baseUrl)
    {
        if (!Uri.TryCreate(baseUrl?.Trim(), UriKind.Absolute, out var uri)
            || uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0
            || (uri.Scheme != "https" && !(uri.Scheme == "http" && uri.IsLoopback))) return null;
        return uri.AbsoluteUri.TrimEnd('/');
    }

    private static string? KnownEndpoint(string resource) => resource switch
    {
        "WinStatusBar.Ai.gemini" => "https://generativelanguage.googleapis.com/v1beta/openai",
        "WinStatusBar.Ai.deepseek" => "https://api.deepseek.com",
        "WinStatusBar.Ai.grok" => "https://api.x.ai/v1",
        _ => null,
    };

    private static bool Fixed(string resource) => KnownEndpoint(resource) is not null ||
        resource is "WinStatusBar.OpenAiBilling" or "WinStatusBar.AnthropicAdmin";

    private static string? User(string resource, string? kind, string? baseUrl)
    {
        if (kind is null && baseUrl is null && Fixed(resource)) return Legacy;
        if (kind is not ("openai" or "anthropic") || Endpoint(baseUrl) is not { } endpoint) return null;
        if (!IsCustom(resource)) return kind == "openai" && KnownEndpoint(resource) == endpoint ? Legacy : null;
        // A chave não participa do identificador. Um cadastro antigo sem vínculo precisa ser salvo de novo.
        return Bound + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{resource}\n{kind}\n{endpoint}")));
    }

    public static AgentPrompt.ApiConfig? Resolve(string resource, string kind, string baseUrl) =>
        Resolve(resource, kind, baseUrl, WindowsVault);

    internal static AgentPrompt.ApiConfig? Resolve(string resource, string kind, string baseUrl, IVault vault)
    {
        if (Endpoint(baseUrl) is not { } endpoint || User(resource, kind, endpoint) is not { } user) return null;
        return Read(resource, user, vault) is { Length: > 0 } key ? new(kind, endpoint, key, resource) : null;
    }

    public static string? FixedKey(string resource) => Fixed(resource) ? Read(resource, Legacy, WindowsVault) : null;

    private static string? Read(string resource, string user, IVault vault)
    {
        try { lock (Gate) return vault.Read(resource, user); }
        catch { return null; } // Sem autorização verificável, não envia. A gravação nunca trata erro de leitura como ausência.
    }

    public static bool Exists(CustomApi api)
    {
        if (!IsCustom(api.Resource) || User(api.Resource, api.Kind, api.BaseUrl) is not { } user) return false;
        try { lock (Gate) return WindowsVault.Users(api.Resource).Contains(user); }
        catch { return false; }
    }

    public enum State { Absent, Available, NeedsBinding, Unavailable }

    public static State Status(string resource, string? kind = null, string? baseUrl = null) =>
        Status(resource, kind, baseUrl, WindowsVault);

    internal static State Status(string resource, string? kind, string? baseUrl, IVault vault)
    {
        if (!IsCustom(resource) && !Fixed(resource)) return State.Absent;
        try
        {
            lock (Gate)
            {
                var users = vault.Users(resource);
                if (!users.Any(Managed)) return State.Absent;
                if (User(resource, kind, baseUrl) is not { } user || !users.Contains(user)) return State.NeedsBinding;
                return string.IsNullOrEmpty(vault.Read(resource, user)) ? State.Unavailable : State.Available;
            }
        }
        catch { return State.Unavailable; }
    }

    private static bool Managed(string user) => user == Legacy || user.StartsWith(Bound, StringComparison.Ordinal);

    public static void Write(string resource, string? kind, string? baseUrl, string? key) =>
        Write(resource, kind, baseUrl, key, WindowsVault);

    internal static void Write(string resource, string? kind, string? baseUrl, string? key, IVault vault)
    {
        bool remove = string.IsNullOrWhiteSpace(key);
        var user = User(resource, kind, baseUrl);
        if ((!IsCustom(resource) && (!Fixed(resource) || kind is not null || baseUrl is not null)) || (!remove && user is null))
            throw new ArgumentException("Selecione a API e informe uma URL HTTPS sem usuário, consulta ou fragmento. HTTP só é aceito em loopback.");
        lock (Gate)
        {
            try
            {
                string[] Users() => vault.Users(resource).Where(Managed).ToArray();
                var previous = Users().ToDictionary(u => u, u => vault.Read(resource, u));
                try
                {
                    if (!remove)
                    {
                        // Add substitui o mesmo par recurso/usuário. Nunca excluir a entrada antes de gravar.
                        vault.Add(resource, user!, key!.Trim());
                        if (vault.Read(resource, user!) != key.Trim()) throw new IOException();
                    }
                    foreach (var old in previous.Keys.Where(u => remove || u != user)) vault.Delete(resource, old);
                    var remaining = Users();
                    if (remove ? remaining.Length != 0 : remaining.Length != 1 || remaining[0] != user || vault.Read(resource, user!) != key!.Trim())
                        throw new IOException();
                }
                catch
                {
                    // Recupera também a troca que falhou depois de alterar o cofre.
                    foreach (var (old, value) in previous)
                        if (!Users().Contains(old) || vault.Read(resource, old) != value) vault.Add(resource, old, value);
                    if (!remove && !previous.ContainsKey(user!) && Users().Contains(user!)) vault.Delete(resource, user!);
                    throw;
                }
            }
            catch (Exception ex)
            {
                throw new IOException("O Cofre do Windows não confirmou a alteração da chave. Verifique o cadastro e tente novamente.", ex);
            }
        }
    }

    internal interface IVault
    {
        string[] Users(string resource);
        string Read(string resource, string user);
        void Add(string resource, string user, string key);
        void Delete(string resource, string user);
    }

    private sealed class Vault : IVault
    {
        public string[] Users(string resource)
        {
            try { return new PasswordVault().FindAllByResource(resource).Select(c => c.UserName).ToArray(); }
            catch (Exception ex) when (ex.HResult == unchecked((int)0x80070490)) { return []; } // ERROR_NOT_FOUND
        }

        public string Read(string resource, string user)
        {
            var credential = new PasswordVault().Retrieve(resource, user);
            credential.RetrievePassword();
            return credential.Password;
        }

        public void Add(string resource, string user, string key) => new PasswordVault().Add(new PasswordCredential(resource, user, key));
        public void Delete(string resource, string user)
        {
            var vault = new PasswordVault();
            vault.Remove(vault.Retrieve(resource, user));
        }
    }
}
