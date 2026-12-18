param([Parameter(Mandatory)][string]$Destination)
$ErrorActionPreference = 'Stop'
$cache = Join-Path ([IO.Path]::GetTempPath()) 'krono-title-assets-b6500'
New-Item -ItemType Directory -Path $cache, $Destination -Force | Out-Null
function Get-VerifiedAsset([string]$Url, [string]$Path, [string]$Sha256) {
    if (!(Test-Path -LiteralPath $Path) -or (Get-FileHash -LiteralPath $Path).Hash -ne $Sha256) {
        curl.exe --fail --location --silent --show-error --retry 3 $Url --output $Path
        if ($LASTEXITCODE -ne 0 -or (Get-FileHash -LiteralPath $Path).Hash -ne $Sha256) {
            throw "Could not verify title model asset $Url"
        }
    }
}
$archive = Join-Path $cache 'llama.zip'
$model = Join-Path $cache 'model.gguf'
$revision = '9217f5db79a29953eb74d5343926648285ec7e67'
$repo = "https://huggingface.co/Qwen/Qwen2.5-0.5B-Instruct-GGUF/resolve/$revision"
Get-VerifiedAsset 'https://github.com/ggml-org/llama.cpp/releases/download/b6500/llama-b6500-bin-win-cpu-x64.zip' $archive '73e00267e852e666a6fce2c3fb7a2603dd1934a37259f3f45c2c1b6983fa605a'
Get-VerifiedAsset "$repo/qwen2.5-0.5b-instruct-q4_k_m.gguf" $model '74a4da8c9fdbcd15bd1f6d01d621410d31c6fc00986f5eb687824e7b93d7a9db'
$runtime = Join-Path $cache 'runtime'
Expand-Archive -LiteralPath $archive -DestinationPath $runtime -Force
Copy-Item -LiteralPath $model -Destination $Destination
Get-ChildItem -LiteralPath $runtime -File | Where-Object { $_.Name -eq 'llama-cli.exe' -or $_.Extension -eq '.dll' } | Copy-Item -Destination $Destination
if (!(Test-Path -LiteralPath (Join-Path $Destination 'llama-cli.exe'))) { throw 'Title model runner is missing.' }
Invoke-WebRequest "$repo/LICENSE" -OutFile (Join-Path $Destination 'Qwen-LICENSE.txt')
Invoke-WebRequest 'https://raw.githubusercontent.com/ggml-org/llama.cpp/b6500/LICENSE' -OutFile (Join-Path $Destination 'llama.cpp-LICENSE.txt')
