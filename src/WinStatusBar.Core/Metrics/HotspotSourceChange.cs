namespace WinStatusBar.Core.Metrics;

public static class HotspotSourceChange
{
    public static async Task<(T Source, string? Error)> SwitchAsync<T>(T previous, T selected, Func<T, bool?> on,
        Func<T, Task<string?>> stop, Func<T, Task<string?>> start)
    {
        bool stopped = false;
        try
        {
            switch (on(previous))
            {
                case false: return (selected, null);
                case null: return (previous, "Aguarde o Windows confirmar o estado do hotspot.");
            }
            string? error = await stop(previous);
            stopped = on(previous) == false;
            if (error is not null || !stopped)
                return (previous, (stopped ? "Hotspot interrompido. " : "") + "Parada não confirmada. " + error);
            error = await start(selected);
            if (error is null && on(selected) == true) return (selected, null);
            return (selected, "Hotspot interrompido. O Windows não confirmou o início na nova conexão. " + error);
        }
        catch (Exception ex)
        {
            return (stopped ? selected : previous, (stopped ? "Hotspot interrompido. " : "Troca de conexão não confirmada. ") + ex.Message);
        }
    }
}
