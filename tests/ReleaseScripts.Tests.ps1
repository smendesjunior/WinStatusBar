# Testes locais independentes do .NET e da rede. Execute: powershell -NoProfile -File tests\ReleaseScripts.Tests.ps1
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$work = Join-Path $repo ('artifacts\release-test-' + [guid]::NewGuid().ToString('N'))
$tools = Join-Path $work 'tools'
$github = Join-Path $tools 'github'
$scan = Join-Path $github 'verificar-segredos.ps1'
$utf8 = [Text.UTF8Encoding]::new($false)
function Write-Fixture([string]$Relative, [string]$Value) { [IO.File]::WriteAllText((Join-Path $work $Relative), $Value, $utf8) }
function Invoke-FixtureGit {
    & git -C $work -c user.name=Fixture -c user.email=test@example.invalid -c core.autocrlf=false -c core.hooksPath=NUL @args
    if ($LASTEXITCODE) { throw "Falha no Git da amostra ($($args[0]))."}
}
function Assert-Rejected([scriptblock]$Action, [string]$Expected) {
    try { & $Action *> $null }
    catch {
        if ($_.Exception.Message.Contains($marker)) { throw 'O alerta expôs o conteúdo detectado.' }
        if ($_.Exception.Message -notmatch $Expected) { throw }
        return
    }
    throw "Era esperado um bloqueio ($Expected)."
}
$marker = 'sk-' + ('F' * 34)
$oldGitGlobal = $env:GIT_CONFIG_GLOBAL
$oldGitSystem = $env:GIT_CONFIG_NOSYSTEM
try {
    $env:GIT_CONFIG_GLOBAL = 'NUL'
    $env:GIT_CONFIG_NOSYSTEM = '1'
    $null = New-Item -ItemType Directory -Path $github -Force
    Get-ChildItem -LiteralPath (Join-Path $repo 'tools\github') -Filter '*.ps1' | Copy-Item -Destination $github
    Write-Fixture 'tools\github\nomes-internos.txt' 'nome-ficticio-interno'
    Invoke-FixtureGit init -q -b main
    Write-Fixture '.git\info\exclude' ("tools/`ndocs/`nInstalador/`ncandidate.exe`nreceipt.json`nsnapshot/`n")
    Write-Fixture 'CHANGELOG.en.md' ("## [1.2.3] - 2026-01-01 · build 20260101000100" + [char]10 + 'notes')
    Invoke-FixtureGit add CHANGELOG.en.md
    Write-Fixture 'README.md' 'clean'
    Invoke-FixtureGit add README.md
    Invoke-FixtureGit commit -qm initial
    $base = Invoke-FixtureGit rev-parse HEAD
    $name = 'Amostra [índice].md'
    Write-Fixture $name ("line 1" + [char]10 + $marker)
    Invoke-FixtureGit add -- $name
    Write-Fixture $name 'clean'
    Assert-Rejected { & $scan } 'Amostra \[índice\]\.md:2'
    & $scan -Paths $name
    Invoke-FixtureGit add -- $name
    Write-Fixture $name $marker
    & $scan
    Assert-Rejected { & $scan -Paths $name } 'Amostra \[índice\]\.md:1'
    Invoke-FixtureGit rm -qf -- $name
    Write-Fixture 'README.md' ('binary' + [char]0 + $marker)
    Invoke-FixtureGit add README.md
    Invoke-FixtureGit commit -qm temporary
    Write-Fixture 'README.md' 'clean'
    Invoke-FixtureGit add README.md
    Invoke-FixtureGit commit -qm restored
    Assert-Rejected { & $scan -Range "$base..HEAD" -TextOnly } 'README\.md:1'
    $last = Invoke-FixtureGit rev-parse HEAD
    Write-Fixture 'Example.cs' 'class Example {}'
    Invoke-FixtureGit add Example.cs
    Invoke-FixtureGit commit -qm code
    Assert-Rejected { & $scan -Range "$last..HEAD" -TextOnly } 'Example\.cs'
    & $scan -Range "$last..HEAD"
    $last = Invoke-FixtureGit rev-parse HEAD
    Write-Fixture 'README.md' 'approved'
    Invoke-FixtureGit add README.md
    Invoke-FixtureGit commit -qm docs
    & $scan -Range "$last..HEAD" -TextOnly
    Write-Host 'OK - índice, redação, histórico e envio de textos.'

    # Inicia apenas uma cópia do lançador, com um build fictício que só escreve no log.
    Copy-Item -LiteralPath (Join-Path $repo 'tools\gerar-instalador.cmd') -Destination $tools
    Write-Fixture 'tools\build-release.ps1' "Write-Output 'fake-build'"
    & (Join-Path $tools 'gerar-instalador.cmd')
    $log = Join-Path $work 'docs\instalador\ultimo-build.log'
    if ($LASTEXITCODE -or -not [IO.File]::ReadAllText($log).Contains('fake-build')) { throw 'Log inicial ausente.' }
    Write-Host 'OK - lançador em cópia sem docs.'

    . (Join-Path $github 'comum.ps1')
    . (Join-Path $repo 'tools\entrega.ps1')
    $lock = Enter-BuildLock $work
    try { Assert-Rejected { Enter-BuildLock $work } 'outra compilação' } finally { $lock.Dispose() }
    (Enter-BuildLock $work).Dispose()
    $final = Join-Path $work 'Instalador'
    $manifest = Join-Path $final 'WinStatusBar-update.json'
    $setup = Join-Path $final 'WinStatusBar-Setup.exe'
    $source = Join-Path $work 'candidate.exe'
    $receipt = Join-Path $work 'receipt.json'
    $build = '20260101000100'
    $version = '1.2.3'
    $commit = Invoke-FixtureGit rev-parse HEAD
    if ((Get-ReleaseNotes $work $version $commit) -notlike 'notes*') { throw 'Notas não conferem com o commit.' }
    Write-Fixture 'candidate.exe' 'first'
    Set-LocalDelivery $source $final $version $build
    $lock = [IO.File]::Open($manifest, 'Open', 'Read', 'Read')
    try {
        Write-Fixture 'candidate.exe' 'second'
        Assert-Rejected { Set-LocalDelivery $source $final $version '20260101000200' } '.'
    } finally { $lock.Dispose() }
    if ([IO.File]::ReadAllText($setup) -ne 'first') { throw 'Falha no manifesto perdeu o instalador anterior.' }
    [IO.File]::Copy($setup, "$setup.previous")
    [IO.File]::Copy($source, $setup, $true)
    Restore-LocalDelivery $final
    if ([IO.File]::ReadAllText($setup) -ne 'first') { throw 'Recuperação após interrupção falhou.' }
    Save-ReleaseReceipt $receipt $version $build $commit $setup $manifest
    Assert-ReleaseIdentity $receipt $version $build $commit $setup $manifest

    # Não invocar gh nem git remotos. O primeiro upload chega ao servidor fictício,
    # mas a confirmação se perde. A segunda chamada deve enviar apenas o manifesto.
    . (Join-Path $github 'rascunho.ps1')
    function Test-DraftRecovery {
        $mock = @{ Created = $false; Uploaded = @(); Published = $false; Calls = 0 }
        $tag = "v$version"
        function Invoke-Native([string]$Exe, [string[]]$Arguments, [string]$What) {
            if ($Exe -eq 'git' -and $Arguments[0] -eq 'ls-remote') {
                return "$commit$([char]9)refs/heads/main","$base$([char]9)refs/tags/$tag","$commit$([char]9)refs/tags/$tag^{}"
            }
            if ($Exe -ne 'fake-gh') { throw 'Programa inesperado.' }
            if ($Arguments[0] -eq 'api' -and $Arguments -contains '--paginate') {
                if ($mock.Created) { return "55$([char]9)$tag$([char]9)$((-not $mock.Published).ToString().ToLowerInvariant())" }
                return
            }
            if ($Arguments[0] -eq 'api') {
                return @{ id = 55; tag_name = $tag; target_commitish = $commit; draft = -not $mock.Published; assets = $mock.Uploaded } | ConvertTo-Json -Depth 5
            }
            switch ($Arguments[1]) {
                'create' {
                    if ($mock.Created) { throw 'Rascunho duplicado.' }
                    $mock.Created = $true
                }
                'upload' {
                    $file = Get-Item -LiteralPath $Arguments[3]
                    if ($Arguments -contains '--clobber') { throw 'Sobrescrita indevida.' }
                    $mock.Uploaded += @{ name = $file.Name; size = $file.Length; state = 'uploaded'; digest = "sha256:$((Get-FileHash -LiteralPath $file.FullName).Hash)" }
                    if (++$mock.Calls -eq 1) { throw 'Interrupção simulada.' }
                }
                'edit' { $mock.Published = $true }
                default { throw "Ação inesperada em $What." }
            }
        }
        $action = { Publish-ReleaseDraft 'fake-gh' 'sample/repo' $version $commit $setup $manifest 'notes.md' {} }
        Assert-Rejected $action 'Interrupção simulada'
        $digest = $mock.Uploaded[0].digest
        $mock.Uploaded[0].digest = 'divergent'
        Assert-Rejected $action 'divergente'
        $mock.Uploaded[0].digest = $digest
        & $action
        if (-not $mock.Published -or $mock.Calls -ne 2) { throw 'Retomada incorreta.' }
        Assert-Rejected $action 'já foi publicada'
        Write-Host 'OK - retomada de rascunho, hash divergente e versão já publicada.'
    }
    Test-DraftRecovery
    Assert-Rejected { Assert-ReleaseIdentity $receipt $version $build $base $setup $manifest } 'identidade'
    [IO.File]::Copy($source, $setup, $true)
    Assert-Rejected { Assert-ReleaseIdentity $receipt $version $build $commit $setup $manifest } 'identidade'
    Write-Host 'OK - trava, troca do par, recuperação e identidade.'

    Push-Location $work
    try {
        Invoke-FixtureGit switch -q -c feature
        Assert-Rejected { Get-MainHead } 'ramo main'
        Invoke-FixtureGit switch -q main
        $tree = Invoke-FixtureGit write-tree
        $snapshot = Join-Path $work 'snapshot'
        Export-ReleaseTree $tree $snapshot
        Assert-ReleaseTree $tree $commit
        Write-Fixture 'README.md' 'edited'
        if ([IO.File]::ReadAllText((Join-Path $snapshot 'README.md')) -ne 'approved') { throw 'A cópia mudou junto com a árvore de trabalho.' }
        Assert-Rejected { Assert-ReleaseTree $tree $commit } 'mudou'
    } finally { Pop-Location }
    Write-Host 'OK - ramo e revisão isolada.'

    # Teste da rota -OutputDirectory. Somente a cópia descartável chama a função fictícia.
    function Invoke-FixtureDotnet {
        $global:LASTEXITCODE = 0
        if ($args[0] -ne 'publish') { return }
        $out = $args[[array]::IndexOf($args, '-o') + 1]
        [void][IO.Directory]::CreateDirectory($out)
        $exe = [IO.Path]::GetFileNameWithoutExtension($args[1]) + '.exe'
        [IO.File]::WriteAllText((Join-Path $out $exe), 'fixture')
    }
    $original = [IO.File]::ReadAllText((Join-Path $repo 'tools\build-release.ps1'))
    $fake = $original.Replace("'C:\Program Files\dotnet\dotnet.exe'", "'Invoke-FixtureDotnet'").Replace('50MB','1')
    if ($fake -match 'dotnet\.exe' -or $fake -notmatch 'Invoke-FixtureDotnet') { throw 'Não foi possível isolar o compilador fictício.' }
    $copy = Join-Path $tools 'output-test.ps1'
    [IO.File]::WriteAllText($copy, $fake, [Text.UTF8Encoding]::new($true))
    Copy-Item -LiteralPath (Join-Path $repo 'tools\entrega.ps1') -Destination $tools
    Write-Fixture 'Directory.Build.props' '<Project><PropertyGroup><Version>1.2.3</Version></PropertyGroup></Project>'
    [void][IO.Directory]::CreateDirectory((Join-Path $work 'src'))
    [void][IO.Directory]::CreateDirectory((Join-Path $work 'tests'))
    $output = Join-Path $work 'artifacts\build-20260101000000-aabbccdd\out'
    & $copy -OutputDirectory $output
    if ([IO.File]::ReadAllText((Join-Path $output 'WinStatusBar-1.2.3-Setup.exe')) -ne 'fixture') { throw 'Saída independente inválida.' }
    if ([IO.File]::ReadAllText($setup) -ne 'second') { throw 'Saída independente alterou a entrega local.' }
    Write-Host 'OK - saída isolada e preservada durante a limpeza.'
} finally {
    $env:GIT_CONFIG_GLOBAL = $oldGitGlobal
    $env:GIT_CONFIG_NOSYSTEM = $oldGitSystem
    $full = [IO.Path]::GetFullPath($work)
    if ($full.StartsWith("$repo\artifacts\release-test-", [StringComparison]::OrdinalIgnoreCase) -and [IO.Directory]::Exists($full)) {
        Remove-Item -LiteralPath $full -Recurse -Force
    }
}
