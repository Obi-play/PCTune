#Requires -RunAsAdministrator
<#
.SYNOPSIS
  Desinstala la aplicación PCTune: carpeta, acceso directo del menú Inicio y registro en Aplicaciones instaladas.
  No toca el servicio (scripts\desinstalar-servicio.ps1) ni tus datos (%LOCALAPPDATA%\PCTune: historial, resultados).
#>
$ErrorActionPreference = "Stop"
$destino = Join-Path $env:ProgramFiles "PCTune\App"

$abiertas = @(Get-Process PCTune -ErrorAction SilentlyContinue | Where-Object { $_.Path -like "$destino*" })
$abiertas | Stop-Process -Force
# Esperar a que terminen de cerrarse: si no, sus archivos siguen en uso y no se pueden sustituir.
$abiertas | Wait-Process -Timeout 15 -ErrorAction SilentlyContinue

$lnk = Join-Path $env:ProgramData "Microsoft\Windows\Start Menu\Programs\PCTune.lnk"
if (Test-Path $lnk) { Remove-Item $lnk -Force }
Remove-Item "HKLM:\Software\Microsoft\Windows\CurrentVersion\Uninstall\PCTune" -Recurse -Force -ErrorAction SilentlyContinue

if (Test-Path $destino) {
    # El script puede estar ejecutándose desde la propia carpeta: se borra todo lo demás y luego la carpeta.
    Get-ChildItem $destino | Where-Object { $_.Name -ne "desinstalar-app.ps1" } | Remove-Item -Recurse -Force
    Start-Process cmd.exe -ArgumentList "/c timeout /t 2 >nul & rmdir /s /q `"$destino`"" -WindowStyle Hidden
}
Write-Host "PCTune desinstalado. El servicio y tus datos se conservan."
