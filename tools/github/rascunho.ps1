# A tag anotada tem dois IDs: o da própria tag e o do commit apontado (^{}).
function Get-RemoteReleaseRefs([string]$Tag) {
    $ref = "refs/tags/$Tag"
    $refs = @{}
    $lines = Invoke-Native git @('ls-remote','origin','refs/heads/main',$ref,"$ref^{}") 'Consulta da versão no GitHub'
    foreach ($line in $lines) {
        if ($line -cnotmatch '^([0-9a-f]{40,64})\t(.+)$') { throw 'Resposta inesperada ao consultar as referências remotas.' }
        $refs[$Matches[2]] = $Matches[1]
    }
    $commit = if ($refs["$ref^{}"]) { $refs["$ref^{}"] } else { $refs[$ref] }
    return @{ Main = $refs['refs/heads/main']; Tag = $commit }
}

function Assert-RemoteReleaseRefs([string]$Tag, [string]$Commit) {
    $remote = Get-RemoteReleaseRefs $Tag
    if ($remote.Tag -cne $Commit -or $remote.Main -cne $Commit) {
        throw 'A etiqueta ou main no GitHub não corresponde ao commit testado.'
    }
}

# Uma falha de rede não equivale a uma Release inexistente. Inclui os rascunhos da conta.
function Get-DraftId([string]$Gh, [string]$Repo, [string]$Tag) {
    $lines = Invoke-Native $Gh @('api','--paginate',"repos/$Repo/releases?per_page=100",'--jq','.[] | [.id, .tag_name, .draft] | @tsv') 'Consulta das Releases'
    $id = $null
    foreach ($line in $lines) {
        if ($line -cnotmatch '^([0-9]+)\t([^\t]+)\t(true|false)$') { throw 'Resposta inesperada ao consultar as Releases.' }
        if ($Matches[2] -cne $Tag) { continue }
        if ($Matches[3] -ne 'true') { throw "A versão $Tag já foi publicada. Suba a versão em Directory.Build.props." }
        if ($id) { throw "Existem vários rascunhos para $Tag. Publicação bloqueada." }
        $id = $Matches[1]
    }
    return $id
}

function Get-VerifiedAssets([string]$Gh, [string]$Repo, [string]$Id, [string]$Tag, [string]$Commit, [string[]]$Files) {
    $response = Invoke-Native $Gh @('api',"repos/$Repo/releases/$Id") 'Conferência do rascunho'
    $detail = ($response -join [Environment]::NewLine) | ConvertFrom-Json
    if ($detail.draft -ne $true -or $detail.tag_name -cne $Tag -or $detail.id -ne $Id -or
        $detail.target_commitish -cnotin $Commit,'main') {
        throw 'A identidade do rascunho mudou. Publicação bloqueada.'
    }
    $present = @{}
    foreach ($asset in $detail.assets) {
        $file = @($Files | Where-Object { [IO.Path]::GetFileName($_) -ceq $asset.name })
        if ($file.Count -ne 1 -or $present.ContainsKey($asset.name) -or $asset.state -cne 'uploaded' -or
            $asset.size -ne (Get-Item -LiteralPath $file[0]).Length -or
            $asset.digest -ne "sha256:$((Get-FileHash -LiteralPath $file[0] -Algorithm SHA256).Hash)") {
            throw 'Arquivo do rascunho ausente, inesperado ou com tamanho ou SHA-256 divergente. Nenhum arquivo será sobrescrito.'
        }
        $present[$asset.name] = $true
    }
    return $present
}

function Publish-ReleaseDraft([string]$Gh, [string]$Repo, [string]$Version, [string]$Commit,
    [string]$Setup, [string]$Manifest, [string]$NotesFile, [scriptblock]$ValidateLocal) {
    $tag = "v$Version"
    Assert-RemoteReleaseRefs $tag $Commit
    $id = Get-DraftId $Gh $Repo $tag
    if (-not $id) {
        Invoke-Native $Gh @('release','create',$tag,'--repo',$Repo,'--draft','--verify-tag','--target',$Commit,
            '--title',"WinStatusBar $Version",'--notes-file',$NotesFile) 'Criação da Release' | Out-Null
        $id = Get-DraftId $Gh $Repo $tag
        if (-not $id) { throw 'Rascunho não encontrado após a criação.' }
    }
    $files = $Setup, $Manifest
    $present = Get-VerifiedAssets $Gh $Repo $id $tag $Commit $files
    foreach ($file in $files) {
        if ($present.ContainsKey([IO.Path]::GetFileName($file))) { continue }
        Invoke-Native $Gh @('release','upload',$tag,$file,'--repo',$Repo) 'Envio de arquivo da Release' | Out-Null
    }
    $verified = Get-VerifiedAssets $Gh $Repo $id $tag $Commit $files
    if ($verified.Count -ne 2) { throw 'O rascunho está incompleto.' }
    & $ValidateLocal
    Assert-RemoteReleaseRefs $tag $Commit
    Invoke-Native $Gh @('release','edit',$tag,'--repo',$Repo,'--draft=false','--latest') 'Publicação da Release' | Out-Null
}
