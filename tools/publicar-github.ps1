# Publica uma versão no GitHub: tag do commit testado + push do código e Release com o instalador e o manifesto.
# Chamado pelo build-release.ps1 depois de o instalador estar pronto e conferido em Instalador.
# A Release nasce como rascunho e só é publicada com os dois arquivos enviados: os PCs nunca veem uma Release pela metade.
param(
    [Parameter(Mandatory)][ValidatePattern('^\d+\.\d+\.\d+$')][string]$Version,
    [Parameter(Mandatory)][string]$Build,
    [Parameter(Mandatory)][string]$Setup,
    [Parameter(Mandatory)][string]$Manifest
)
$ErrorActionPreference = 'Stop'
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
$root = Split-Path $PSScriptRoot -Parent
$repo = 'smendesjunior/WinStatusBar'
$tag = "v$Version"
$latestManifest = "https://github.com/$repo/releases/latest/download/WinStatusBar-update.json"

. (Join-Path $PSScriptRoot 'github\comum.ps1')
. (Join-Path $PSScriptRoot 'github\rascunho.ps1')
. (Join-Path $PSScriptRoot 'entrega.ps1')

$gh = Find-Gh
if (-not $gh) { throw 'GitHub CLI não encontrado. Rode tools\github\configurar-github.cmd.' }
$old = $ErrorActionPreference; $ErrorActionPreference = 'Continue'
& $gh auth status *> $null; $authOk = $LASTEXITCODE -eq 0
$ErrorActionPreference = $old
if (-not $authOk) { throw 'GitHub CLI sem login. Rode tools\github\configurar-github.cmd.' }
foreach ($file in $Setup, $Manifest) { if (-not (Test-Path -LiteralPath $file)) { throw "Arquivo para a Release não encontrado: $file" } }

Push-Location $root
$notesFile = Join-Path ([IO.Path]::GetTempPath()) ("WinStatusBar-notes-" + [guid]::NewGuid().ToString('N') + '.md')
try {
    $receipt = Join-Path $root "docs\instalador\publicacao-v$Version.json"
    $commit = Get-MainHead
    $validate = {
        Assert-CleanMain $commit
        Assert-ReleaseIdentity $receipt $Version $Build $commit $Setup $Manifest
    }
    & $validate
    $notes = Get-ReleaseNotes $root $Version $commit
    [IO.File]::WriteAllText($notesFile, $notes, [Text.UTF8Encoding]::new($false))

    $range = Get-OutgoingRange $commit
    & (Join-Path $root 'tools\github\verificar-segredos.ps1') -Range $range
    $remote = Get-RemoteReleaseRefs $tag
    $local = Invoke-Native git @('tag','--list',$tag) 'Consulta da etiqueta local'
    if ($local -and (Invoke-Native git @('rev-parse',"refs/tags/$tag^{commit}") 'Conferência da etiqueta local') -cne $commit) {
        throw "A etiqueta local $tag aponta para outro commit."
    }
    if ($remote.Tag) {
        Assert-RemoteReleaseRefs $tag $commit
    } else {
        if (-not $local) {
            Invoke-Native git @('tag','-a',$tag,$commit,'-m',"WinStatusBar $Version") 'git tag' | Out-Null
        }
        $objectId = Invoke-Native git @('rev-parse',"refs/tags/$tag") 'Identificação da etiqueta'
        if ((Invoke-Native git @('rev-parse',"$objectId^{commit}") 'Conferência da etiqueta') -cne $commit) {
            throw 'A etiqueta não corresponde ao commit testado.'
        }
        & $validate
        # Sem mover ou apagar uma etiqueta em caso de falha. A próxima tentativa usa o recibo.
        Invoke-Native git @('push','--atomic','--no-follow-tags','origin',"$($commit):refs/heads/main","$($objectId):refs/tags/$tag") 'git push (main e etiqueta)' | Out-Null
        Assert-RemoteReleaseRefs $tag $commit
        Write-Host "Código enviado: main e $tag ($commit)"
    }

    Publish-ReleaseDraft $gh $repo $Version $commit $Setup $Manifest $notesFile $validate

    # Conferência pelo mesmo link fixo que os PCs usam.
    $seen = $null
    for ($i = 0; $i -lt 6; $i++) {
        try { $seen = (Invoke-RestMethod -Uri $latestManifest -Headers @{ 'Cache-Control' = 'no-cache' } -UseBasicParsing).Build } catch { }
        if ($seen -eq $Build) { break }
        Start-Sleep -Seconds 10
    }
    # A Release já está publicada neste ponto: a demora do link fixo é só um aviso (não deixa a publicação como pendente).
    if ($seen -ne $Build) { Write-Warning "A Release foi publicada, mas o link fixo ainda não mostra a compilação $Build (mostra: $seen). Confira depois: $latestManifest" }
    Write-Host "Publicado no GitHub: $tag (compilação $Build) — https://github.com/$repo/releases/tag/$tag"
} finally {
    Pop-Location
    Remove-Item -LiteralPath $notesFile -Force -ErrorAction SilentlyContinue
}
