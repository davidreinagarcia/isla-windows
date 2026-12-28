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

<h3 align="center"><a href="https://github.com/davidreinagarcia/isla-windows/releases/latest/download/Instalar-Isla.exe">⬇ Descargar Isla</a></h3>
<p align="center">Gratis, para Windows 10 y 11 · <a href="https://davidreinagarcia.github.io/isla-windows/">Página con los pasos y dudas</a></p>

## Instalar

1. Abre el archivo que se descarga, **Instalar-Isla**.
2. Windows avisará de que no la conoce, porque no está firmada. Pulsa **Más información** y **Ejecutar de todas formas**.
3. Pulsa **Instalar**.

Si ya la tienes, haz lo mismo: se actualiza encima y conserva todo. No hacen falta permisos de administrador.

**Para quitarla:** abre la isla, pulsa la rueda y ve a **General > Desinstalar**. Te pregunta si quieres borrar también lo guardado. También aparece en la lista de aplicaciones de Windows.

**Para pasársela a alguien:** en los ajustes, **Compartir**.

## Qué hace

Deja el ratón encima para abrirla, haz clic para fijarla, y Esc o un clic fuera para cerrarla.

| Sitio | Qué hay |
| --- | --- |
| **Inicio** | Lo importante de ahora mismo y seis botones rápidos |
| **Sonando** | Spotify, el navegador y cualquier app que publique lo que suena. Progreso, volumen y salida de audio. Con Spotify Premium, también el [volumen de tu Alexa u otro altavoz](https://davidreinagarcia.github.io/isla-windows/spotify.html) |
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

## Haz tu propia versión

**Sin saber programar.** En un PC con Windows, abre [Claude Code](https://claude.com/claude-code) y pega esto, con lo que quieras cambiar al final:

```text
Clona https://github.com/davidreinagarcia/isla-windows, lee su AGENTS.md y ayúdame a hacer mi propia versión. No sé programar, así que hazlo tú, enséñamela abierta y al final créame el instalador. Quiero que
```

Sirve con cualquier otro asistente que pueda editar archivos: [AGENTS.md](AGENTS.md) les explica dónde está cada cosa, cómo se hacen los cambios habituales y cómo comprobarlos.

**A mano.** Descarga el código y haz doble clic en `isla.cmd`. Sale un menú para probar tus cambios, comprobarlos y crear el instalador. Descarga solo lo que le falta. También funciona con una palabra: `.\isla.cmd probar`.

**Sin instalar nada.** Haz un fork, activa las acciones en su pestaña **Actions** y edita desde la web. Cada cambio deja un instalador nuevo ahí mismo.

El nombre, la versión y el enlace del botón Compartir están en [Isla.props](Isla.props).

## Créditos

- [Winisland](https://github.com/6fmh/winisland), de 6fmh: la base de la app. MIT.
- [Veylit](https://github.com/code-savan/veylit): diseño, animaciones y mascotas, traducidos de Swift a C#. MIT.
- El resto, en [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).

Proyecto personal sin relación con Apple, Spotify, Google ni Anthropic. Hecho con ayuda de Claude Code. Licencia [MIT](LICENSE).
