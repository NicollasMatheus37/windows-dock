<#
.SYNOPSIS
    Instala (ou atualiza) a Windows Dock em Release numa pasta fixa e liga o início com o Windows.

.DESCRIPTION
    1. Compila em Release para artifacts\publish.
    2. Encerra qualquer dock rodando (Debug ou instalada) e devolve a taskbar.
    3. Copia para a pasta de instalação (padrão: %LOCALAPPDATA%\Programs\WindowsDock).
    4. Traz os dados que ficaram presos num app empacotado (veja abaixo), se for o caso.
    5. Aponta o início com o Windows (HKCU\...\Run) para o executável instalado.
    6. Abre a dock instalada.

    Preferências, logins e log ficam em %LOCALAPPDATA%\WindowsDock e não são tocados.

    Rode num PowerShell aberto pelo menu Iniciar. Processos iniciados pelo app Claude (MSIX)
    têm as gravações no HKCU e as pastas novas do AppData desviadas para a cópia privada do
    pacote: o início com o Windows não chegaria ao registro real. O script confere a gravação
    pelo WMI e para com um aviso nesse caso.

.EXAMPLE
    .\scripts\install.ps1
.EXAMPLE
    .\scripts\install.ps1 -Uninstall
#>
param(
    [string]$InstallDir = (Join-Path $env:LOCALAPPDATA 'Programs\WindowsDock'),
    [switch]$NoStart,
    [switch]$Uninstall
)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$project = Join-Path $root 'src\WindowsDock\WindowsDock.csproj'
$staging = Join-Path $root 'artifacts\publish'
$runKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
$installedExe = Join-Path $InstallDir 'WindowsDock.exe'
$dataDir = Join-Path $env:LOCALAPPDATA 'WindowsDock'

function Test-RealRunValue([string]$expected) {
    # Lê a chave Run pelo serviço do WMI, que enxerga o registro real do usuário mesmo quando
    # este processo está num contêiner que desvia as gravações no HKCU.
    $sid = [System.Security.Principal.WindowsIdentity]::GetCurrent().User.Value
    $result = Invoke-CimMethod -Namespace 'root\default' -ClassName StdRegProv -MethodName GetStringValue -Arguments @{
        hDefKey = [uint32]2147483651 # HKEY_USERS
        sSubKeyName = "$sid\Software\Microsoft\Windows\CurrentVersion\Run"
        sValueName = 'WindowsDock'
    }
    return $result.sValue -eq $expected
}

function Stop-Dock([string]$exe) {
    # --restore-taskbar encerra todas as docks (pelo nome do processo) e devolve a taskbar.
    if (Test-Path $exe) {
        Start-Process -FilePath $exe -ArgumentList '--restore-taskbar' -Wait
        Start-Sleep -Milliseconds 800
    }
}

function Import-PackagedData {
    # Uma dock aberta de dentro de um app empacotado gravou layout, preferências e login do
    # claude.ai em Packages\<app>\LocalCache\Local\WindowsDock. Traz para a pasta real se ela
    # ainda não tiver um layout próprio.
    if (Test-Path (Join-Path $dataDir 'dock.json')) { return }
    $source = Get-ChildItem (Join-Path $env:LOCALAPPDATA 'Packages\*\LocalCache\Local\WindowsDock\dock.json') -ErrorAction SilentlyContinue |
        Sort-Object LastWriteTime -Descending | Select-Object -First 1
    if (-not $source) { return }
    $from = $source.DirectoryName
    Write-Host "Trazendo layout e preferências de $from..."
    robocopy $from $dataDir /E /XF dock.log taskbar-state.txt /NFL /NDL /NJH /NJS /NP | Out-Null
    if ($LASTEXITCODE -ge 8) { throw "Falha ao copiar os dados (robocopy $LASTEXITCODE)." }
    $global:LASTEXITCODE = 0
}

if ($Uninstall) {
    Stop-Dock $installedExe
    Remove-ItemProperty -Path $runKey -Name 'WindowsDock' -ErrorAction SilentlyContinue
    # Só apaga a pasta se ela for mesmo uma instalação da dock.
    if (Test-Path $installedExe) {
        Remove-Item -Recurse -Force $InstallDir
    }
    Write-Host "Dock desinstalada. Preferências e logins continuam em $dataDir."
    return
}

Write-Host 'Compilando em Release...'
dotnet publish $project -c Release -o $staging --nologo
if ($LASTEXITCODE -ne 0) { throw 'Falha no dotnet publish.' }

Write-Host 'Encerrando a dock que estiver rodando...'
Stop-Dock (Join-Path $staging 'WindowsDock.exe')

Write-Host "Copiando para $InstallDir..."
New-Item -ItemType Directory -Force -Path $InstallDir | Out-Null
robocopy $staging $InstallDir /MIR /NFL /NDL /NJH /NJS /NP | Out-Null
if ($LASTEXITCODE -ge 8) { throw "Falha ao copiar (robocopy $LASTEXITCODE)." }
$global:LASTEXITCODE = 0 # 1–7 = cópia feita

Import-PackagedData

$command = "`"$installedExe`" --autostart"
Set-ItemProperty -Path $runKey -Name 'WindowsDock' -Value $command
if (-not (Test-RealRunValue $command)) {
    throw 'O início com o Windows ficou numa cópia desviada do registro (PowerShell dentro de um app ' +
          'empacotado ou contêiner, como o terminal do app Claude). Abra o PowerShell pelo menu Iniciar e rode o script de novo.'
}
Write-Host 'Início com o Windows apontando para a dock instalada.'

if (-not $NoStart) {
    Start-Process -FilePath $installedExe
    Write-Host 'Dock instalada aberta.'
}
