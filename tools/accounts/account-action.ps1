param(
  [ValidateSet('claude','codex','gemini')][string]$Provider,
  [ValidateSet('login','logout','status','manage')][string]$Action,
  [string]$CliPath,
  [string]$GeminiScript
)
$ErrorActionPreference = 'Stop'
try {
  Write-Host ('Auxiliar: ' + $PSCommandPath)
  if ($CliPath) {
    # Caminho exato passado pelo runtime da barra. Se tiver sumido, nao trocar de CLI ou conta.
    $cli = (Get-Item -LiteralPath $CliPath -ErrorAction Stop).FullName
    if (-not (Test-Path -LiteralPath $cli -PathType Leaf)) { throw 'CLI indisponivel.' }
    if ($Provider -eq 'gemini') {
      if ([IO.Path]::GetFileName($cli) -ne 'node.exe' -or -not $GeminiScript -or
          -not (Test-Path -LiteralPath $GeminiScript -PathType Leaf)) { throw 'Gemini CLI indisponivel.' }
    } elseif ([IO.Path]::GetFileName($cli) -notin @("$Provider.exe", "$Provider.cmd")) { throw 'CLI incorreto.' }
  } else {
    # Atalhos .cmd avulsos: mesma prioridade de pastas dos runtimes.
    $cli = $null
    $npm = Join-Path $env:APPDATA 'npm'
    $localBin = Join-Path $env:USERPROFILE '.local/bin'
    if ($Provider -eq 'claude') {
      $cli = Get-ChildItem -LiteralPath (Join-Path $env:LOCALAPPDATA 'Claude-Data') -Directory -ErrorAction SilentlyContinue |
        ForEach-Object {
          $dir = Join-Path $_.FullName 'claude-code'
          if (Test-Path -LiteralPath $dir -PathType Container) {
            Get-ChildItem -LiteralPath $dir -File -Filter claude.exe -Recurse -ErrorAction SilentlyContinue
          }
        } | Sort-Object LastWriteTimeUtc -Descending | Select-Object -First 1 -ExpandProperty FullName
      $candidateDirs = @($localBin, $npm)
    } elseif ($Provider -eq 'codex') {
      $cli = Get-ChildItem -LiteralPath (Join-Path $env:LOCALAPPDATA 'OpenAI/Codex/bin') -File -Filter codex.exe -Recurse -ErrorAction SilentlyContinue |
        Sort-Object LastWriteTimeUtc -Descending | Select-Object -First 1 -ExpandProperty FullName
      $candidateDirs = @((Join-Path $env:LOCALAPPDATA 'Microsoft/WinGet/Links'), $npm, (Join-Path $env:USERPROFILE 'scoop/shims'), $localBin)
    } else {
      $package = Join-Path $npm 'node_modules/@google/gemini-cli'
      $bin = (Get-Content -LiteralPath (Join-Path $package 'package.json') -Raw | ConvertFrom-Json).bin
      $relative = if ($bin -is [string]) { $bin } else { $bin.gemini }
      $GeminiScript = (Get-Item -LiteralPath (Join-Path $package $relative) -ErrorAction Stop).FullName
      $candidateDirs = @($npm, (Join-Path $env:ProgramFiles 'nodejs'))
    }
    if (-not $cli) {
      foreach ($scope in @('Process','User','Machine')) {
        $candidateDirs += [Environment]::GetEnvironmentVariable('PATH', $scope) -split ';'
      }
      $names = if ($Provider -eq 'gemini') { 'node.exe' } else { "$Provider.exe", "$Provider.cmd" }
      foreach ($dir in $candidateDirs) {
        if ([string]::IsNullOrWhiteSpace($dir)) { continue }
        $expanded = [Environment]::ExpandEnvironmentVariables($dir.Trim())
        if (-not [IO.Path]::IsPathRooted($expanded)) { continue }
        foreach ($name in $names) {
          try {
            $candidate = Join-Path $expanded $name
            if (Test-Path -LiteralPath $candidate -PathType Leaf) { $cli = $candidate; break }
          } catch { continue }
        }
        if ($cli) { break }
      }
    }
  }
  if (-not $cli) { throw 'CLI nao encontrado. Instale pelo site oficial e atualize o estado nas configuracoes.' }
  Write-Host ('CLI: ' + $cli)
  if ($Provider -eq 'gemini') {
    Write-Host 'No Gemini CLI, use /auth para gerenciar a autenticacao. A chave da barra e removida separadamente nas configuracoes.'
    & $cli $GeminiScript
  } elseif ($Provider -eq 'claude') {
    & $cli auth $Action
  } elseif ($Action -eq 'status') {
    & $cli login status
  } else {
    & $cli $Action
  }
  if ($LASTEXITCODE -ne 0) { throw ('O CLI terminou com codigo ' + $LASTEXITCODE + '. Verifique a mensagem acima; nenhuma conclusao de sucesso foi registrada.') }
  Write-Host 'Operacao encerrada pelo CLI. Volte a barra e clique em Atualizar estado local.'
} catch { Write-Host ('ERRO: ' + $_.Exception.Message) -ForegroundColor Red }
[void](Read-Host 'Pressione Enter para fechar')
