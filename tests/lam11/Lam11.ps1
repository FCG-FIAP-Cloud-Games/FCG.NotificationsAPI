#requires -Version 7.4
[CmdletBinding()]
param(
    [ValidateSet('Verify','Start','Run','Stop')] [string]$Action = 'Verify',
    [ValidatePattern('^lam11-[a-f0-9]{32}$')] [string]$Project
)
$ErrorActionPreference = 'Stop'
$image = 'motoserver/moto:5.1.17'
$pipe = 'npipe:////./pipe/dockerDesktopLinuxEngine'
$owner = 'fcg-notifications-lam11'
$tests = Join-Path $PSScriptRoot '../FCG.Notifications.Lambda.UnitTests/FCG.Notifications.Lambda.UnitTests.csproj'
if ($Action -in 'Start','Verify') {
    if ($Project) { throw 'Start e Verify geram um projeto novo.' }
    $Project = 'lam11-' + [guid]::NewGuid().ToString('N')
} elseif (!$Project) { throw 'Informe -Project com o nome gerado por Start.' }
if ($env:DOCKER_CONTEXT) { throw 'Remova DOCKER_CONTEXT antes de usar o pipe local fixo.' }

function Invoke-LocalDocker {
    docker --host $pipe @args
    if ($LASTEXITCODE) { throw "Falha no Docker local ($($args[0])). Operação interrompida." }
}

function Get-LabContainer {
    $info = (Invoke-LocalDocker container inspect $Project | ConvertFrom-Json)[0]
    if ($info.Name -cne "/$Project" -or $info.Config.Labels.'fcg.lam11.owner' -cne $owner -or
        $info.Config.Labels.'fcg.lam11.project' -cne $Project -or $info.Config.Image -cne $image -or
        $info.Id -cnotmatch '^[a-f0-9]{64}$' -or $info.HostConfig.NetworkMode -cne 'none' -or
        $info.HostConfig.Privileged -or $info.Mounts.Count -or $info.HostConfig.PublishAllPorts -or
        @($info.NetworkSettings.Networks.PSObject.Properties.Name | Where-Object { $_ -ne 'none' }).Count) {
        throw 'Propriedade ou isolamento do contêiner não comprovados.'
    }
    return $info
}

function Stop-Lab {
    $id = (Get-LabContainer).Id
    Invoke-LocalDocker container rm --force $id | Out-Null
    if (Invoke-LocalDocker container ls -aq --no-trunc --filter "id=$id") { throw 'Falha na limpeza.' }
    Write-Host "Remoção confirmada para $Project. Nenhuma rede ou volume criado."
}

function Invoke-Cases {
    $container = Get-LabContainer
    if (!$container.State.Running) { throw 'O contêiner não está em execução.' }
    $id = $container.Id
    Invoke-LocalDocker cp "$PSScriptRoot/bridge.py" "$($id):/tmp/lam11.py"
    $oldId = $env:FCG_LAM11_CONTAINER
    $oldName = $env:FCG_LAM11_PROJECT
    try {
        $env:FCG_LAM11_CONTAINER = $id
        $env:FCG_LAM11_PROJECT = $Project
        dotnet test $tests --no-build --filter 'FullyQualifiedName~Lam11Tests' --logger 'console;verbosity=detailed'
        if ($LASTEXITCODE) { throw 'Falha nos cenários .NET.' }
        foreach ($queue in 'users','payments') {
            $proof = Invoke-LocalDocker exec $id cat "/tmp/lam11-$queue.ok"
            if ($proof -cne "$Project-$queue") { throw 'Execução Moto não comprovada.' }
        }
    } finally {
        $env:FCG_LAM11_CONTAINER = $oldId
        $env:FCG_LAM11_PROJECT = $oldName
    }
}

if ($Action -eq 'Stop') { Stop-Lab; return }
if ($Action -eq 'Run') { Invoke-Cases; return }
if ((Invoke-LocalDocker info --format '{{.OSType}}') -cne 'linux') { throw 'Docker Linux local obrigatório.' }
Write-Host "Projeto $Project"
$run = @('run', '-d', '--pull=never', '--network=none', '--name', $Project,
    '--label', "fcg.lam11.owner=$owner", '--label', "fcg.lam11.project=$Project",
    '-e', "LAM11_PROJECT=$Project", '-e', 'AWS_ACCESS_KEY_ID=testing', '-e', 'AWS_SECRET_ACCESS_KEY=testing',
    '-e', 'AWS_EC2_METADATA_DISABLED=true', '-e', 'AWS_CONFIG_FILE=/dev/null',
    '-e', 'AWS_SHARED_CREDENTIALS_FILE=/dev/null', '-e', 'AWS_ENDPOINT_URL=http://127.0.0.1:5000',
    '-e', 'AWS_ENDPOINT_URL_SQS=http://127.0.0.1:5000', '-e', 'AWS_DEFAULT_REGION=us-east-1',
    '-e', 'HTTP_PROXY=', '-e', 'HTTPS_PROXY=', '-e', 'ALL_PROXY=', '-e', 'NO_PROXY=*', $image)
$id = Invoke-LocalDocker @run
$keep = $false
try {
    if ((Get-LabContainer).Id -cne $id) { throw 'Contêiner divergente.' }
    if ($Action -eq 'Start') {
        $keep = $true
        return $Project
    }
    Invoke-Cases
} finally {
    if (!$keep) { Stop-Lab }
}
