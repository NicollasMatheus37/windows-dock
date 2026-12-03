<#
.SYNOPSIS
    Instala (ou atualiza) a Windows Dock em Release numa pasta fixa e liga o início com o Windows.

.DESCRIPTION
    1. Compila em Release para artifacts\publish.
    2. Encerra qualquer dock rodando (Debug ou instalada) e devolve a taskbar.
    3. Copia para a pasta de instalação (padrão: %LOCALAPPDATA%\Programs\WindowsDock).
    4. Aponta o início com o Windows (HKCU\...\Run) para o executável instalado.
    5. Abre a dock instalada.

    Preferências, logins e log ficam em %LOCALAPPDATA%\WindowsDock e não são tocados.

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

function Stop-Dock([string]$exe) {
    # --restore-taskbar encerra todas as docks (pelo nome do processo) e devolve a taskbar.
    if (Test-Path $exe) {
        Start-Process -FilePath $exe -ArgumentList '--restore-taskbar' -Wait
        Start-Sleep -Milliseconds 800
    }
}

if ($Uninstall) {
    Stop-Dock $installedExe
    Remove-ItemProperty -Path $runKey -Name 'WindowsDock' -ErrorAction SilentlyContinue
    # Só apaga a pasta se ela for mesmo uma instalação da dock.
    if (Test-Path $installedExe) {
        Remove-Item -Recurse -Force $InstallDir
    }
    Write-Host "Dock desinstalada. Preferências e logins continuam em $env:LOCALAPPDATA\WindowsDock."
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

Set-ItemProperty -Path $runKey -Name 'WindowsDock' -Value "`"$installedExe`" --autostart"
Write-Host 'Início com o Windows apontando para a dock instalada.'

if (-not $NoStart) {
    Start-Process -FilePath $installedExe
    Write-Host 'Dock instalada aberta.'
}
