#requires -Version 7.4
[CmdletBinding()]
param([switch] $NoRestore)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$name = 'FCG.Notifications.Lambda'
$project = Join-Path $root "src/$name/$name.csproj"
$output = Join-Path $root 'artifacts/notifications-lambda'
$work = Join-Path $output ([guid]::NewGuid().ToString('N'))
$publish = Join-Path $work 'publish'
$zip = Join-Path $work "$name.zip"
$target = Join-Path $output "$name.zip"
New-Item -ItemType Directory -Path $publish -Force | Out-Null

try {
    $flags = @()
    if ($NoRestore) { $flags += '--no-restore' }
    dotnet publish $project -c Release -f net8.0 --self-contained false -p:UseAppHost=false -p:DebugType=None -o $publish -m:1 @flags
    if ($LASTEXITCODE) { throw 'Falha na publicação da Lambda.' }

    # Ordem e timestamps estáveis evitam atualizar a função apenas pela data do build.
    $files = Get-ChildItem -LiteralPath $publish -File -Recurse -Force |
        Sort-Object FullName -CaseSensitive
    $archive = [IO.Compression.ZipFile]::Open($zip, 'Create')
    try {
        foreach ($file in $files) {
            $entryName = [IO.Path]::GetRelativePath($publish, $file.FullName).Replace('\', '/')
            $entry = $archive.CreateEntry($entryName)
            $entry.LastWriteTime = [DateTimeOffset]::UnixEpoch.AddYears(30)
            $stream = $entry.Open()
            try {
                $source = $file.OpenRead()
                try { $source.CopyTo($stream) } finally { $source.Dispose() }
            } finally { $stream.Dispose() }
        }
    } finally { $archive.Dispose() }

    $check = Join-Path $work 'check'
    [IO.Compression.ZipFile]::ExtractToDirectory($zip, $check)
    $deps = Get-Content -LiteralPath (Join-Path $check "$name.deps.json") -Raw | ConvertFrom-Json -AsHashtable
    $runtime = Get-Content -LiteralPath (Join-Path $check "$name.runtimeconfig.json") -Raw | ConvertFrom-Json
    if ($runtime.runtimeOptions.tfm -cne 'net8.0') { throw 'Runtime inesperado.' }
    $libraries = $deps.targets[$deps.runtimeTarget.name]
    if (!$libraries) { throw 'Manifesto de dependências vazio.' }
    foreach ($library in $libraries.Values) {
        if (!$library.runtime) { continue }
        foreach ($asset in $library.runtime.Keys) {
            $dll = [IO.Path]::GetFileName($asset)
            if (!(Test-Path -LiteralPath (Join-Path $check $dll) -PathType Leaf)) {
                throw "Dependência ausente na raiz do ZIP: $dll"
            }
        }
    }

    # Verifica o método no assembly extraído, sem invocar o handler nem construir a DI.
    $assembly = [Reflection.Assembly]::Load([IO.File]::ReadAllBytes((Join-Path $check "$name.dll")))
    $type = $assembly.GetType("$name.NotificationsFunction", $true)
    $method = $type.GetMethod('FunctionHandler', [Reflection.BindingFlags]'Public, Static')
    if (!$method) { throw 'Handler público e estático ausente.' }
    $handler = $assembly.GetName().Name + '::' + $type.FullName + '::' + $method.Name
    $tf = Get-Content -LiteralPath (Join-Path $root 'terraform/modules/notifications-lambda/main.tf') -Raw
    if ($tf -cnotmatch ('(?m)^\s*handler\s*=\s*"' + [regex]::Escape($handler) + '"\s*$')) {
        throw 'Handler do Terraform divergente do assembly publicado.'
    }
    $hash = (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash
    Move-Item -LiteralPath $zip -Destination $target -Force
    [pscustomobject]@{ Package = $target; Handler = $handler; SHA256 = $hash; Files = $files.Count }
} finally {
    $resolved = (Resolve-Path -LiteralPath $work).Path
    if ((Split-Path -Parent $resolved) -eq $output -and (Split-Path -Leaf $resolved) -match '^[a-f0-9]{32}$') {
        Remove-Item -LiteralPath $resolved -Recurse -Force
    }
}
