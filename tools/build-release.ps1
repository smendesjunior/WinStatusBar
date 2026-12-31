# Build de release completo: testes → publish (self-contained, x64) → payload.zip → instalador → entrega e publicação.
# Uso: powershell -File tools\build-release.ps1 [-KeepIntermediates] [-SandboxTest | -OutputDirectory <pasta>]
#   (sem opções)     entrega em Instalador (este PC se atualiza por lá) e publica no GitHub (código + Release).
#   -SandboxTest     só gera tools\sandbox\teste\WinStatusBar-Setup.exe para testar no Windows Sandbox (sem Instalador e sem GitHub).
#   -OutputDirectory grava somente o EXE versionado no destino especificado.
#   -KeepIntermediates mantém artifacts, bin e obj.
param([switch]$KeepIntermediates, [switch]$SandboxTest, [string]$OutputDirectory)
if ($SandboxTest -and $OutputDirectory) { throw 'Use -SandboxTest ou -OutputDirectory.' }
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$dotnet = 'C:\Program Files\dotnet\dotnet.exe'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'; $env:DOTNET_NOLOGO = '1'
if ($OutputDirectory) { $OutputDirectory = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputDirectory) }
$publishing = -not $SandboxTest -and -not $OutputDirectory
. (Join-Path $PSScriptRoot 'entrega.ps1')
$lock = Enter-BuildLock $root
Push-Location $root
try {
$updateBuild = [DateTime]::UtcNow.ToString('yyyyMMddHHmmss')
$version = (Select-Xml -Path (Join-Path $root 'Directory.Build.props') -XPath '//Version').Node.InnerText
if ($version -notmatch '^\d+\.\d+\.\d+$') { throw "Versão inválida em Directory.Build.props: '$version'" }
$final = Join-Path $root 'Instalador'
$target = Join-Path $final 'WinStatusBar-Setup.exe'
$manifestPath = Join-Path $final 'WinStatusBar-update.json'
$receipt = Join-Path $root "docs\instalador\publicacao-v$version.json"
$resume = $publishing -and (Test-Path -LiteralPath $receipt)
if ($publishing) {
    . (Join-Path $PSScriptRoot 'github\comum.ps1')
    $head = Get-MainHead
    Restore-LocalDelivery $final
    if ($resume) {
        $updateBuild = ([IO.File]::ReadAllText($receipt) | ConvertFrom-Json).Build
        Assert-CleanMain $head
        Assert-ReleaseIdentity $receipt $version $updateBuild $head $target $manifestPath
        Write-Host "Retomando a entrega conferida de v$version (compilação $updateBuild)."
    } else {
        $remoteTag = Invoke-Native git @('ls-remote','--tags','origin',"refs/tags/v$version") 'Consulta das versões publicadas'
        $localTag = Invoke-Native git @('tag','--list',"v$version") 'Consulta das etiquetas locais'
        if ($remoteTag -or $localTag) { throw "A etiqueta v$version já existe e não há recibo para retomada. Confira a Release antes de gerar outra versão." }
    }
}
if (-not $resume) {
$art = Join-Path $root ('artifacts\build-' + $updateBuild + '-' + [guid]::NewGuid().ToString('N').Substring(0,8))
$app = Join-Path $art 'publish\WinStatusBar'
$col = Join-Path $art 'publish\collector'
$sensors = Join-Path $art 'publish\sensors'
$payload = Join-Path $art 'payload.zip'
$inst = Join-Path $art 'installer'
# Cada compilação usa uma pasta nova; -KeepIntermediates também preserva builds anteriores.
New-Item -ItemType Directory -Force $app, $col, $inst | Out-Null
Write-Host "== WinStatusBar $version (compilação $updateBuild)"
$utf8 = New-Object Text.UTF8Encoding $false

# A compilação entra no CHANGELOG antes do publish (o app leva o CHANGELOG.md para Configurações › Atualizações).
# Só na publicação real (a versão acabou de ser conferida como nova); aceita o marcador BUILD ou o número de um build
# anterior desta mesma versão que não chegou a ser publicado. O teste do Sandbox não mexe nos CHANGELOGs.
foreach ($name in $(if ($SandboxTest -or $OutputDirectory) { @() } else { 'CHANGELOG.md', 'CHANGELOG.en.md' })) {
    $file = Join-Path $root $name
    if (-not (Test-Path -LiteralPath $file)) { continue }
    $text = [IO.File]::ReadAllText($file)
    $updated = [regex]::Replace($text, "(?m)^(## \[$([regex]::Escape($version))\][^\r\n]*?(?:compilação|build) )(?:BUILD|\d{14})", "`${1}$updateBuild")
    if ($updated -ne $text) { [IO.File]::WriteAllText($file, $updated, $utf8) }
}

$source = $root
if ($publishing) {
    Invoke-Native git @('add','-A') 'Preparação da revisão' | Out-Null
    $tree = Invoke-Native git @('write-tree') 'Identificação da revisão'
    & (Join-Path $PSScriptRoot 'github\verificar-segredos.ps1')
    Assert-ReleaseTree $tree $head
    $source = Join-Path $art 'source'
    Export-ReleaseTree $tree $source
    if ((Select-Xml -Path (Join-Path $source 'Directory.Build.props') -XPath '//Version').Node.InnerText -ne $version) {
        throw 'A versão mudou durante a preparação.'
    }
    foreach ($name in 'CHANGELOG.md','CHANGELOG.en.md') {
        if ([IO.File]::ReadAllText((Join-Path $source $name)) -notmatch "(?m)^## \[$([regex]::Escape($version))\][^\r\n]* (?:compilação|build) $updateBuild\r?$") {
            throw "O arquivo $name não identifica esta compilação."
        }
    }
}

$testArtifacts = if ($publishing) { Join-Path $source 'artifacts\tests' } else { Join-Path $art 'tests' }
Write-Host '== Testes'
# Um testhost anterior ainda pode manter DLLs em uso no Windows. Isole cada compilação.
& $dotnet test (Join-Path $source 'tests\WinStatusBar.Tests\WinStatusBar.Tests.csproj') -c Release --artifacts-path $testArtifacts -nologo -v q
if ($LASTEXITCODE -ne 0) { throw 'Testes falharam' }

Write-Host '== Publish WinStatusBar'
& $dotnet publish (Join-Path $source 'src\WinStatusBar\WinStatusBar.csproj') -c Release -r win-x64 --self-contained true -o $app -nologo -v q -p:PublishReadyToRun=true "-p:NetworkUpdateBuild=$updateBuild"
if ($LASTEXITCODE -ne 0) { throw 'Publish do app falhou' }

Write-Host '== Publish Collector'
& $dotnet publish (Join-Path $source 'src\WinStatusBar.Collector\WinStatusBar.Collector.csproj') -c Release -r win-x64 --self-contained true -o $col -nologo -v q
if ($LASTEXITCODE -ne 0) { throw 'Publish do coletor falhou' }
# O coletor compartilha o runtime self-contained do app; copia apenas os arquivos próprios.
Get-ChildItem $col -Filter 'WinStatusBar.Collector*' | Copy-Item -Destination $app -Force

Write-Host '== Publish Sensors'
& $dotnet publish (Join-Path $source 'src\WinStatusBar.Sensors\WinStatusBar.Sensors.csproj') -c Release -r win-x64 --self-contained true -o $sensors -nologo -v q
if ($LASTEXITCODE -ne 0) { throw 'Publish do leitor de sensores falhou' }
New-Item -ItemType Directory -Force (Join-Path $app 'Sensors') | Out-Null
Copy-Item (Join-Path $sensors '*') (Join-Path $app 'Sensors') -Recurse -Force
Remove-Item (Join-Path $app 'Sensors\*.pdb') -Force -ErrorAction SilentlyContinue

Remove-Item (Join-Path $app '*.pdb') -Force -ErrorAction SilentlyContinue
Write-Host '== Publish Automation'
$automation = Join-Path $art 'publish\automation'
& $dotnet publish (Join-Path $source 'src\WinStatusBar.Automation\WinStatusBar.Automation.csproj') -c Release -r win-x64 --self-contained true -o $automation -nologo -v q
if ($LASTEXITCODE -ne 0) { throw 'Publish do auxiliar de controle falhou' }
# IAs da barra no Codex (encaminhador da porta 11435): mesma pasta do auxiliar de controle, aproveitando o .NET de lá.
Write-Host '== Publish IAs no Codex'
& $dotnet publish (Join-Path $source 'src\WinStatusBar.CodexIAs\WinStatusBar.CodexIAs.csproj') -c Release -r win-x64 --self-contained true -o $automation -nologo -v q
if ($LASTEXITCODE -ne 0) { throw 'Publish das IAs no Codex falhou' }
if (-not (Test-Path (Join-Path $automation 'WinStatusBar.CodexIAs.exe'))) { throw 'WinStatusBar.CodexIAs.exe ausente no publish' }
Remove-Item (Join-Path $automation '*.pdb') -Force -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Force (Join-Path $app 'Automation') | Out-Null
Copy-Item (Join-Path $automation '*') (Join-Path $app 'Automation') -Recurse -Force
Write-Host '== Payload'
# Compactação máxima do .NET (Deflate SmallestSize), melhor que Compress-Archive Optimal.
& $dotnet run (Join-Path $source 'tools\make-payload.cs') -- $app $payload
if ($LASTEXITCODE -ne 0) { throw 'Falha ao gerar o payload' }

Write-Host '== Instalador'
& $dotnet publish (Join-Path $source 'src\WinStatusBar.Setup\WinStatusBar.Setup.csproj') -c Release -r win-x64 -o $inst -nologo -v q "-p:PayloadZip=$payload"
if ($LASTEXITCODE -ne 0) { throw 'Publish do instalador falhou' }
Remove-Item (Join-Path $inst '*.pdb') -Force -ErrorAction SilentlyContinue

$setup = Get-Item (Join-Path $inst 'WinStatusBar.Setup.exe')
$appSize = (Get-ChildItem $app -Recurse | Measure-Object Length -Sum).Sum
Write-Host ("Aplicativo: {0} ({1:N1} MB)" -f $app, ($appSize / 1MB))
if ($setup.Length -lt 50MB) { throw "Instalador pequeno demais ($($setup.Length) bytes): o pacote do app não entrou." }

if ($OutputDirectory) {
    New-Item -ItemType Directory -Force -Path $OutputDirectory | Out-Null
    $target = Join-Path $OutputDirectory "WinStatusBar-$version-Setup.exe"
    $sourceHash = Copy-CheckedSetup $setup.FullName $target
    [IO.File]::Delete("$target.previous")
    Write-Host "Instalador: $target"
    Write-Host "SHA-256: $sourceHash"
} elseif ($SandboxTest) {
    # Teste no Windows Sandbox: compilação anterior à da Release, para provar a atualização silenciosa pelo GitHub.
    $testDir = Join-Path $root 'tools\sandbox\teste'
    Remove-Item -LiteralPath $testDir -Recurse -Force -ErrorAction SilentlyContinue
    New-Item -ItemType Directory -Force $testDir | Out-Null
    Copy-Item -LiteralPath $setup.FullName -Destination (Join-Path $testDir 'WinStatusBar-Setup.exe') -Force
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'sandbox\monitor-sandbox.ps1') -Destination $testDir -Force
    $outDir = Join-Path $root 'tools\sandbox\saida'
    Remove-Item -LiteralPath $outDir -Recurse -Force -ErrorAction SilentlyContinue
    New-Item -ItemType Directory -Force $outDir | Out-Null
    # Configuração do Sandbox gerada aqui (os caminhos são deste PC e não vão para o repositório): C:\Teste só leitura,
    # C:\Saida gravável (estado e fotos do monitor, lidos daqui de fora), rede ligada e o monitor iniciado no logon.
    $wsb = "<Configuration>`r`n  <MappedFolders>`r`n    <MappedFolder>`r`n      <HostFolder>$testDir</HostFolder>`r`n      <SandboxFolder>C:\Teste</SandboxFolder>`r`n      <ReadOnly>true</ReadOnly>`r`n    </MappedFolder>`r`n" +
           "    <MappedFolder>`r`n      <HostFolder>$outDir</HostFolder>`r`n      <SandboxFolder>C:\Saida</SandboxFolder>`r`n      <ReadOnly>false</ReadOnly>`r`n    </MappedFolder>`r`n  </MappedFolders>`r`n" +
           "  <Networking>Enable</Networking>`r`n  <LogonCommand>`r`n    <Command>powershell.exe -NoProfile -ExecutionPolicy Bypass -WindowStyle Minimized -File C:\Teste\monitor-sandbox.ps1</Command>`r`n  </LogonCommand>`r`n</Configuration>`r`n"
    [IO.File]::WriteAllText((Join-Path $testDir 'teste-instalador.wsb'), $wsb, $utf8)
    Write-Host "Instalador de teste (compilação $updateBuild): $testDir\WinStatusBar-Setup.exe — abra teste-instalador.wsb nessa pasta"
} else {
    Assert-ReleaseTree $tree $head
    $original = Invoke-Native git @('rev-parse','HEAD^{tree}') 'Consulta da árvore inicial'
    if ($original -ne $tree) {
        Invoke-Native git @('commit','-q','-m',"Release v$version (build $updateBuild)") 'git commit' | Out-Null
    }
    $commit = Get-MainHead
    if ((Invoke-Native git @('rev-parse',"$commit^{tree}") 'Conferência do commit') -cne $tree) {
        throw 'O commit não corresponde à revisão testada. Entrega cancelada.'
    }
    Assert-CleanMain $commit
    Set-LocalDelivery $setup.FullName $final $version $updateBuild
    Save-ReleaseReceipt $receipt $version $updateBuild $commit $target $manifestPath
    Write-Host "Instalador: $target"
}
}

