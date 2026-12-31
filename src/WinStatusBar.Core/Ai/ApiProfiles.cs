using WinStatusBar.Core.Settings;

namespace WinStatusBar.Core.Ai;

/// <summary>Trocar de perfil e salvar o perfil anterior são operações independentes.</summary>
public static class ApiProfiles
{
    public static void Save(AppSettings s)
    {
        if (!ApiCredentials.IsCustom(s.ApiCredentialResource)) return;
        var entry = s.CustomApis.FirstOrDefault(a => a.Resource == s.ApiCredentialResource);
        if (entry is null)
        {
            if (string.IsNullOrWhiteSpace(s.ApiBaseUrl) && string.IsNullOrWhiteSpace(s.ApiName)) return;
            entry = new CustomApi { Resource = s.ApiCredentialResource };
            s.CustomApis.Add(entry);
        }
        entry.Name = s.ApiName; entry.Kind = s.ApiKind; entry.BaseUrl = s.ApiBaseUrl; entry.DefaultModel = s.ApiDefaultModel;
    }

    public static void Select(AppSettings s, CustomApi api)
    {
        if (!ApiCredentials.IsCustom(api.Resource)) return;
        s.ApiName = api.Name; s.ApiKind = api.Kind; s.ApiBaseUrl = api.BaseUrl; s.ApiDefaultModel = api.DefaultModel;
        s.ApiCredentialResource = api.Resource;
        s.ApiCredentialEndpoint = string.Empty; // Apenas o cofre pode confirmar o vínculo.
        s.CommandModels.Remove("api"); s.CommandEfforts.Remove("api");
    }

    public static void Remove(AppSettings s, CustomApi api)
    {
        s.CustomApis.RemoveAll(a => a.Resource == api.Resource);
        s.CustomApisMigrated = true;
        if (s.ApiCredentialResource != api.Resource) return;
        if (s.CustomApis.FirstOrDefault(a => ApiCredentials.IsCustom(a.Resource)) is { } other) Select(s, other);
        else
        {
            Select(s, new CustomApi());
            if (s.CommandTarget == "api") s.CommandTarget = string.Empty;
        }
    }
}
