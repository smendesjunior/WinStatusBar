namespace WinStatusBar.Core.Ai;

public static class AudioEndpointChange
{
    public static DesktopActionResult Apply(string captured, Func<string> current, Func<DesktopActionResult> writeAndVerify)
    {
        if (string.IsNullOrWhiteSpace(captured) || current() != captured)
            return new("A saída padrão de áudio mudou. Nenhuma alteração solicitada.", Success: false, Status: DesktopStatus.Blocked);
        var result = writeAndVerify();
        if (!result.Success) return result;
        try { if (current() == captured) return result; }
        catch (System.Runtime.InteropServices.COMException) { }
        return new("O valor foi relido na saída original, mas a saída padrão mudou ou ficou indisponível. Confira o áudio antes de repetir.",
            Success: false, Status: DesktopStatus.Partial, Method: "CoreAudio/endpoint");
    }
}
