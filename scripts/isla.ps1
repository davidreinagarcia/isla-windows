# Todo lo que hace falta para cambiar la isla, con una palabra. Doble clic en isla.cmd abre el menú.
param([string]$Hacer, [Parameter(ValueFromRemainingArguments = $true)][string[]]$Resto)
$ErrorActionPreference = 'Stop'
$raiz = Split-Path -Parent $PSScriptRoot
$proyecto = Join-Path $raiz 'src/Winisland/Winisland.csproj'
$salida = Join-Path $raiz 'artifacts\probar'
$exe = Join-Path $salida 'Winisland.exe'
# La copia de prueba tiene sus propios datos: nunca toca los de la isla instalada.
$datos = Join-Path $raiz 'artifacts/datos-de-prueba'

function Buscar-Dotnet {
    $local = Join-Path $raiz '.tools/dotnet/dotnet.exe'
    if (Test-Path -LiteralPath $local) { return $local }
    $sistema = Get-Command dotnet -ErrorAction SilentlyContinue
    if ($sistema -and (& $sistema.Source --list-sdks | Where-Object { $_ -like '8.*' })) { return $sistema.Source }
    Write-Host 'Descargando el SDK de .NET 8 de Microsoft en la carpeta .tools. Solo la primera vez.'
    $carpeta = Join-Path $raiz '.tools'; New-Item -ItemType Directory -Force $carpeta | Out-Null
    $guion = Join-Path $carpeta 'dotnet-install.ps1'; $antes = $ProgressPreference; $ProgressPreference = 'SilentlyContinue'
    try {
        Invoke-WebRequest -UseBasicParsing -Uri 'https://dot.net/v1/dotnet-install.ps1' -OutFile $guion
        & $guion -Channel 8.0 -InstallDir (Join-Path $carpeta 'dotnet') -NoPath | Out-Null
    } finally { $ProgressPreference = $antes }
    return $local
}
# Cierra solo la copia de prueba, no la isla instalada.
function Cerrar-Prueba {
    if (Get-Process Winisland -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $exe }) { Start-Process $exe '--quit' -Wait -WindowStyle Hidden; Start-Sleep -Milliseconds 500 }
}
function Compilar {
    $dotnet = Buscar-Dotnet
    Cerrar-Prueba
    $env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'; $env:MSBUILDDISABLENODEREUSE = '1'
    # The program runs with the same .NET that built it, so nothing else has to be installed.
    if ($dotnet -like "$raiz*") { $env:DOTNET_ROOT = Split-Path -Parent $dotnet }
    Write-Host 'Compilando...'
    & $dotnet build $proyecto -c Release -o $salida -p:UseSharedCompilation=false -v q -nologo -clp:NoSummary | Out-Host
    if ($LASTEXITCODE -ne 0) { throw 'No compila. Los errores están justo encima.' }
}
function Probar {
    Compilar
    $env:WINISLAND_DATA_DIR = $datos; New-Item -ItemType Directory -Force $datos | Out-Null
    # Whichever island is open gives way: only one can run at a time.
    Start-Process $exe '--quit' -Wait -WindowStyle Hidden
    $isla = Start-Process $exe '--background', '--island-debug' -PassThru
    Start-Sleep 3
    if ($isla.HasExited) { throw "La isla se ha cerrado al abrirse. Mira $datos\winisland.log" }
    Write-Host "Tu versión está abierta, arriba en el centro, con datos de prueba. Para cerrarla: isla cerrar"
}
function Comprobar {
    Compilar
    $informe = Join-Path $raiz 'artifacts/comprobaciones.txt'; Remove-Item -LiteralPath $informe -ErrorAction SilentlyContinue
    $env:WINISLAND_DATA_DIR = Join-Path $raiz 'artifacts/datos-de-comprobar'
    $prueba = Start-Process $exe '--island-test', "`"$informe`"" -PassThru -Wait
    if (!(Test-Path -LiteralPath $informe)) { throw 'Las comprobaciones no han llegado a terminar.' }
    $lineas = @(Get-Content -LiteralPath $informe -Encoding UTF8); $lineas | Where-Object { $_ -notlike 'ok *' } | Write-Host
    Write-Host "$($lineas.Count) comprobaciones, $($prueba.ExitCode) fallos"
    if ($prueba.ExitCode -ne 0) { throw 'Hay comprobaciones que fallan.' }
}
function Orden([string[]]$Lineas) {
    $tubo = New-Object IO.Pipes.NamedPipeClientStream '.', 'Winisland.IslandDebug', ([IO.Pipes.PipeDirection]::InOut)
    try { $tubo.Connect(4000) } catch { throw 'No hay ninguna copia de prueba abierta. Ábrela con: isla probar' }
    try {
        $lee = New-Object IO.StreamReader $tubo; $escribe = New-Object IO.StreamWriter $tubo; $escribe.AutoFlush = $true
        foreach ($linea in $Lineas) { $escribe.WriteLine($linea); Write-Host "$linea -> $($lee.ReadLine())" }
    } finally { $tubo.Dispose() }
}
function Foto([string]$Destino) {
    if (!$Destino) { $Destino = Join-Path $raiz 'artifacts/foto.png' }
    Add-Type -AssemblyName System.Drawing, System.Windows.Forms
    if (!('IslaPantalla' -as [type])) { Add-Type 'using System.Runtime.InteropServices; public class IslaPantalla { [DllImport("user32.dll")] public static extern bool SetProcessDPIAware(); }' }
    [void][IslaPantalla]::SetProcessDPIAware()
    $pantalla = [Windows.Forms.Screen]::PrimaryScreen.Bounds; $ancho = [Math]::Min(1200, $pantalla.Width); $alto = [Math]::Min(760, $pantalla.Height)
    $imagen = New-Object Drawing.Bitmap $ancho, $alto; $dibujo = [Drawing.Graphics]::FromImage($imagen)
    try { $dibujo.CopyFromScreen($pantalla.X + [int](($pantalla.Width - $ancho) / 2), $pantalla.Y, 0, 0, $imagen.Size); $imagen.Save($Destino) } finally { $dibujo.Dispose(); $imagen.Dispose() }
    Write-Host "Foto: $Destino"
}
function Instalador([switch]$SinPreguntar) {
    $inno = @((Join-Path ${env:ProgramFiles(x86)} 'Inno Setup 6/ISCC.exe'), (Join-Path $env:LOCALAPPDATA 'Programs/Inno Setup 6/ISCC.exe')) | Where-Object { Test-Path -LiteralPath $_ }
    if (!$inno) {
        if (!$SinPreguntar -and (Read-Host 'Para crear el instalador hace falta Inno Setup 6, gratuito. ¿Lo instalo? (s/n)') -notlike 's*') { return }
        winget install --id JRSoftware.InnoSetup --exact --scope user --silent --accept-source-agreements --accept-package-agreements | Out-Host
        if ($LASTEXITCODE -ne 0) { throw 'No se ha podido instalar Inno Setup. Bájalo de https://jrsoftware.org/isdl.php y repite.' }
    }
    & (Join-Path $PSScriptRoot 'Build-Installer.ps1') -PrivateBuild | Out-Host
    Write-Host "Listo: $(Join-Path $raiz 'dist\installer\Instalar-Isla.exe')"
}
function Hacer([string]$Que) {
    switch ($Que) {
        'probar' { Probar }
        'comprobar' { Comprobar }
        'orden' { Orden (($Resto -join ' ') -split '\s*;\s*') }
        'foto' { Foto ($Resto -join ' ') }
        'cerrar' { Cerrar-Prueba }
        'instalador' { Instalador -SinPreguntar:($Resto -contains '-si') }
        default { throw "No conozco «$Que». Usa: isla probar | comprobar | orden | foto | cerrar | instalador" }
    }
}

if ($Hacer) {
    try { Hacer $Hacer; exit 0 } catch { Write-Host $_.Exception.Message -ForegroundColor Red; exit 1 }
}
while ($true) {
    Write-Host "`n  Isla`n`n  1  Probar mis cambios`n  2  Comprobar que todo sigue bien`n  3  Crear el instalador`n  4  Cerrar la copia de prueba`n  5  Salir`n"
    $elegido = @{ '1' = 'probar'; '2' = 'comprobar'; '3' = 'instalador'; '4' = 'cerrar' }[(Read-Host '  Número').Trim()]
    if (!$elegido) { exit 0 }
    try { Hacer $elegido } catch { Write-Host $_.Exception.Message -ForegroundColor Red }
}
