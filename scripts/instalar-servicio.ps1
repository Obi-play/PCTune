#Requires -RunAsAdministrator
<#
.SYNOPSIS
  Instala PCTune Service como servicio de Windows.

.DESCRIPTION
  Copia el servicio a "%ProgramFiles%\PCTune\Service" (carpeta que solo pueden modificar los administradores:
  si el ejecutable estuviera en una carpeta del usuario, cualquiera podría sustituirlo y ganar privilegios)
  y lo registra con inicio automático.

  Antes hay que publicarlo:
    dotnet publish src/PCTune.Service -c Release -o publish/service

.EXAMPLE
  .\scripts\instalar-servicio.ps1
#>
param(
    [string]$Origen = (Join-Path $PSScriptRoot "..\publish\service")
)

$ErrorActionPreference = "Stop"
$nombre = "PCTuneService"
$destino = Join-Path $env:ProgramFiles "PCTune\Service"

$exeOrigen = Join-Path $Origen "PCTune.Service.exe"
if (-not (Test-Path $exeOrigen)) {
    throw "No se encuentra $exeOrigen. Publica antes con: dotnet publish src/PCTune.Service -c Release -o publish/service"
}

if (Get-Service $nombre -ErrorAction SilentlyContinue) {
    Write-Host "El servicio ya existe: se detiene para actualizarlo."
    Stop-Service $nombre -Force
}

New-Item -ItemType Directory -Force $destino | Out-Null
Copy-Item (Join-Path $Origen "*") $destino -Recurse -Force
$exe = Join-Path $destino "PCTune.Service.exe"

if (-not (Get-Service $nombre -ErrorAction SilentlyContinue)) {
    New-Service -Name $nombre -DisplayName "PCTune Service" `
        -Description "Lee sensores para PCTune y ejecuta solo una lista cerrada de acciones. Nunca escribe en la BIOS." `
        -BinaryPathName "`"$exe`"" -StartupType Automatic | Out-Null
}

Start-Service $nombre
Get-Service $nombre | Format-Table Name, Status, StartType
Write-Host "Instalado en $destino. Registro: $env:ProgramData\PCTune\logs\service.log"
