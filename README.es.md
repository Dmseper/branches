# Branches

[English](README.md) · [Русский](README.ru.md) · [Deutsch](README.de.md) · **Español** · [简体中文](README.zh-CN.md)

**Cliente Git de escritorio para trabajar con ramas, historial y cambios.**

Branches reúne el árbol de ramas, el gráfico de commits, la visualización de diferencias y la preparación de commits en una sola interfaz. Admite repositorios individuales y proyectos con varios repositorios, integración con IDE y un terminal integrado.

Windows · macOS · Linux &nbsp; | &nbsp; C# · .NET 10 · Avalonia

[Descargar](https://github.com/Dmseper/branches/releases) · [Instalación](#instalación) · [Funciones](#funciones) · [Desarrollo](#desarrollo)

Todas las capturas muestran la interfaz en inglés y utilizan datos ficticios.

![Branches: árbol de ramas, gráfico del historial y archivos del commit seleccionado en el proyecto de demostración Northstar Shop](docs/screenshots/readme/main.png)

*Historial del proyecto ficticio Northstar Shop: ramas locales y remotas, fusiones, una etiqueta de versión y detalles del commit seleccionado. Todos los nombres, direcciones y datos de las capturas son ficticios; las imágenes se han generado a partir de la interfaz de la aplicación.*

## Funciones

### Ramas y sincronización

- Ramas locales y remotas, etiquetas y HEAD en un mismo árbol. Agrupación por `/`, búsqueda, favoritos y visualización de la rama upstream.
- Creación, cambio, renombrado y eliminación de ramas; creación de una rama local de seguimiento a partir de una remota.
- Fetch, Pull, Push y Update: merge o rebase, guardado automático de los cambios locales mediante autostash, configuración de upstream y cancelación de operaciones de red.
- Fusiones, squash merge, rebase, comparación de ramas y comparación con la copia de trabajo.
- Indicadores de commits por delante y por detrás `↑N ↓M`, de upstream remoto y de ramas en uso en otro worktree.
- Lista rápida de ramas con búsqueda de ramas, acciones y repositorios.

### Historial y visualización de cambios

- Gráfico de commits con etiquetas de ramas, tags y HEAD; filtros por rama, texto, autor, fecha y rutas, y navegación a una revisión.
- Archivos modificados en forma de árbol o lista; selección del padre de un commit de fusión y visualización conjunta de los cambios de varios commits.
- Diferencias en dos columnas o en una vista unificada: resaltado de sintaxis y de palabras modificadas, opciones para mostrar e ignorar espacios en blanco y visualización del archivo completo.
- Historial del archivo, visualización del archivo en la revisión seleccionada y apertura en el IDE en la línea correspondiente. Las ventanas de visualización se pueden reutilizar o abrir por separado.
- Cherry-pick, revert, reset, creación de ramas y etiquetas a partir de un commit, exportación de parches y acceso al commit en GitHub, GitLab, Bitbucket o Azure DevOps.
- Edición del historial: Undo Commit, modificación del mensaje, fixup, squash, drop y rebase interactivo.

![Vista de diferencias de ProductFilter.cs: incorporación de filtros de precio y disponibilidad en dos columnas](docs/screenshots/readme/diff.png)

*Comparación de dos versiones de un archivo: líneas eliminadas y añadidas, números de línea y resaltado de cambios.*

### Commits, stash y conflictos

- Panel Commit con selección de archivos y bloques individuales de diferencias, Amend, mensajes recientes y la acción Commit and Push.
- Deshacer cambios, eliminar archivos sin seguimiento seleccionados con confirmación y añadir entradas a `.gitignore`.
- Stash de todos los cambios o de los seleccionados: Apply, Pop, Drop y creación de una rama a partir de un stash.
- Estante local Shelf para guardar parches y trasladar cambios entre ramas.
- Aviso de merge, rebase, cherry-pick o revert pendiente, con una lista de conflictos y acciones para continuar, omitir o cancelar la operación.
- Editor de fusión de tres vías: «Yours», «Result» y «Theirs», con opciones para aceptar una parte o ambas y editar manualmente el resultado.

![Panel Commit: selección de archivos modificados y mensaje del commit sobre el cálculo de gastos de envío](docs/screenshots/readme/commit.png)

*Preparación de un commit: archivos modificados y nuevos, casillas de selección, mensaje y acciones Commit / Commit and Push.*

### Proyectos y entorno de trabajo

- Varios repositorios en un proyecto: búsqueda en subcarpetas, lectura de `.idea/vcs.xml`, historial conjunto y filtrado por repositorio.
- Operaciones sincronizadas con ramas, Update, Fetch y Push en los repositorios del proyecto, con un informe del resultado de cada repositorio.
- Integración con los IDE de la familia IntelliJ, VS Code, Cursor, Visual Studio, Notepad++ y comandos personalizados. La configuración se puede definir globalmente y para cada repositorio.
- Trabajo con repositorios WSL mediante Git dentro de la distribución; apertura en VS Code mediante WSL Remote.
- Las pestañas nuevas del terminal integrado se abren en la raíz del proyecto seleccionado. La flecha junto a `+` permite elegir un repositorio anidado. La pestaña muestra el shell y la carpeta, por ejemplo `bash-robert`. Para cerrar un panel dividido, selecciónalo y pulsa la `×` junto a los botones de división. También puedes abrir el repositorio en el terminal del sistema o en el gestor de archivos.
- Selecciona código en las diferencias de un commit, las de la copia de trabajo o el panel de archivos y añádelo a las notas. Las listas conservan las rutas de los archivos y los números de línea. Puedes cambiar su nombre, archivarlas, eliminarlas y copiarlas o guardarlas en Markdown.
- Panel Archivos con árbol del proyecto que se carga al expandirlo (carpetas primero y orden por nombre), búsqueda ordenada y opción para mostrar archivos ignorados. Doble clic o Enter abre el archivo y Ctrl/Cmd+F enfoca la búsqueda. El botón de vista previa o el menú contextual permite abrir una ventana independiente. Ctrl/Cmd+C copia el texto seleccionado. Puedes editar la copia de trabajo directamente en el archivo o en la comparación. La comparación se actualiza mientras escribes y los cambios se guardan tras una pausa de 200 ms.
- Tema oscuro, seis colores de acento, densidad compacta y configuración de animaciones.
- Interfaz en ruso, inglés, alemán, español y chino; atajos de teclado personalizables.
- En Windows: funcionamiento en la bandeja del sistema, restauración de la ventana al volver a ejecutar la aplicación e inicio minimizado mediante `Branches.exe --tray`.

Force Checkout, Hard Reset, la eliminación forzada de ramas y force push requieren una confirmación específica. Force push utiliza `--force-with-lease`. Si la restauración de cambios después de autostash provoca un conflicto, se conserva el stash y la aplicación informa del problema.

## Instalación

Los paquetes listos para usar están disponibles en [GitHub Releases](https://github.com/Dmseper/branches/releases). Para descargarlos de un repositorio privado, es necesario tener acceso a él. Los paquetes incluyen el runtime de .NET, por lo que no es necesario instalar .NET por separado para ejecutar la aplicación.

Para los repositorios locales se necesita **Git en `PATH`**. Las rutas WSL del tipo `\\wsl.localhost\Ubuntu\…` requieren WSL y Git dentro de la distribución correspondiente. Configure previamente en Git el acceso a los repositorios remotos: la aplicación no muestra solicitudes interactivas de contraseña.

| Plataforma | Paquete | Ejecución |
| --- | --- | --- |
| Windows x64 | `Branches-win-x64-setup.exe` | Instalador con accesos directos y configuración de inicio automático |
| Windows x64, portable | `Branches-win-x64-portable.zip` | Descomprimir y ejecutar `Branches.exe` |
| Linux x64 | `Branches-linux-x64.tar.gz` | Descomprimir y ejecutar `Branches/Branches.App` |
| Linux x64, AppImage | `Branches-x86_64.AppImage` | Dar permiso de ejecución e iniciar el archivo |
| macOS, Apple Silicon | `Branches-macos-arm64.zip` | Descomprimir `Branches.app` y moverlo a «Aplicaciones» |
| macOS, Intel | `Branches-macos-x64.zip` | Descomprimir `Branches.app` y moverlo a «Aplicaciones» |

**Windows.** Por defecto, la instalación se realiza para el usuario actual, sin permisos de administrador, en `%LOCALAPPDATA%\Programs\Branches`. La instalación para todos los usuarios se elige por separado. Si la opción correspondiente está activada, cerrar la ventana minimiza la aplicación en la bandeja del sistema; para finalizarla, seleccione «Salir» en el menú del icono.

**Linux.** Se necesitan las bibliotecas X11 `libice6` y `libsm6`; en Debian/Ubuntu: `sudo apt install libice6 libsm6`. El script `Branches/install.sh` incluido en el archivo añade la aplicación al menú. Para AppImage, ejecute `chmod +x Branches-x86_64.AppImage`. Para la interfaz en chino, instale fuentes con caracteres chinos, como `fonts-noto-cjk`.

**macOS.** La aplicación no está firmada con un certificado Apple Developer ID. Las instrucciones para el primer inicio y la firma local se encuentran en el [README para macOS](packaging/macos/README-macOS.txt), que también se incluye en el archivo.

## Primeros pasos

1. Añada la carpeta de un repositorio Git o una carpeta principal con varios repositorios.
2. Seleccione una rama en el árbol para filtrar el historial. Seleccione un commit para ver sus archivos y detalles.
3. Abra un archivo modificado para ver sus diferencias o vaya al panel Commit para preparar sus propios cambios.
4. Ejecute Fetch, Update o Push desde la barra de acciones o el menú de la rama.

### Principales atajos de teclado

| Acción | Windows / Linux |
| --- | --- |
| Buscar archivos y carpetas del proyecto | `Ctrl+F` |
| Actualizar el estado | `F5` |
| Update: obtener y aplicar cambios | `Ctrl+T` |
| Abrir el panel Commit | `Ctrl+K` |
| Push de la rama actual | `Ctrl+Shift+K` |
| Lista rápida de ramas | <code>Ctrl+Shift+&#96;</code> |
| Crear una rama | `Ctrl+Shift+N` |
| Mostrar u ocultar el terminal | `Alt+F12` |
| Abrir una pestaña nueva del terminal | `Ctrl+Shift+T` |
| Cerrar el panel de terminal activo | `Ctrl+Shift+W` |
| Cambio siguiente / anterior en la vista de diferencias | `F7` / `Shift+F7` |

En macOS, los comandos con `Ctrl` utilizan `Cmd`. Los atajos se configuran en la sección `KeyBindings` del archivo `settings.json`, que se puede abrir desde la configuración de la aplicación. Una cadena vacía desactiva el comando; los errores y los atajos duplicados se muestran en la configuración.

## Desarrollo

Se requieren Git y el **SDK de .NET 10**. La versión del SDK está fijada en [global.json](global.json).
La compilación nativa en Linux, incluido WSL, también requiere un compilador de C (`cc`) capaz de enlazar estáticamente el supervisor de procesos de Git.

```sh
dotnet restore Branches.sln
dotnet run --project src/Branches.App/Branches.App.csproj
dotnet test Branches.sln
```

Si el SDK está instalado localmente en `.dotnet-sdk`, utilice el ejecutable correspondiente en lugar de `dotnet` (por ejemplo, `.\.dotnet-sdk\dotnet.exe` en Windows).

### Actualización de las capturas del README

Los escenarios de demostración se encuentran en [ReadmeScreenshotTests.cs](tests/Branches.Tests/Screenshots/ReadmeScreenshotTests.cs). Renderizan las ventanas de la aplicación mediante Avalonia Headless, con nombres ficticios, historial y contenido de archivos fijos.

Linux / macOS:

```sh
BRANCHES_SCREENSHOT_DIR="$PWD/docs/screenshots" dotnet test tests/Branches.Tests/Branches.Tests.csproj --filter FullyQualifiedName~ReadmeScreenshotTests
```

PowerShell:

```powershell
$env:BRANCHES_SCREENSHOT_DIR = Join-Path $PWD 'docs/screenshots'
dotnet test tests/Branches.Tests/Branches.Tests.csproj --filter FullyQualifiedName~ReadmeScreenshotTests
Remove-Item Env:BRANCHES_SCREENSHOT_DIR
```

Las capturas se guardan en `docs/screenshots/readme/`. Si no se define `BRANCHES_SCREENSHOT_DIR`, el escenario no crea archivos.

### Compilación de paquetes

El script se ejecuta en PowerShell 7; para crear los archivos comprimidos se necesita Python 3.

```powershell
./scripts/publish.ps1                     # todas las plataformas de destino
./scripts/publish.ps1 -Runtime linux-x64   # una plataforma
```

Los paquetes se guardan en `artifacts/`. Las compilaciones incluyen el runtime y ReadyToRun. El instalador de Windows requiere Inno Setup 6; la ruta de `ISCC.exe` se puede indicar mediante la variable `ISCC`. AppImage se genera por separado con el script `scripts/package-appimage.sh` si está disponible `appimagetool`. En CI, el instalador y AppImage se crean automáticamente, y los paquetes de macOS reciben una firma ad-hoc en el runner de macOS.

### Traducciones de la interfaz

Los diccionarios de la interfaz se encuentran en `src/Branches.App/Localization/Locales/`: `ru`, `en`, `de`, `es`, `zh`. Se utilizan las claves `L.T(...)`, `L.Plural(...)` y `{l:T ...}` en el marcado.

Los textos nuevos deben añadirse a los cinco diccionarios con las mismas claves y marcadores de sustitución. Las formas de plural utilizan los sufijos `_one`, `_few`, `_many`, `_other`. `TranslationTableTests` comprueba que los diccionarios estén completos, que los marcadores coincidan y que no haya texto ruso directamente en el código.

### Documentación

El documento principal es [README.md](README.md), en inglés. [README.ru.md](README.ru.md), [README.de.md](README.de.md), [README.es.md](README.es.md) y [README.zh-CN.md](README.zh-CN.md) son traducciones completas. Actualice los cinco documentos cuando cambien las funciones o las instrucciones de instalación o compilación. Las capturas compartidas de la interfaz en inglés se encuentran en `docs/screenshots/readme`.

### Pruebas de carga

El generador crea un repositorio de prueba independiente. Ejemplo para PowerShell con 100 000 commits y 1 000 ramas:

```powershell
python scripts/make-perf-repo.py "$env:TEMP/branches-perf/repo" 100000 1000
$env:BRANCHES_PERF_REPO = "$env:TEMP/branches-perf/repo"
dotnet test Branches.sln --filter PerformanceTests --logger 'console;verbosity=detailed'
```

Si no se define `BRANCHES_PERF_REPO`, las pruebas de carga no se ejecutan. Para ejecutar las pruebas de Linux desde Windows, utilice `wsl -d Ubuntu -- bash scripts/test-linux.sh`; dentro de WSL se necesita el SDK de .NET 10.

## Publicación de una versión

1. Modifique `Version` en `src/Branches.App/Branches.App.csproj`.
2. Cree un commit y envíe los cambios a `main`.
3. Cree y envíe una etiqueta que coincida con la versión de la aplicación:

```sh
git tag -a v1.0.0 -m "Branches 1.0.0"
git push origin v1.0.0
```

Sustituya `1.0.0` por la versión que va a publicar. [GitHub Actions](.github/workflows/ci.yml) comprueba que la etiqueta y la versión coincidan, ejecuta las pruebas en Windows, Linux y macOS, genera seis paquetes y publica la versión con una descripción de los cambios y `SHA256SUMS.txt`. Si fallan las pruebas o alguna de las compilaciones, la versión no se publica.

Las etiquetas con un sufijo, como `v1.1.0-beta.1`, crean una versión preliminar; el sufijo también debe figurar en `Version`. Los envíos a `main` y las pull requests ejecutan las comprobaciones sin publicar una versión. La ejecución manual está disponible en Actions → CI → Run workflow.

## Configuración y diagnóstico

La configuración se guarda en `Branches/settings.json` y el registro de errores en `Branches/log.txt`, dentro del directorio del sistema `LocalApplicationData`:

En Windows es `%LOCALAPPDATA%\Branches`; en Linux suele ser `~/.local/share/Branches` (o el directorio indicado mediante `XDG_DATA_HOME`). El archivo de configuración se puede abrir desde la ventana de configuración de la aplicación.

Material adicional: [sistema de diseño](docs/design/design-system.md).
