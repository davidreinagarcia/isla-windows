# Isla para Windows: guía para quien vaya a cambiarla

Una isla dinámica para Windows 10 y 11 en C# y WPF (.NET 8), sin Electron ni WebView. La base es Winisland y el diseño, Veylit; las dos son MIT.

Quien te pide un cambio puede no saber programar. Hazlo entero: cambia el código, comprueba, ábrelo para que lo vea y explícaselo sin tecnicismos. No le pidas que ejecute comandos que puedes ejecutar tú.

## Comandos

Desde la raíz del repo, en Windows. El SDK de .NET 8 se descarga solo en `.tools/` la primera vez.

| Comando | Qué hace |
| --- | --- |
| `.\isla.cmd comprobar` | Compila y pasa los tests. Tarda alrededor de un minuto |
| `.\isla.cmd probar` | Compila y abre tu versión con datos de prueba. Cierra la isla que esté abierta, así que avisa antes |
| `.\isla.cmd orden "expand; tab Weather"` | Maneja la copia de prueba sin tocar el ratón |
| `.\isla.cmd foto` | Guarda en `artifacts/foto.png` la parte de arriba de la pantalla. Mírala |
| `.\isla.cmd cerrar` | Cierra la copia de prueba |
| `.\isla.cmd instalador` | Crea `dist/installer/Instalar-Isla.exe`. Pregunta antes de instalar Inno Setup; con `-si`, no |

Sin Windows (por ejemplo, en la nube) no se puede compilar ni abrir. Sube los cambios y mira la acción «Instalador» en GitHub: compila, comprueba, hace dos fotos y deja el instalador en sus artefactos.

Órdenes útiles: `expand`, `collapse`, `tab Home|Media|Today|Weather|Focus|Clips|Shelf|Undo|Notices|Claude|Tools|Devices|Desktops`, `style Floating|Glass|Notch`, `settings look|behavior|clips|shelf|spotify|notices|tools|claude|today|signals|privacy|recent|pets|keys|general|share`, `welcome`. Las demás están en `IslandDebug.cs`.

## Dónde está cada cosa

Lo que se ve y se usa está en `src/Winisland/Island/`:

| Archivo | Qué contiene |
| --- | --- |
| `Design.cs` | Muelles (`Motion`), colores (`Ink`), tipografía, iconos (`Glyphs`) y espacios (`Gaps`) |
| `IslandModel.cs` | Los tamaños y estados, sin dibujo. Aquí está el `enum IslandTab` |
| `IslandWindow.cs`, `IslandSurface.cs` | La ventana, el ratón, las animaciones y el fondo |
| `Spaces.cs` | Los iconos de arriba y sus pestañas (`Place.All`), y sus nombres |
| `IslandViews.cs`, `NowPlaying.cs` | La isla cerrada y la música |
| `IslandControls.cs`, `SettingsKit.cs` | Botones, interruptores, deslizadores y filas de ajustes. Usa estos |
| `IslandFeatures*.cs` | Une cada función con la isla, los atajos y los ajustes |
| `IslandSettingsWindow.cs` | La ventana de ajustes, con las páginas General, Atajos y Compartir |
| `Welcome.cs` | La bienvenida de la primera vez |
| `SpotifyRemote.cs` | El volumen de los altavoces de Spotify. Cada persona pone su propio Client ID; no metas ninguno en el código |
| `Weather.cs`, `FocusCard.cs`, `ClipViews.cs`... | Una función por archivo: datos, tarjeta y su parte de `IslandFeatures` |
| `IslandVerification.cs` | Los tests |

En `src/Winisland/Services/` están los ajustes guardados (`SettingsStore.cs`), la instalación y el enlace de compartir (`Installation.cs`), el arranque con Windows y la música.

**No toques** `NotchWindow.*`, `SettingsWindow.*`, `Controls/` ni los `*Verification.cs` de `src/Winisland/`: son la interfaz original de Winisland, que ya no se abre. `docs/winisland/` describe esa versión, no esta.

## Cambios habituales

**Nombre, versión y enlace de compartir:** `Isla.props`. En una versión propia cambia `RepositoryUrl` y `ShareUrl`, o su botón Compartir seguirá mandando a la gente a la original. Si no publicas la página de `docs/index.html`, pon en `ShareUrl` el enlace a tus Releases, acabado en `/releases/latest`. Para que se instale aparte y no encima, cambia también `AppId` y `DefaultDirName` en `installer/Winisland.iss`. Aun así compartirá la carpeta de datos y no podrán estar las dos abiertas.