if ($publishing) {
    try {
        & (Join-Path $PSScriptRoot 'publicar-github.ps1') -Version $version -Build $updateBuild -Setup $target -Manifest $manifestPath
    } catch {
        throw "Entrega local preservada. GitHub sem nova publicação confirmada: $($_.Exception.Message)"
    }

    # winget (WinStatusBar.WinStatusBar): só em versão MINOR ou MAJOR. PATCH fica no GitHub (os PCs se atualizam sozinhos).
    $previous = @(git -C $root tag --list 'v*' --sort=-v:refname | Where-Object { $_ -ne "v$version" })[0]
    $minorChanged = -not $previous -or ([version]$previous.TrimStart('v')).ToString(2) -ne ([version]$version).ToString(2)
    if ($minorChanged) {
        try { & (Join-Path $PSScriptRoot 'winget\publicar-winget.ps1') -Version $version }
        catch { Write-Warning "Release publicada no GitHub, mas o pedido do winget ficou pendente: $($_.Exception.Message)" }
    } else { Write-Host "winget: versão PATCH ($previous → v$version), pacote não atualizado." }
}

# Todos os fluxos EXE e a limpeza manual usam a mesma trava. Preserve destinos indicados
# pelo chamador e diretórios de outros trabalhos em artifacts.
if (-not $KeepIntermediates) {
    $artifacts = Join-Path $root 'artifacts'
    $temporary = @(Get-ChildItem -LiteralPath $artifacts -Directory -Force -ErrorAction SilentlyContinue |
        Where-Object { $_.Name -match '^build-\d{14}(-[a-f0-9]{8})?$' })
    if (-not (Test-Path -LiteralPath (Join-Path $artifacts 'msix'))) {
        $temporary += @(Get-ChildItem (Join-Path $root 'src'), (Join-Path $root 'tests') -Directory -Recurse -Force |
            Where-Object { $_.Name -in 'bin', 'obj' })
    }
    foreach ($item in $temporary) {
        $path = [IO.Path]::GetFullPath($item.FullName)
        if (-not $path.StartsWith("$root\", [StringComparison]::OrdinalIgnoreCase) -or $item.LinkType) { continue }
        if ($OutputDirectory -and $target.StartsWith("$path\", [StringComparison]::OrdinalIgnoreCase)) { continue }
        Remove-Item -LiteralPath $path -Recurse -Force -ErrorAction SilentlyContinue
    }
    Get-ChildItem (Join-Path $root 'tools\diag') -File -ErrorAction SilentlyContinue |
        Where-Object { $_.Extension -in '.txt', '.log', '.png' } | Remove-Item -Force -ErrorAction SilentlyContinue
    if (-not (Get-ChildItem -LiteralPath $artifacts -Force -ErrorAction SilentlyContinue)) {
        Remove-Item -LiteralPath $artifacts -Force -ErrorAction SilentlyContinue
    }
}
} finally {
    Pop-Location
    $lock.Dispose()
}
