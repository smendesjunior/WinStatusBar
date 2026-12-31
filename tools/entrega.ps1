# Rotinas locais do instalador EXE. Chamadas sob uma trava por projeto, inclusive no Sandbox.
function Enter-BuildLock([string]$Root) {
    $directory = Join-Path $Root 'docs\instalador'
    [void][IO.Directory]::CreateDirectory($directory)
    try {
        return [IO.FileStream]::new((Join-Path $directory 'build.lock'), 'OpenOrCreate', 'ReadWrite', 'None', 4096, 'DeleteOnClose')
    } catch [IO.IOException] {
        throw 'Outra compilação ou limpeza está em andamento, ou a trava do projeto está indisponível.'
    }
}

# O arquivo provisório é vizinho do destino. Não usar Copy-Item sobre uma entrega já válida.
function Set-DeliveryFile([string]$Candidate, [string]$Target, [string]$Backup) {
    if ([IO.File]::Exists($Target)) { [IO.File]::Replace($Candidate, $Target, $Backup) }
    else { [IO.File]::Move($Candidate, $Target) }
}

function Copy-CheckedSetup([string]$Source, [string]$Target) {
    $candidate = "$Target.$([guid]::NewGuid().ToString('N')).tmp"
    try {
        $hash = (Get-FileHash -LiteralPath $Source -Algorithm SHA256).Hash
        [IO.File]::Copy($Source, $candidate)
        if ((Get-FileHash -LiteralPath $candidate -Algorithm SHA256).Hash -ne $hash) {
            throw 'A cópia do instalador não passou na verificação SHA-256.'
        }
        Set-DeliveryFile $candidate $Target "$Target.previous"
        return $hash
    } finally { [IO.File]::Delete($candidate) }
}

function Test-DeliveryHash([string]$File, $Manifest) {
    return [IO.File]::Exists($File) -and (Get-Item -LiteralPath $File).Length -eq $Manifest.Size -and
        (Get-FileHash -LiteralPath $File -Algorithm SHA256).Hash -eq $Manifest.Sha256
}

# Se o processo parou entre os dois Replace, o manifesto que sobreviveu decide qual EXE manter.
function Restore-LocalDelivery([string]$Directory) {
    $target = Join-Path $Directory 'WinStatusBar-Setup.exe'
    $manifest = Join-Path $Directory 'WinStatusBar-update.json'
    if (-not [IO.File]::Exists("$target.previous")) { return }
    $data = [IO.File]::ReadAllText($manifest) | ConvertFrom-Json
    if (Test-DeliveryHash $target $data) {
        [IO.File]::Delete("$target.previous")
    } elseif (Test-DeliveryHash "$target.previous" $data) {
        Set-DeliveryFile "$target.previous" $target "$target.failed"
        [IO.File]::Delete("$target.failed")
    } else { throw 'A entrega interrompida não confere com o manifesto. As cópias foram preservadas.' }
    [IO.File]::Delete("$manifest.previous")
}

function Set-LocalDelivery([string]$Source, [string]$Directory, [string]$Version, [string]$Build) {
    [void][IO.Directory]::CreateDirectory($Directory)
    $target = Join-Path $Directory 'WinStatusBar-Setup.exe'
    $manifest = Join-Path $Directory 'WinStatusBar-update.json'
    Restore-LocalDelivery $Directory
    $candidate = "$manifest.$([guid]::NewGuid().ToString('N')).tmp"
    $data = [ordered]@{
        Version = $Version
        Build   = $Build
        Sha256  = (Get-FileHash -LiteralPath $Source -Algorithm SHA256).Hash
        Size    = (Get-Item -LiteralPath $Source).Length
        Url     = "https://github.com/smendesjunior/WinStatusBar/releases/download/v$Version/WinStatusBar-Setup.exe"
    }
    try {
        [IO.File]::WriteAllText($candidate, ($data | ConvertTo-Json), [Text.UTF8Encoding]::new($false))
        if ((Copy-CheckedSetup $Source $target) -ne $data.Sha256) { throw 'O instalador mudou durante a entrega.' }
        Set-DeliveryFile $candidate $manifest "$manifest.previous"
    } catch {
        Restore-LocalDelivery $Directory
        throw
    } finally { [IO.File]::Delete($candidate) }
    [IO.File]::Delete("$target.previous")
    [IO.File]::Delete("$manifest.previous")
}

# O recibo não é público. Permite retomar somente os mesmos bytes e o mesmo commit.
function Save-ReleaseReceipt([string]$Path, [string]$Version, [string]$Build, [string]$Commit, [string]$Setup, [string]$Manifest) {
    $data = [ordered]@{
        Version = $Version
        Build = $Build
        Commit = $Commit
        SetupHash = (Get-FileHash -LiteralPath $Setup -Algorithm SHA256).Hash
        ManifestHash = (Get-FileHash -LiteralPath $Manifest -Algorithm SHA256).Hash
    }
    $candidate = "$Path.$([guid]::NewGuid().ToString('N')).tmp"
    try {
        [IO.File]::WriteAllText($candidate, ($data | ConvertTo-Json), [Text.UTF8Encoding]::new($false))
        [IO.File]::Move($candidate, $Path)
    } finally { [IO.File]::Delete($candidate) }
}

function Assert-ReleaseIdentity([string]$Path, [string]$Version, [string]$Build, [string]$Commit, [string]$Setup, [string]$Manifest) {
    $receipt = [IO.File]::ReadAllText($Path) | ConvertFrom-Json
    $data = [IO.File]::ReadAllText($Manifest) | ConvertFrom-Json
    if ($receipt.Version -ne $Version -or $receipt.Build -ne $Build -or $receipt.Commit -cne $Commit -or
        $data.Version -ne $Version -or $data.Build -ne $Build -or $Build -notmatch '^\d{14}$' -or
        $data.Url -cne "https://github.com/smendesjunior/WinStatusBar/releases/download/v$Version/WinStatusBar-Setup.exe" -or
        $receipt.ManifestHash -ne (Get-FileHash -LiteralPath $Manifest -Algorithm SHA256).Hash -or
        $receipt.SetupHash -ne $data.Sha256 -or -not (Test-DeliveryHash $Setup $data)) {
        throw 'A identidade da publicação mudou. Confira versão, compilação, commit e hashes antes de retomar.'
    }
}

# A árvore do índice é imutável. Os testes, os projetos e make-payload.cs saem dessa mesma árvore.
function Export-ReleaseTree([string]$Tree, [string]$Destination) {
    $archive = "$Destination.zip"
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    try {
        Invoke-Native git @('--no-replace-objects','archive','--format=zip', "--output=$archive", $Tree) 'Cópia da revisão' | Out-Null
        [IO.Compression.ZipFile]::ExtractToDirectory($archive, $Destination)
    } finally { [IO.File]::Delete($archive) }
}

function Assert-ReleaseTree([string]$Tree, [string]$Head) {
    if ((Get-MainHead) -cne $Head -or (Invoke-Native git @('write-tree') 'Consulta do índice') -cne $Tree -or
        (Invoke-Native git @('diff','--name-only','--no-ext-diff') 'Consulta das edições locais') -or
        (Invoke-Native git @('ls-files','--others','--exclude-standard') 'Consulta dos arquivos novos')) {
        throw 'O código mudou depois de preparado para a compilação. Entrega cancelada.'
    }
}