**Ciudades del tiempo:** `WeatherFeed.Cities`, en `Weather.cs`. Valor inicial: `WeatherCity`, en `SettingsStore.cs`.

**Colores y velocidad de las animaciones:** `Design.cs`.

**Un ajuste nuevo:** añade la propiedad con su valor inicial a `IslandSettings`, en `SettingsStore.cs`. Si es texto, dale también un valor en `Normalize`. Luego pon su fila en la página que toque con `SettingsKit.Toggle`, `Choice` o `Slider`, y guarda con `Save(s => s with { ... })`.

**Un atajo nuevo:** como un ajuste (`HotkeyLoQueSea`), más `_hotkeys.Add(s => s.HotkeyLoQueSea, Accion)` y su línea en `Keys()`, en `IslandSettingsWindow.cs`. Nada de Ctrl+Alt: en el teclado español es AltGr.

**Una pestaña nueva:** toma `Weather.cs` como modelo.
1. Añade el nombre a `IslandTab`, en `IslandModel.cs`.
2. Colócala en un sitio de `Place.All` y dale nombre en `Place.NameOf`, en `Spaces.cs`. Un test falla si se te olvida.
3. Crea su archivo con una tarjeta que cumpla `IIslandCard` y un `partial class IslandFeatures` con `StartLoQueSea()`, que llama a `_island.AddCard(IslandTab.LoQueSea, tarjeta)`.
4. Llama a `StartLoQueSea()` en el constructor de `IslandFeatures` y libera lo que abras en `Dispose()`.
5. Añádela a la lista de `Behavior()`, en `IslandSettingsWindow.cs`, para poder ocultarla.

**Un aviso que asoma un momento:** `_island.Announce(new Notice(...))`. **Algo fijo en la isla cerrada:** `_island.SetActivity("id", new Activity(...))`, y `null` para quitarlo.

**La ventana del instalador:** `installer/Winisland.iss`. Sus dibujos, en `installer/arte/`, son capturas de `portada.html` a 560 × 400 y a escala 1, 1,25, 1,5 y 2.

## Reglas de la casa

- **Que gaste casi nada.** En reposo usa menos del 0,1 % de CPU. Usa eventos de Windows en vez de preguntar cada poco, y para los temporizadores de una tarjeta cuando `SetVisible(false)`.
- **Movimiento con muelles** (`SpringValue` y `Motion.*`), nunca con `Storyboard`: así se pueden interrumpir a medias. Ya respetan la opción de Windows de reducir animaciones.
- **Nada de esperas en el hilo de la interfaz.** Red y disco, con `async` o `Task.Run`, y vuelve con `Dispatcher`.
- **Privacidad.** Lo personal se guarda en local y cifrado con DPAPI, como en `ClipStore.cs`. Respeta lo que Windows y los gestores de contraseñas marcan como privado. Ninguna clave en el código.
- **No dejes rastro.** Si algo escribe fuera de la carpeta de datos (registro, configuración de otra app), deshazlo en `Installation.CleanUp`.
- **La interfaz, en español**, de tú, con frases cortas y sin guiones largos. El código y sus comentarios, en inglés.
- **Un test por cada lógica nueva**, en `IslandVerification.cs`.
- **Licencias.** Solo código MIT, BSD o Apache, apuntado en `THIRD-PARTY-NOTICES.md`. No quites los avisos de Winisland ni de Veylit.

## Tropiezos conocidos

- WPF y Windows Forms comparten nombres (`Color`, `Brush`, `Button`...). Si no compila por ambiguo, copia los `using` de un archivo vecino.
- Los iconos son caracteres de Segoe Fluent Icons. Escríbelos como `"\uE753"`: el carácter suelto no se ve en el editor y se pierde con facilidad.
- Solo puede haber una isla abierta. Una segunda copia le pide a la primera que enseñe los ajustes y se cierra.
- Si algo falla en silencio, mira `winisland.log`: en `artifacts/datos-de-prueba/` si es la copia de prueba, o en `%LOCALAPPDATA%\Winisland\` si es la instalada.
- `scripts/Build.ps1 -Verify` pasa las pruebas de la interfaz original y se para en un fallo que ya tenía. Usa `isla comprobar`.
- El programa se llama `Winisland.exe` por dentro, también en el arranque y la carpeta de datos. No lo cambies sin pensar en quien ya la tiene instalada.

## Publicar

Hazlo solo si te lo piden. Sube `Version` en `Isla.props`, cuenta lo nuevo en `docs/novedades.md`, y sube el cambio con una etiqueta `v` más la versión. GitHub compila y publica el instalador, y el enlace de descarga sigue siendo el mismo.
