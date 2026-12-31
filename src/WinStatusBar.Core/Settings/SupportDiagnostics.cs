using System.Runtime.InteropServices;

namespace WinStatusBar.Core.Settings;

/// <summary>Dados permitidos para suporte. O relatório local, com campos de texto livres, só é gerado sob pedido.</summary>
public sealed record SupportDiagnostics(Version Application, long? Build, Version Windows, Architecture SystemArchitecture,
    Version Runtime, Architecture ProcessArchitecture)
{
    public string Preview(bool local, Func<string> localReport) => local ? localReport() : Summary();

    public string Summary()
    {
        string build = Build is { } number ? $" · {number}" : "";
        return $"WinStatusBar {Application.ToString(3)}{build}\nWindows {Windows} ({SystemArchitecture})\n.NET {Runtime} ({ProcessArchitecture})";
    }
}
