# Funções comuns dos scripts de publicação no GitHub (carregue com: . (Join-Path $PSScriptRoot 'comum.ps1')).

function Find-Gh {
    $cmd = Get-Command gh -ErrorAction SilentlyContinue
    if ($cmd) { return $cmd.Source }
    foreach ($p in "$env:ProgramFiles\GitHub CLI\gh.exe", "$env:LOCALAPPDATA\Programs\GitHub CLI\gh.exe") { if (Test-Path -LiteralPath $p) { return $p } }
    return $null
}

# Programas externos (git, gh) escrevem progresso no stderr: lê como texto e decide pelo código de saída.
function Invoke-Native([string]$Exe, [string[]]$Arguments, [string]$What) {
    $old = $ErrorActionPreference; $ErrorActionPreference = 'Continue'
    try { $out = @(& $Exe @Arguments 2>&1 | ForEach-Object { "$_" }) } finally { $ErrorActionPreference = $old }
    if ($LASTEXITCODE -ne 0) { throw "$What falhou (código $LASTEXITCODE)." }
    return $out
}

# A captura nativa do Windows PowerShell transforma linhas, codificação e NUL. Aqui a saída
# do Git é lida diretamente, sem passar o conteúdo dos objetos ou o stderr para o log.
function Read-GitObjectText([string]$Root, [string]$Arguments, [switch]$Binary) {
    $process = [Diagnostics.Process]::new()
    try {
        $process.StartInfo.FileName = 'git.exe'
        $process.StartInfo.WorkingDirectory = $Root
        $process.StartInfo.Arguments = '--no-replace-objects ' + $Arguments
        $process.StartInfo.UseShellExecute = $false
        $process.StartInfo.CreateNoWindow = $true
        $process.StartInfo.RedirectStandardOutput = $true
        $process.StartInfo.RedirectStandardError = $true
        [void]$process.Start()
        $errors = $process.StandardError.ReadToEndAsync()
        $encoding = [Text.UTF8Encoding]::new($false, -not $Binary)
        $reader = [IO.StreamReader]::new($process.StandardOutput.BaseStream, $encoding, $true)
        try { $result = $reader.ReadToEnd() } finally { $reader.Dispose() }
        $process.WaitForExit()
        if ($process.ExitCode -ne 0) { throw 'Git' }
        return $result
    } catch { throw 'Falha ao ler o índice ou histórico do Git. Envio bloqueado.' }
    finally { $process.Dispose() }
}

# Execute na raiz. O envio sempre especifica o SHA examinado, mesmo se HEAD mudar em seguida.
function Get-MainHead {
    $branch = Invoke-Native git @('symbolic-ref', '--quiet', 'HEAD') 'Consulta do ramo atual'
    if ($branch -cne 'refs/heads/main') { throw 'Publicação permitida apenas no ramo main.' }
    $head = Invoke-Native git @('rev-parse', '--verify', 'HEAD') 'Consulta da revisão'
    if ($head -cnotmatch '^[0-9a-f]{40,64}$') { throw 'Revisão inválida.' }
    return $head
}

function Assert-CleanMain([string]$Commit) {
    if ((Get-MainHead) -cne $Commit -or (Invoke-Native git @('status','--porcelain','--untracked-files=all') 'git status')) {
        throw 'O código mudou. Confira o ramo main e as alterações locais antes de publicar.'
    }
}

function Get-OutgoingRange([string]$Commit) {
    Invoke-Native git @('fetch','--no-tags','origin','refs/heads/main:refs/remotes/origin/main') 'git fetch' | Out-Null
    $base = Invoke-Native git @('rev-parse','--verify','refs/remotes/origin/main') 'Consulta da revisão remota'
    Invoke-Native git @('merge-base','--is-ancestor',$base,$Commit) 'Verificação do histórico de main' | Out-Null
    return "$base..$Commit"
}

# Notas da Release (inglês): seção da versão no CHANGELOG.en.md + como instalar.
function Get-ReleaseNotes([string]$Root, [string]$Version, [ValidatePattern('^[0-9a-f]{40,64}$')][string]$Commit) {
    $english = Read-GitObjectText $Root "cat-file blob ${Commit}:CHANGELOG.en.md"
    $section = [regex]::Match($english, "(?ms)^## \[$([regex]::Escape($Version))\][^\r\n]*\r?\n(.*?)(?=^## \[|\z)")
    if (-not $section.Success -or -not $section.Groups[1].Value.Trim()) { throw "Falta a seção [$Version] no CHANGELOG.en.md." }
    $install = @'
## Install
- **winget** (no SmartScreen prompt): `winget install winstatusbar`
- **Installer**: download `WinStatusBar-Setup.exe` below and run it. Windows may show a SmartScreen prompt the first time (More info › Run anyway), because the installer is not code-signed yet.

Existing installations update automatically and silently.
'@
    return $section.Groups[1].Value.Trim() + "`n`n" + $install
}
