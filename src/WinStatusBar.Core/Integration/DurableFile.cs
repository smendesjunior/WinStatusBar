using System.Text;

namespace WinStatusBar.Core.Integration;

/// <summary>Publica no mesmo volume só depois que o conteúdo completo foi enviado ao disco.</summary>
internal static class DurableFile
{
    public static void Write(string file, string text, bool overwrite = true)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        string temp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(Encoding.UTF8.GetBytes(text));
                stream.Flush(flushToDisk: true);
            }
            File.Move(temp, file, overwrite);
        }
        finally
        {
            try { File.Delete(temp); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    // File.Exists também retorna false em caso de acesso negado. Nestes registros isso não é ausência.
    public static string? ReadIfPresent(string file)
    {
        try { return File.ReadAllText(file); }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return null; }
    }
}
