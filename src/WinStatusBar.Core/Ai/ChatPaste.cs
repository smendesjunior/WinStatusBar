namespace WinStatusBar.Core.Ai;

/// <summary>O PNG só se torna um anexo depois da última validação na thread do compositor.</summary>
public static class ChatPaste
{
    private const ulong MaxBytes = 64 * 1024 * 1024;

    public static void CheckSize(ulong bytes, uint width, uint height)
    {
        if (bytes > MaxBytes || width == 0 || height == 0 || (ulong)width * height > 32_000_000)
            throw new InvalidDataException("Imagem muito grande ou inválida.");
    }

    public static async Task PublishAsync(Stream png, string directory, Func<bool> current, Action<string> attach)
    {
        if (!current()) return;
        CheckSize((ulong)png.Length, 1, 1);
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, Guid.NewGuid().ToString("N") + ".png");
        string temp = path + ".tmp";
        var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true);
        bool moved = false;
        try
        {
            using (output) await png.CopyToAsync(output);
            if (!current()) return;
            File.Move(temp, path);
            moved = true;
            attach(path);
        }
        finally { if (!moved) File.Delete(temp); }
    }
}
