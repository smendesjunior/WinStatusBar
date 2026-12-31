using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Xml.Linq;

namespace WinStatusBar.Core.Integration;

/// <summary>Permissão persistente e limitada ao leitor de temperatura. Nenhum driver ou serviço é instalado.</summary>
public static class SensorPermissionTask
{
    private const string TaskPrefix = "WinStatusBar CPU Sensor - ";
    public const string ExecutableName = "WinStatusBar.Sensors.exe";
    public static string ProtectedRoot => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "WinStatusBar", "Sensors");
    public static string CurrentSid { get { using var identity = WindowsIdentity.GetCurrent(); return identity.User!.Value; } }
    public const int DifferentAccount = 7;
    public const string AccountMessage = "Autorize com a mesma conta de administrador que abriu a barra. A tarefa usa a sessão interativa e o maior privilégio disponível dessa conta. Nenhuma tarefa foi alterada.";

    public static int ChangePermission(bool enable, string originSid) =>
        ForSameAccount(originSid, CurrentSid, enable ? EnableFromCurrentExecutable : Disable);

    internal static int ForSameAccount(string originSid, string currentSid, Action apply)
    {
        if (string.IsNullOrEmpty(originSid) || !StringComparer.Ordinal.Equals(originSid, currentSid)) return DifferentAccount;
        apply();
        return 0;
    }
    public static string TaskName => TaskPrefix + CurrentSid;
    public static bool IsAdministrator()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }
    internal static bool IsProtectedExecutable(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        try
        {
            string full = Path.GetFullPath(path);
            return full.StartsWith(Path.GetFullPath(ProtectedRoot) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                && Path.GetFileName(full).Equals(ExecutableName, StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }
    private static dynamic Connect()
    {
        dynamic service = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service")!)!;
        service.Connect();
        return service;
    }
    private static void Release(object? value) { if (value is not null && Marshal.IsComObject(value)) Marshal.ReleaseComObject(value); }
    public static bool IsEnabled()
    {
        object? service = null, folder = null, task = null;
        try
        {
            service = Connect(); folder = ((dynamic)service).GetFolder("\\"); task = ((dynamic)folder).GetTask(TaskName);
            dynamic definition = ((dynamic)task).Definition;
            return (bool)((dynamic)task).Enabled && definition.Actions.Count == 1
                && IsProtectedExecutable((string)definition.Actions[1].Path) && File.Exists((string)definition.Actions[1].Path)
                && (string)definition.Actions[1].Arguments == "--worker";
        }
        catch { return false; }
        finally { Release(task); Release(folder); Release(service); }
    }
    public static bool EnsureRunning()
    {
        object? service = null, folder = null, task = null;
        try
        {
            if (!IsEnabled()) return false;
            service = Connect(); folder = ((dynamic)service).GetFolder("\\"); task = ((dynamic)folder).GetTask(TaskName);
            if ((int)((dynamic)task).State != 4) ((dynamic)task).Run(null);
            return true;
        }
        catch { return false; }
        finally { Release(task); Release(folder); Release(service); }
    }
    internal static string BuildTaskXml(string executable, string sid)
    {
        if (!IsProtectedExecutable(executable)) throw new ArgumentException("O leitor deve estar na pasta protegida do WinStatusBar.");
        _ = new SecurityIdentifier(sid);
        XNamespace ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";
        XElement E(string name, object? value) => new(ns + name, value);
        return new XDocument(new XElement(ns + "Task", new XAttribute("version", "1.2"),
            E("RegistrationInfo", E("Description", global::WinStatusBar.Core.LocalizedText.T("Leitura da temperatura da CPU Lenovo para o WinStatusBar. Somente dados; não aceita comandos."))),
            E("Triggers", new XElement(ns + "LogonTrigger", E("Enabled", "true"), E("UserId", sid), E("Delay", "PT3S"))),
            E("Principals", new XElement(ns + "Principal", new XAttribute("id", "SensorUser"), E("UserId", sid), E("LogonType", "InteractiveToken"), E("RunLevel", "HighestAvailable"))),
            E("Settings", new object[] { E("MultipleInstancesPolicy", "IgnoreNew"), E("DisallowStartIfOnBatteries", "false"), E("StopIfGoingOnBatteries", "false"),
                E("AllowHardTerminate", "true"), E("StartWhenAvailable", "true"), E("RunOnlyIfNetworkAvailable", "false"),
                new XElement(ns + "IdleSettings", E("StopOnIdleEnd", "false"), E("RestartOnIdle", "false")),
                E("AllowStartOnDemand", "true"), E("Enabled", "true"), E("Hidden", "false"), E("RunOnlyIfIdle", "false"),
                E("WakeToRun", "false"), E("ExecutionTimeLimit", "PT0S"), E("Priority", "7"),
                new XElement(ns + "RestartOnFailure", E("Interval", "PT1M"), E("Count", "3")) }),
            new XElement(ns + "Actions", new XAttribute("Context", "SensorUser"), new XElement(ns + "Exec", E("Command", executable), E("Arguments", "--worker"), E("WorkingDirectory", Path.GetDirectoryName(executable)))))).ToString();
    }
    private static void SecureDirectory(string path)
    {
        var directory = Directory.CreateDirectory(path);
        if ((directory.Attributes & FileAttributes.ReparsePoint) != 0) throw new IOException(global::WinStatusBar.Core.LocalizedText.T("Pasta de sensores inválida."));
        var acl = new DirectorySecurity();
        var admins = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
        acl.SetOwner(admins);
        acl.SetAccessRuleProtection(true, false);
        foreach (var sid in new[] { admins, new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null) })
            acl.AddAccessRule(new FileSystemAccessRule(sid, FileSystemRights.FullControl, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        acl.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null), FileSystemRights.ReadAndExecute,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        directory.SetAccessControl(acl);
    }
    private static void EnableFromCurrentExecutable()
    {
        if (!IsAdministrator()) throw new UnauthorizedAccessException(global::WinStatusBar.Core.LocalizedText.T("É necessária autorização de administrador."));
        string source = Environment.ProcessPath!;
        string parent = Path.GetDirectoryName(ProtectedRoot)!;
        if (Directory.Exists(parent) && (File.GetAttributes(parent) & FileAttributes.ReparsePoint) != 0) throw new IOException(global::WinStatusBar.Core.LocalizedText.T("Pasta inválida."));
        SecureDirectory(parent);
        SecureDirectory(ProtectedRoot);
        string sourceDirectory = Path.GetDirectoryName(source)!;
        string target = SensorPackage.Capture(sourceDirectory).Stage(ProtectedRoot, SecureDirectory);
        string sid = CurrentSid;
        string descriptor = $"O:BAG:BAD:P(A;;GA;;;SY)(A;;GA;;;BA)(A;;GRGX;;;{sid})";
        string xml = BuildTaskXml(target, sid);
        object? service = null, folder = null, old = null, registered = null;
        try
        {
            service = Connect(); folder = ((dynamic)service).GetFolder("\\");
            try { old = ((dynamic)folder).GetTask(TaskName); }
            catch (Exception ex) when (ex is FileNotFoundException || (ex is COMException && (uint)ex.HResult == 0x80070002)) { }
            bool running = old is not null && (int)((dynamic)old).State == 4;
            bool enabled = old is not null && (bool)((dynamic)old).Enabled;
            // Only recreate our known action on recovery, never re-register arbitrary elevated XML.
            string? previous = old is null ? null : BuildTaskXml((string)((dynamic)old).Definition.Actions[1].Path, sid);
            object Register(string content) => ((dynamic)folder).RegisterTask(TaskName, content, 22, sid, null, 3, descriptor);
            ReplaceTask(
                () => registered = Register(xml),
                () =>
                {
                    // Updating a definition does not end an existing worker. Stop only after successful registration.
                    if (running)
                    {
                        ((dynamic)registered!).Stop(0);
                        if (!SpinWait.SpinUntil(() => (int)((dynamic)registered).State != 4, 5000))
                            throw new TimeoutException("O leitor anterior ainda está ativo.");
                    }
                    Release(((dynamic)registered!).Run(null));
                },
                () =>
                {
                    if (previous is null) { ((dynamic)folder).DeleteTask(TaskName, 0); return; }
                    var restored = Register(previous);
                    try
                    {
                        if (!enabled) ((dynamic)restored).Enabled = false;
                        if (running && (int)((dynamic)restored).State != 4) Release(((dynamic)restored).Run(null));
                    }
                    finally { Release(restored); }
                });
            try { PruneVersions(folder, Path.GetDirectoryName(target)!); } catch { } // A limpeza não invalida a autorização.
        }
        finally { Release(registered); Release(old); Release(folder); Release(service); }
    }
    internal static string[] ObsoleteVersions(IEnumerable<(string Name, DateTimeOffset Created)> versions,
        IEnumerable<string> active, DateTimeOffset now)
    {
        var keep = active.ToHashSet(StringComparer.OrdinalIgnoreCase);
        return versions.Where(v => v.Name.Length == 16 && v.Name.All(Uri.IsHexDigit) && !keep.Contains(v.Name))
            .OrderByDescending(v => v.Created)
            .Where((v, i) => now - v.Created >= TimeSpan.FromDays(30) || (i >= 2 && now - v.Created >= TimeSpan.FromDays(1)))
            .Select(v => v.Name).ToArray();
    }

    private static void PruneVersions(object folder, string currentVersion)
    {
        // A pasta é compartilhada por contas. Sem enumerar todas as referências, não removemos nenhuma versão.
        var active = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { Path.GetFileName(currentVersion) };
        void Preserve(string? path)
        {
            if (!IsProtectedExecutable(path)) return;
            var relative = Path.GetRelativePath(ProtectedRoot, path!);
            active.Add(relative.Split(Path.DirectorySeparatorChar)[0]);
        }
        foreach (dynamic task in ((dynamic)folder).GetTasks(1))
        {
            if (!((string)task.Name).StartsWith(TaskPrefix, StringComparison.OrdinalIgnoreCase)) continue;
            dynamic actions = task.Definition.Actions;
            if (actions.Count != 1 || !IsProtectedExecutable((string)actions[1].Path)) return;
            Preserve((string)actions[1].Path);
        }
        foreach (var reader in System.Diagnostics.Process.GetProcessesByName(Path.GetFileNameWithoutExtension(ExecutableName)))
            using (reader)
            {
                if (reader.MainModule?.FileName is not string path) return;
                Preserve(path);
            }

        var root = new DirectoryInfo(ProtectedRoot);
        if ((root.Attributes & FileAttributes.ReparsePoint) != 0) return;
        var versions = root.EnumerateDirectories().Where(dir => (dir.Attributes & FileAttributes.ReparsePoint) == 0)
            .Select(dir => (dir.Name, new DateTimeOffset(dir.CreationTimeUtc)));
        foreach (string name in ObsoleteVersions(versions, active, DateTimeOffset.UtcNow))
        {
            string path = Path.GetFullPath(Path.Combine(root.FullName, name));
            if (!root.FullName.Equals(Path.GetDirectoryName(path), StringComparison.OrdinalIgnoreCase) ||
                !File.Exists(Path.Combine(path, ExecutableName)) || !PlainTree(new DirectoryInfo(path))) continue;
            Directory.Delete(path, recursive: true);
        }

        static bool PlainTree(DirectoryInfo dir)
        {
            if ((dir.Attributes & FileAttributes.ReparsePoint) != 0) return false;
            foreach (var item in dir.EnumerateFileSystemInfos())
                if ((item.Attributes & FileAttributes.ReparsePoint) != 0 || item is DirectoryInfo child && !PlainTree(child)) return false;
            return true;
        }
    }


    internal static void ReplaceTask(Action register, Action start, Action restore)
    {
        register();
        try { start(); }
        catch (Exception failure)
        {
            try { restore(); }
            catch (Exception recovery) { throw new AggregateException("Não foi possível restaurar a tarefa anterior.", failure, recovery); }
            throw;
        }
    }
    private static void Disable()
    {
        if (!IsAdministrator()) throw new UnauthorizedAccessException();
        object? service = null, folder = null, task = null;
        try
        {
            service = Connect(); folder = ((dynamic)service).GetFolder("\\");
            try { task = ((dynamic)folder).GetTask(TaskName); ((dynamic)task).Stop(0); ((dynamic)folder).DeleteTask(TaskName, 0); }
            catch (Exception ex) when (ex is FileNotFoundException || (ex is COMException && (uint)ex.HResult == 0x80070002)) { }
        }
        finally { Release(task); Release(folder); Release(service); }
        // Somente arquivos do próprio leitor, sem seguir links e sem remover componentes usados por outras contas.
        if (!Directory.Exists(ProtectedRoot)) return;
        service = null; folder = null;
        try
        {
            service = Connect(); folder = ((dynamic)service).GetFolder("\\");
            foreach (dynamic other in ((dynamic)folder).GetTasks(1))
                if (((string)other.Name).StartsWith(TaskPrefix, StringComparison.Ordinal)) return;
        }
        finally { Release(folder); Release(service); }
        if (IsProtectedExecutable(Environment.ProcessPath)) return;
        if ((File.GetAttributes(ProtectedRoot) & FileAttributes.ReparsePoint) != 0) return;
        if (Directory.GetDirectories(ProtectedRoot, "*", SearchOption.AllDirectories)
            .Any(d => (File.GetAttributes(d) & FileAttributes.ReparsePoint) != 0)) return;
        string removalTarget = Path.GetFullPath(ProtectedRoot);
        string expected = Path.GetFullPath(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "WinStatusBar", "Sensors"));
        if (!removalTarget.Equals(expected, StringComparison.OrdinalIgnoreCase)) throw new IOException(global::WinStatusBar.Core.LocalizedText.T("Destino inválido."));
        try { Directory.Delete(removalTarget, recursive: true); } catch (IOException) { }
    }
}
