# Conteúdo do índice por padrão. -Paths lê a pasta de trabalho explicitamente.
# -Range (ex.: origin/main..HEAD) confere todos os commits e -TextOnly limita os caminhos publicados.
[CmdletBinding(DefaultParameterSetName='Index')]
param(
    [Parameter(Mandatory, ParameterSetName='Files')][string[]]$Paths,
    [Parameter(Mandatory, ParameterSetName='History')][ValidatePattern('^[A-Za-z0-9][A-Za-z0-9_./~^-]*$')][string]$Range,
    [Parameter(ParameterSetName='History')][switch]$TextOnly
)
$ErrorActionPreference = 'Stop'
$root = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
# Os dois arquivos que tratam de segredos de propósito (máscara e testes com valores falsos).
$allowed = @('src/WinStatusBar.Core/Clip/SecretMask.cs', 'tests/WinStatusBar.Tests/SecretMaskTests.cs')
$blockedExtensions = @('.pfx', '.p12', '.pem', '.key')
# Tokens e chaves + nomes da rede interna e da empresa, que ficam em nomes-internos.txt (fora do git: a lista não
# pode ir para o repositório público). Uma expressão regular por linha.
# "sk-" só conta no começo de uma palavra: "task-0123…" (identificador de tarefa) não é chave.
$pattern = '(?<![A-Za-z0-9])sk-(proj-|svcacct-|admin-|ant-)?[A-Za-z0-9_\-]{20,}|gh[pousr]_[A-Za-z0-9]{30,}|github_pat_[A-Za-z0-9_]{40,}|AIza[0-9A-Za-z_\-]{35}|AKIA[0-9A-Z]{16}|xox[abpr]-[A-Za-z0-9-]{10,}|-----BEGIN [A-Z ]*PRIVATE KEY-----'
$internal = Join-Path $PSScriptRoot 'nomes-internos.txt'
if (Test-Path -LiteralPath $internal) {
    $names = @(Get-Content -LiteralPath $internal -Encoding UTF8 | Where-Object { $_.Trim() })
    if ($names) { $pattern += '|' + ($names -join '|') }
} else { Write-Warning 'nomes-internos.txt ausente: nomes internos não serão conferidos.' }

try {
    $detector = [regex]::new($pattern, 'IgnoreCase,CultureInvariant', [TimeSpan]::FromSeconds(15))
} catch { throw 'Expressão de verificação inválida. Confira nomes-internos.txt.' }

. (Join-Path $PSScriptRoot 'comum.ps1')

function Test-Content([string]$Value, [string]$Location) {
    try { $hit = $detector.Match($Value) }
    catch { throw "Não foi possível verificar $Location. Envio bloqueado." }
    if ($hit.Success) {
        $number = 1 + [regex]::Matches($Value.Substring(0, $hit.Index), "\r\n?|\n").Count
        throw "Possível segredo ou nome interno em ${Location}:$number. Envio bloqueado."
    }
}

function Test-ReleasePath([string]$Name) {
    if ($detector.IsMatch($Name)) { throw 'Nome de arquivo com possível segredo ou nome interno. Envio bloqueado.' }
    if ($TextOnly -and $Name -cnotmatch '^(?:README\.md|CHANGELOG(?:\.en)?\.md|docs/screenshots/[^/\\]+\.(?:png|webp|jpe?g|gif))\z') {
        throw "O envio de textos não permite $Name. Use o fluxo de release."
    }
    if ($blockedExtensions -contains [IO.Path]::GetExtension($Name)) { throw "$Name (arquivo de chave ou certificado). Envio bloqueado." }
}

function Test-GitChanges([string]$Command, [string]$Commit) {
    # --no-renames mostra as duas pontas (inclusive remoções). -z preserva caminhos literais.
    $raw = Read-GitObjectText $root "$Command --no-ext-diff --no-textconv --no-renames --raw --no-abbrev -z $Commit --"
    if (-not $raw) { return }
    $parts = $raw.Split([char]0)
    if ($parts[-1] -or $parts.Length % 2 -ne 1) { throw 'Lista incompleta de objetos do Git.' }
    for ($i = 0; $i -lt $parts.Length - 1; $i += 2) {
        if ($parts[$i] -cnotmatch '^:[0-7]{6} ([0-7]{6}) [0-9a-f]+ ([0-9a-f]{40,64}) ([AMTD])$') {
            throw 'Alteração não reconhecida ou conflito no índice. Envio bloqueado.'
        }
        $mode, $objectId, $status = $Matches[1], $Matches[2], $Matches[3]
        $name = $parts[$i + 1]
        if ($status -eq 'D' -and -not $TextOnly) { continue }
        Test-ReleasePath $name
        if ($status -eq 'D') { continue }
        if ($mode -notin '100644','100755') { throw "Tipo de arquivo não permitido: $name." }
        if ($allowed -ccontains $name -or -not $checked.Add($objectId)) { continue }
        $blob = Read-GitObjectText $root "cat-file blob $objectId" -Binary
        Test-Content $blob "$Commit $name".Trim()
    }
}

$checked = [Collections.Generic.HashSet[string]]::new()
if ($Range) {
    $commits = Read-GitObjectText $root "rev-list $Range --"
    foreach ($commit in ($commits -split '\r?\n')) {
        if (-not $commit) { continue }
        if ($commit -cnotmatch '^[0-9a-f]{40,64}$') { throw 'Identificador de commit inválido.' }
        Test-Content (Read-GitObjectText $root "log -1 --no-color --format=%B $commit --") "mensagem do commit $commit"
        Test-GitChanges 'diff-tree --root -r -m --no-commit-id' $commit
    }
} elseif ($Paths) {
    foreach ($path in $Paths) {
        $name = $path -replace '\\', '/'
        Test-ReleasePath $name
        if ($allowed -ccontains $name) { continue }
        $file = if ([IO.Path]::IsPathRooted($path)) { $path } else { Join-Path $root $path }
        Test-Content ([IO.File]::ReadAllText($file)) $name
    }
} else {
    Test-GitChanges 'diff --cached' ''
}
Write-Host 'Nenhum segredo encontrado.'
