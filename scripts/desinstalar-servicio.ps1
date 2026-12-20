#Requires -RunAsAdministrator
<#
.SYNOPSIS
  Detiene y elimina PCTune Service y su carpeta en Archivos de programa.
  El registro en %ProgramData%\PCTune\logs se conserva.
#>
$ErrorActionPreference = "Stop"
$nombre = "PCTuneService"

if (Get-Service $nombre -ErrorAction SilentlyContinue) {
    Stop-Service $nombre -Force -ErrorAction SilentlyContinue
    sc.exe delete $nombre | Out-Null
    Write-Host "Servicio eliminado."
} else {
    Write-Host "El servicio no estaba instalado."
}

$carpeta = Join-Path $env:ProgramFiles "PCTune\Service"
if (Test-Path $carpeta) {
    Remove-Item $carpeta -Recurse -Force
    Write-Host "Carpeta eliminada: $carpeta"
}
