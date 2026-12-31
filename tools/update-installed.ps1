# Atualiza a barra instalada (%LOCALAPPDATA%\Programs\WinStatusBar) com artifacts\update-app, fora do pacote do Claude.
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$src = Join-Path $root 'artifacts\update-app'
$dst = Join-Path $env:LOCALAPPDATA 'Programs\WinStatusBar'
$log = Join-Path $root 'artifacts\update-installed.log'
$session = [System.Diagnostics.Process]::GetCurrentProcess().SessionId
$sid = [System.Security.Principal.WindowsIdentity]::GetCurrent().User.Value
$bar = Join-Path $dst 'WinStatusBar.exe'
$gateway = Join-Path $dst 'Automation\WinStatusBar.CodexIAs.exe'

function Get-InstalledTarget([string]$Executable) {
    $name = [System.IO.Path]::GetFileNameWithoutExtension($Executable)
    foreach ($process in [System.Diagnostics.Process]::GetProcessesByName($name)) {
        $keep = $false
        try {
            if ($process.SessionId -ne $session) { continue }
            $path = $process.MainModule.FileName
            if (-not $path) { throw "Não foi possível identificar $name." }
            if ($path -ine $Executable) { continue }
            $instance = Get-CimInstance -ClassName Win32_Process -Filter "ProcessId=$($process.Id)"
            $owner = Invoke-CimMethod -InputObject $instance -MethodName GetOwnerSid
            if ($owner.ReturnValue -ne 0) { throw "Não foi possível identificar o usuário de $name." }
            if ($owner.Sid -eq $sid -and -not $process.HasExited) { $keep = $true; $process }
        } catch {
            if (-not $process.HasExited) { throw }
        } finally { if (-not $keep) { $process.Dispose() } }
    }
}

function Stop-InstalledTarget([string]$Executable, [string]$EventPrefix) {
    $targets = @(Get-InstalledTarget $Executable)
    if ($targets.Count -eq 0) { return }
    try {
        $sha = [System.Security.Cryptography.SHA256]::Create()
        try {
            $bytes = [System.Text.Encoding]::UTF8.GetBytes([System.IO.Path]::GetFullPath($Executable).ToUpperInvariant())
            $key = [System.BitConverter]::ToString($sha.ComputeHash($bytes)).Replace('-', '')
        } finally { $sha.Dispose() }
        $eventHandle = $null
        if ([System.Threading.EventWaitHandle]::TryOpenExisting("$EventPrefix.$key", [ref]$eventHandle)) {
            try { [void]$eventHandle.Set() } finally { $eventHandle.Dispose() }
        }
        foreach ($target in $targets) {
            if (-not $target.WaitForExit(6000)) {
                $target.Kill()
                if (-not $target.WaitForExit(3000)) { throw "O processo de $Executable não encerrou." }
            }
        }
    } finally { foreach ($target in $targets) { $target.Dispose() } }
}

Start-Transcript -Path $log -Force | Out-Null
$failed = $false
try {
    Stop-InstalledTarget $bar "WinStatusBar.Exit.$sid"
    Stop-InstalledTarget $gateway 'Local\WinStatusBar.CodexIAs.Sair'
    if ((Get-InstalledTarget $bar) -or (Get-InstalledTarget $gateway)) { throw 'Os processos ainda estão em execução.' }
    # O coletor dos hooks do Claude roda a partir desta pasta por instantes e pode prender uma DLL: tenta de novo.
    for ($try = 1; ; $try++) {
        try { Copy-Item (Join-Path $src '*') $dst -Recurse -Force -ErrorAction Stop; break }
        catch { if ($try -ge 15) { throw }; "arquivo em uso (tentativa $try): $($_.Exception.Message)"; Start-Sleep -Milliseconds 800 }
    }
    "copiado para $dst"
} catch { "ERRO: $_"; $failed = $true }
# Reabre a barra mesmo se a cópia falhar, sem abrir outra instância se a primeira ainda estiver rodando.
try {
    if (-not (Get-InstalledTarget $bar)) { Start-Process -FilePath $bar }
    Start-Sleep -Seconds 4
    $p = Get-InstalledTarget $bar | Select-Object -First 1
    if ($p) { "em execução: PID $($p.Id), iniciado $($p.StartTime)"; $p.Dispose() } else { "NÃO está em execução"; $failed = $true }
    "WinStatusBar.dll: " + (Get-Item (Join-Path $dst 'WinStatusBar.dll')).LastWriteTime
} catch { "ERRO: $_"; $failed = $true }
Stop-Transcript | Out-Null
if ($failed) { exit 1 }
