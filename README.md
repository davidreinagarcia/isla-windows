# Isla para Windows

Una Dynamic Island para el portátil: música, portapapeles, archivos, agenda, avisos y unas cuantas herramientas en una pastilla arriba de la pantalla. C# y WPF nativos, sin Electron.

*A Dynamic Island for Windows 11, built on [Winisland](https://github.com/6fmh/winisland) with the look and motion of [Veylit](https://github.com/code-savan/veylit). The interface is in Spanish.*

<p align="center">
  <img src="docs/images/isla-agenda.png" width="48%" alt="Agenda con la próxima reunión y botón para unirse">
  <img src="docs/images/isla-tiempo.png" width="48%" alt="El tiempo ahora y en las próximas ocho horas">
</p>
<p align="center">
  <img src="docs/images/isla-avisos.png" width="48%" alt="Avisos agrupados por conversación">
  <img src="docs/images/isla-herramientas.png" width="48%" alt="Grabar la pantalla, copiar texto y silenciar el micro">
</p>

## Instalar

1. Descarga el instalador de la [última versión](https://github.com/davidreinagarcia/isla-windows/releases/latest).
2. Windows avisará de que no conoce al autor, porque el instalador no está firmado. Pulsa **Más información** y **Ejecutar de todas formas**.

Hace falta Windows 11 o 10 (2004 o posterior) de 64 bits. Está probada en un solo equipo con Windows 11, así que puede haber sorpresas.

## Qué hace

Deja el ratón encima para abrirla, haz clic para fijarla, y Esc o un clic fuera para cerrarla.

| Sitio | Qué hay |
| --- | --- |
| **Inicio** | Lo importante de ahora mismo y seis botones rápidos |
| **Sonando** | Spotify, el navegador y cualquier app que publique lo que suena. Progreso, volumen y salida de audio |
| **Día** | Agenda con Google Calendar (iCal), tiempo y sesiones de enfoque |
| **Guardado** | Historial del portapapeles con búsqueda, bandeja de archivos, capturas que se arrastran y desaparecen, y deshacer |
| **Avisos** | Las notificaciones de Windows, agrupadas para que nadie te llene la pantalla |
| **Claude** | Uso y estado de Claude Code, permisos y encargos. Solo si lo conectas |
| **Herramientas** | Grabar la pantalla, copiar texto de una imagen, silenciar el micro, batería Bluetooth y escritorios |

Además: nota flotante, ventanas siempre visibles, modo privado, punto de color cuando algo usa el micro o la cámara, tres estilos y mascotas.

## Atajos

Todos se cambian en Ajustes.

| Atajo | Acción |
| --- | --- |
| `Win+Alt+I` | Abrir la isla |
| `Win+Alt+V` | Portapapeles |
| `Win+Alt+C` | Copiar varias cosas y pegarlas en orden |
| `Win+Alt+X` | Copiar texto de la pantalla |
| `Win+Alt+O` | Grabar, y parar de grabar |
| `Win+Alt+S` | Silenciar el micro |
| `Win+Alt+A` | Dejar una ventana siempre visible. Se mueve con el asa verde |
| `Win+Alt+N` | Nota flotante |
| `Win+Alt+P` | Modo privado |
| `Win+Alt+Z` | Deshacer un cierre o un movimiento de archivos |

## Privacidad

- El portapapeles, las notas y las direcciones de calendario se guardan solo en tu equipo, cifrados con tu cuenta de Windows (DPAPI).
- No se guarda lo que los gestores de contraseñas marcan como privado, y puedes excluir apps.
- El tiempo se pide a Open-Meteo solo con la ciudad elegida. Las ciudades están en `WeatherFeed.Cities`, en [Weather.cs](src/Winisland/Island/Weather.cs).
- No hay telemetría ni actualizaciones automáticas.

## Compilar

Con el [SDK de .NET 8](https://dotnet.microsoft.com/download/dotnet/8.0) e [Inno Setup 6](https://jrsoftware.org/isdl.php) para el instalador:

```powershell
.\scripts\Build.ps1 -PrivateBuild -SelfContained
.\scripts\Build-Installer.ps1 -PrivateBuild
```

`-PrivateBuild` evita que el actualizador de Winisland sustituya esta versión por la original.

## Créditos

- [Winisland](https://github.com/6fmh/winisland), de 6fmh: la base de la app. MIT.
- [Veylit](https://github.com/code-savan/veylit): diseño, animaciones y mascotas, traducidos de Swift a C#. MIT.
- El resto, en [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).

Proyecto personal sin relación con Apple, Spotify, Google ni Anthropic. Hecho con ayuda de Claude Code. Licencia [MIT](LICENSE).
