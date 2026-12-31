using System.Security.Cryptography;
using System.Text;

namespace WinStatusBar.Core.Integration;

/// <summary>The immutable list and hashes used for naming are also used for verifying the staged copy.</summary>
internal sealed class SensorPackage
{
    private readonly string source;
    private readonly Dictionary<string, byte[]> hashes = new(StringComparer.OrdinalIgnoreCase);
    private readonly string version;

    internal static SensorPackage Capture(string source) => new(source);

    private SensorPackage(string source)
    {
        this.source = source;
        using var manifest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (string file in Directory.GetFiles(source, "*", new EnumerationOptions
            { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint })
            .OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
        {
            string name = Path.GetRelativePath(source, file);
            using var stream = File.OpenRead(file);
            byte[] hash = SHA256.HashData(stream);
            hashes.Add(name, hash);
            manifest.AppendData(Encoding.UTF8.GetBytes(name.ToLowerInvariant()));
            manifest.AppendData(hash);
        }
        if (!hashes.ContainsKey(SensorPermissionTask.ExecutableName)) throw Invalid();
        version = Convert.ToHexString(manifest.GetHashAndReset());
    }

    private static IOException Invalid() => new("Os arquivos do leitor mudaram ou estão incompletos. Tente novamente.");

    internal string Stage(string root, Action<string> secure)
    {
        string destination = Path.Combine(root, version[..16]);
        string staging = Path.Combine(root, ".staging-" + Guid.NewGuid().ToString("N"));
        if (!Directory.Exists(destination))
        {
            secure(staging);
            try
            {
                foreach (var (name, hash) in hashes)
                {
                    string target = Path.Combine(staging, name);
                    secure(Path.GetDirectoryName(target)!);
                    File.Copy(Path.Combine(source, name), target);
                    using var copy = File.OpenRead(target);
                    if (!SHA256.HashData(copy).SequenceEqual(hash)) throw Invalid();
                }
                if (Capture(source).version != version) throw Invalid();
                Directory.Move(staging, destination);
            }
            finally
            {
                if (Directory.Exists(staging) && !IsLink(staging)) Directory.Delete(staging, recursive: true);
            }
        }
        // Never patch or overwrite a previous worker's directory.
        if (IsLink(destination) || Capture(destination).version != version || Capture(source).version != version)
            throw Invalid();
        return Path.Combine(destination, SensorPermissionTask.ExecutableName);
    }

    private static bool IsLink(string path) => (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
}
