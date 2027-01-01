using System.Diagnostics;
using System.Security;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Xml.Linq;
using Microsoft.Win32;
using Windows.ApplicationModel;

namespace WinStatusBar.Core.Integration;

/// <summary>
/// Inicialização automática sem privilégios administrativos. Instalação tradicional: tarefa agendada "ao fazer
/// logon" da própria conta (o Windows dispara junto com a área de trabalho, sem o atraso que aplica aos itens de
/// HKCU\...\Run). Se a tarefa não puder ser criada, usa HKCU\...\Run como antes. MSIX/Store: StartupTask do manifesto.
/// </summary>
public static class StartupService
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "WinStatusBar";
    private const string LegacyTaskName = "WinStatusBar";
    internal static string NameFor(string sid) => LegacyTaskName + " - " + sid;

    public static string LastMethod { get; private set; } = "";

    public static void Set(bool enabled, string exePath) => Synchronize(enabled, exePath, explicitChange: false);

    /// <summary>Retorna o estado confirmado. A instalação e a inicialização normal preservam desativações manuais.</summary>
    public static bool Synchronize(bool wanted, string exePath, bool explicitChange)
    {
        if (PackageContext.IsPackaged)
        {
            var task = PackagedTask();
            if (wanted && task.State == StartupTaskState.Disabled)
                Task.Run(async () => await task.RequestEnableAsync()).GetAwaiter().GetResult();
            else if (!wanted && task.State == StartupTaskState.Enabled) task.Disable();
            return task.State is StartupTaskState.Enabled or StartupTaskState.EnabledByPolicy;
        }
        using var user = WindowsIdentity.GetCurrent();
        using var entries = new WindowsEntries();
        return Reconcile(entries, user.User!.Value, user.Name, exePath, wanted, explicitChange);
    }

    internal interface IEntries
    {
        string? Read(string name);
        bool Create(string name, string user, string exe);
        void Remove(string name);
        void Enable(string name);
        string? Run { get; set; }
    }

    private enum Registration { Missing, Foreign, Disabled, Enabled }

    // A tarefa antiga pode identificar a conta pelo nome, e o Agendador também pode devolver o SID.
    private static Registration Inspect(string? xml, string sid, string user, string exe)
    {
        if (xml is null) return Registration.Missing;
        XNamespace ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";
        bool Ours(string? id) => string.Equals(id, sid, StringComparison.OrdinalIgnoreCase)
            || string.Equals(id, user, StringComparison.OrdinalIgnoreCase);
        bool Disabled(XElement? e) => (string?)e?.Element(ns + "Enabled") is "false" or "0";
        var task = XDocument.Parse(xml).Root;
        var principals = task?.Element(ns + "Principals");
        var triggers = task?.Element(ns + "Triggers");
        var actions = task?.Element(ns + "Actions");
        var principal = principals?.Element(ns + "Principal");
        var trigger = triggers?.Element(ns + "LogonTrigger");
        var exec = actions?.Element(ns + "Exec");
        if (task?.Name != ns + "Task" || principals?.Elements().Count() != 1 || triggers?.Elements().Count() != 1
            || actions?.Elements().Count() != 1 || principal is null || trigger is null || exec is null
            || !Ours((string?)principal.Element(ns + "UserId")) || !Ours((string?)trigger.Element(ns + "UserId"))
            || (string?)principal.Element(ns + "LogonType") is not (null or "InteractiveToken")
            || (string?)principal.Element(ns + "RunLevel") is not (null or "LeastPrivilege")
            || !string.Equals((string?)exec.Element(ns + "Command"), exe, StringComparison.OrdinalIgnoreCase)
            || (string?)exec.Element(ns + "Arguments") != "--startup"
            || !string.Equals((string?)exec.Element(ns + "WorkingDirectory"), Path.GetDirectoryName(exe), StringComparison.OrdinalIgnoreCase))
            return Registration.Foreign;
        return Disabled(task.Element(ns + "Settings")) || Disabled(trigger) ? Registration.Disabled : Registration.Enabled;
    }

    internal static bool Reconcile(IEntries entries, string sid, string user, string exe, bool wanted, bool explicitChange)
    {
        string name = NameFor(sid);
        string run = $"\"{exe}\" --startup";
        Registration State(string key) => Inspect(entries.Read(key), sid, user, exe);
        bool OurRun() => string.Equals(entries.Run, run, StringComparison.OrdinalIgnoreCase);
        void RemoveIfOwned(string key)
        {
            if (State(key) is Registration.Enabled or Registration.Disabled) entries.Remove(key);
        }

        LastMethod = "";
        var current = State(name);
        var legacy = State(LegacyTaskName);
        if (!wanted)
        {
            if (current is Registration.Enabled or Registration.Disabled) RemoveIfOwned(name);
            if (legacy is Registration.Enabled or Registration.Disabled) RemoveIfOwned(LegacyTaskName);
            if (OurRun()) entries.Run = null;
            if (State(name) == Registration.Disabled || State(LegacyTaskName) == Registration.Disabled)
                throw new IOException("A tarefa de inicialização desativada não foi removida.");
            return State(name) == Registration.Enabled || State(LegacyTaskName) == Registration.Enabled || OurRun();
        }

        if (current == Registration.Disabled || (current == Registration.Missing && legacy == Registration.Disabled))
        {
            if (!explicitChange)
            {
                LastMethod = "desativada no Windows";
                return legacy == Registration.Enabled || OurRun();
            }
            if (current == Registration.Disabled && State(name) == Registration.Disabled) entries.Enable(name);
        }
        // A criação nunca substitui uma tarefa existente. A migração remove a antiga somente após conferir a nova.
        if (current == Registration.Missing) entries.Create(name, sid, exe);
        current = State(name);
        if (current == Registration.Enabled)
        {
            if (legacy is Registration.Enabled or Registration.Disabled) RemoveIfOwned(LegacyTaskName);
            if (OurRun()) entries.Run = null;
            LastMethod = "tarefa de logon";
            return State(name) == Registration.Enabled;
        }
        if (legacy == Registration.Enabled) { LastMethod = "tarefa de logon anterior"; return true; }
        if (current == Registration.Missing && legacy != Registration.Disabled && entries.Run is null)
            entries.Run = run;
        bool enabled = OurRun();
        LastMethod = enabled ? "Run" : "registro de inicialização indisponível";
        return enabled;
    }

    // Consulta XML pelo Agendador: distingue ausência de erro transitório sem interpretar mensagens localizadas.
    private sealed class WindowsEntries : IEntries, IDisposable
    {
        private readonly object _service;
        private readonly object _folder;
        public WindowsEntries()
        {
            _service = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service", throwOnError: true)!)!;
            try
            {
                ((dynamic)_service).Connect();
                _folder = ((dynamic)_service).GetFolder("\\");
            }
            catch { Release(_service); throw; }
        }
        private static void Release(object? com)
        {
            if (com is not null && Marshal.IsComObject(com)) Marshal.ReleaseComObject(com);
        }
        public void Dispose() { Release(_folder); Release(_service); }

        public string? Read(string name)
        {
            object? entry = null;
            try
            {
                entry = ((dynamic)_folder).GetTask(name);
                return (string)((dynamic)entry).Xml;
            }
            catch (Exception ex) when (ex is FileNotFoundException || (uint)ex.HResult == 0x80070002) { return null; }
            finally { Release(entry); }
        }
        public void Enable(string name)
        {
            object entry = ((dynamic)_folder).GetTask(name);
            try { ((dynamic)entry).Enabled = true; }
            finally { Release(entry); }
        }
        public void Remove(string name) => ((dynamic)_folder).DeleteTask(name, 0);
        public bool Create(string name, string user, string exe) => CreateTask(name, user, exe);
        public string? Run
        {
            get
            {
                using var key = Registry.CurrentUser.OpenSubKey(RunKey);
                return key?.GetValue(ValueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames)?.ToString();
            }
            set
            {
                using var key = Registry.CurrentUser.CreateSubKey(RunKey, writable: true);
                if (value is null) key.DeleteValue(ValueName, throwOnMissingValue: false);
                else key.SetValue(ValueName, value);
            }
        }
    }

    /// <summary>XML da tarefa: logon da própria conta, sem atraso, prioridade normal, sem limite de tempo, sem elevação.</summary>
    public static string TaskXml(string user, string exePath) => $"""
        <?xml version="1.0" encoding="UTF-16"?>
        <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
          <RegistrationInfo><Description>Inicia a barra WinStatusBar junto com a área de trabalho.</Description></RegistrationInfo>
          <Triggers><LogonTrigger><Enabled>true</Enabled><UserId>{SecurityElement.Escape(user)}</UserId></LogonTrigger></Triggers>
          <Principals><Principal id="Author"><UserId>{SecurityElement.Escape(user)}</UserId><LogonType>InteractiveToken</LogonType><RunLevel>LeastPrivilege</RunLevel></Principal></Principals>
          <Settings>
            <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
            <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
            <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
            <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
            <Priority>4</Priority>
            <StartWhenAvailable>false</StartWhenAvailable>
          </Settings>
          <Actions Context="Author"><Exec><Command>{SecurityElement.Escape(exePath)}</Command><Arguments>--startup</Arguments><WorkingDirectory>{SecurityElement.Escape(Path.GetDirectoryName(exePath) ?? "")}</WorkingDirectory></Exec></Actions>
        </Task>
        """;

    private static bool CreateTask(string name, string user, string exePath)
    {
        string file = Path.Combine(Path.GetTempPath(), $"winstatusbar-startup-{Guid.NewGuid():N}.xml");
        try
        {
            File.WriteAllText(file, TaskXml(user, exePath), System.Text.Encoding.Unicode);
            return Schtasks(["/Create", "/TN", name, "/XML", file]) == 0;
        }
        catch { return false; }
        finally { try { File.Delete(file); } catch { } }
    }

    private static int Schtasks(string[] args)
    {
        var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "schtasks.exe")) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        p.StandardInput.Close(); // sem /F: uma colisão nunca recebe confirmação de substituição
        // As duas saídas são lidas ao mesmo tempo e sem segurar esta thread: lidas uma depois da outra, antes da espera,
        // o limite de 15 s nunca valia e o schtasks podia travar com a saída de erro cheia.
        var output = p.StandardOutput.ReadToEndAsync();
        var error = p.StandardError.ReadToEndAsync();
        bool exited = p.WaitForExit(15000);
        if (!exited) { try { p.Kill(entireProcessTree: true); } catch { } }
        // Espera curta pelo fim das leituras (o processo já saiu ou foi encerrado), só para não deixar erro sem dono.
        try { Task.WaitAll([output, error], 2000); } catch { }
        return exited ? p.ExitCode : -1;
    }

    private static StartupTask PackagedTask()
        => Task.Run(async () => await StartupTask.GetAsync(PackageContext.StartupTaskId)).GetAwaiter().GetResult();
}
