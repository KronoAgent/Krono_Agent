param([switch]$Publish)
$ErrorActionPreference = 'Stop'
$dotnet = Get-Command dotnet -ErrorAction SilentlyContinue
if (!$dotnet) {
    $dotnetPath = Join-Path $env:ProgramFiles 'dotnet/dotnet.exe'
    if (!(Test-Path -LiteralPath $dotnetPath)) { throw 'Install .NET 10 SDK to build the native Windows app.' }
    $env:PATH = (Split-Path $dotnetPath) + ';' + $env:PATH
} else { $dotnetPath = $dotnet.Source }
node scripts/build-engine.cjs
if ($LASTEXITCODE -ne 0) { throw 'Agent engine build failed' }
$version = (Get-Content -LiteralPath (Join-Path $PSScriptRoot '../package.json') -Raw | ConvertFrom-Json).version
if ($Publish) {
    # Publishing into an old output leaves obsolete executable names behind.
    $workspaceRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
    $publishDirectory = [IO.Path]::GetFullPath((Join-Path $workspaceRoot 'release/Krono-Agent'))
    if (!$publishDirectory.StartsWith($workspaceRoot + [IO.Path]::DirectorySeparatorChar)) { throw 'Publish output must stay inside the workspace.' }
    $running = Get-Process -Name 'KronoAgent','Krono.Agent' -ErrorAction SilentlyContinue | Where-Object { $_.Path -and $_.Path.StartsWith($publishDirectory + [IO.Path]::DirectorySeparatorChar) }
    if ($running) { throw 'Close Krono before replacing its published output.' }
    if (Test-Path -LiteralPath $publishDirectory) {
        $resolved = (Resolve-Path -LiteralPath $publishDirectory).Path
        if ($resolved -ne $publishDirectory) { throw 'Unexpected publish directory resolution.' }
        Remove-Item -LiteralPath $publishDirectory -Recurse -Force
    }
    & $dotnetPath publish native/Krono.Agent/Krono.Agent.csproj -c Release -p:Platform=x64 "-p:Version=$version" -r win-x64 --self-contained true -p:PublishTrimmed=false -p:PublishReadyToRun=false -o release/Krono-Agent
    if ($LASTEXITCODE -ne 0) { throw 'Native Windows publish failed' }
    & "$PSScriptRoot/bundle-title-model.ps1" -Destination (Join-Path $publishDirectory 'TitleModel')
} else { & $dotnetPath build native/Krono.Agent/Krono.Agent.csproj -p:Platform=x64 "-p:Version=$version" }
if ($LASTEXITCODE -ne 0) { throw 'Native Windows build failed' }
