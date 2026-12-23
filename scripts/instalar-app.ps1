#Requires -RunAsAdministrator
<#
.SYNOPSIS
  Instala la aplicación PCTune para todos los usuarios.

.DESCRIPTION
  Copia la app a "%ProgramFiles%\PCTune\App", crea el acceso directo «PCTune» en el menú Inicio (todos los usuarios)
  y la registra en Configuración > Aplicaciones para poder desinstalarla. La app se ejecuta SIN privilegios de
  administrador; solo la instalación los necesita.

  Antes hay que publicarla:
    dotnet publish src/PCTune.App -c Release -r win-x64 --self-contained false -o publish/app

.EXAMPLE
  .\scripts\instalar-app.ps1
#>
param(
    [string]$Origen = (Join-Path $PSScriptRoot "..\publish\app")
)

$ErrorActionPreference = "Stop"
$destino = Join-Path $env:ProgramFiles "PCTune\App"
$exeOrigen = Join-Path $Origen "PCTune.exe"
if (-not (Test-Path $exeOrigen)) {
    throw "No se encuentra $exeOrigen. Publica antes con: dotnet publish src/PCTune.App -c Release -r win-x64 --self-contained false -o publish/app"
}

# Cerrar la app si está abierta para poder actualizar los archivos
$abiertas = @(Get-Process PCTune -ErrorAction SilentlyContinue | Where-Object { $_.Path -like "$destino*" })
$abiertas | Stop-Process -Force
# Esperar a que terminen de cerrarse: si no, sus archivos siguen en uso y no se pueden sustituir.
$abiertas | Wait-Process -Timeout 15 -ErrorAction SilentlyContinue

New-Item -ItemType Directory -Force $destino | Out-Null
Copy-Item (Join-Path $Origen "*") $destino -Recurse -Force
Copy-Item (Join-Path $PSScriptRoot "desinstalar-app.ps1") $destino -Force
$exe = Join-Path $destino "PCTune.exe"

# Acceso directo en el menú Inicio para todos los usuarios (aparece en la búsqueda de Windows)
$menu = Join-Path $env:ProgramData "Microsoft\Windows\Start Menu\Programs"
$lnk = Join-Path $menu "PCTune.lnk"
$shell = New-Object -ComObject WScript.Shell
$s = $shell.CreateShortcut($lnk)
$s.TargetPath = $exe
$s.WorkingDirectory = $destino
$s.Description = "PCTune: escanea, optimiza y protege tu PC"
$s.IconLocation = "$exe,0"
$s.Save()

# Registro en Configuración > Aplicaciones > Aplicaciones instaladas
$version = (Get-Item $exe).VersionInfo.ProductVersion -replace '\+.*$', ''
$key = "HKLM:\Software\Microsoft\Windows\CurrentVersion\Uninstall\PCTune"
New-Item -Path $key -Force | Out-Null
$uninstall = "powershell.exe -NoProfile -ExecutionPolicy Bypass -File `"$destino\desinstalar-app.ps1`""
@{
    DisplayName     = "PCTune"
    DisplayVersion  = $version
    Publisher       = "PCTune"
    InstallLocation = $destino
    DisplayIcon     = "$exe,0"
    UninstallString = $uninstall
    URLInfoAbout    = "https://github.com/Obi-play/PCTune"
}.GetEnumerator() | ForEach-Object { Set-ItemProperty -Path $key -Name $_.Key -Value $_.Value }
Set-ItemProperty -Path $key -Name NoModify -Value 1 -Type DWord
Set-ItemProperty -Path $key -Name NoRepair -Value 1 -Type DWord

Write-Host "PCTune $version instalado en $destino"
Write-Host "Acceso directo: $lnk"
