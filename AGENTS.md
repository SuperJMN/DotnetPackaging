# Guía de estilo y operaciones generales

Guía operativa y de estilo para trabajar con este repositorio usando agentes.

Precedencia de reglas
- Las reglas se aplican en orden de precedencia creciente: las que aparecen más tarde prevalecen sobre las anteriores.
- Las reglas de proyecto (asociadas a rutas concretas) tienen prioridad sobre reglas personales.
- Entre reglas de proyecto, las de subdirectorios prevalecen sobre las del directorio padre.

## Comunicación y formato
- Conversaciones y asistencia: en español.
- Código, mensajes de commit, comentarios de código y resúmenes de PR: en inglés.
- PR: usar texto sin escapar en asunto y cuerpo.

## Terminal y ejecución
- No cerrar la terminal ni ejecutar comandos que finalicen la sesión.
- Evitar comandos interactivos salvo que sea estrictamente necesario.
- Extremar cuidado con comillas simples y dobles en los comandos.

## Despliegue y CI

- Se realiza mediante DotnetDeployer.Fleet con deployer.yaml: cada merge a master es una release.
- No hay CI en las PR (ni Azure Pipelines ni GitHub Actions): antes de fusionar, compilar y pasar los tests de la solución raíz en Release en local.

## Lineamientos de diseño y estilo (C# / Reactive)

- Preferir programación funcional y reactiva cuando no complique en exceso.
- Validación: preferir ReactiveUI.Validations.
- Result handling: usar CSharpFunctionalExtensions cuando sea posible.
  - Preferir métodos idiomáticos (`Bind`, `Map`, `Tap`, `Ensure`, `Try`, `MapTry`, `Compensate`) frente a comprobaciones de estado (`IsFailure`, `IsSuccess`).
  - Evitar `Match` salvo que aporte mayor claridad.
- Convenciones:
  - No usar sufijo “Async” en métodos que devuelven Task.
  - No usar guiones bajos para campos privados.
  - Evitar eventos (salvo indicación explícita).
  - Favorecer inmutabilidad; mutar solo lo estrictamente necesario.
  - Evitar poner lógica en Observable.Subscribe; preferir encadenar operadores y proyecciones.

# Errores y notificaciones

- Para flujos de Result<T> usar el operador Successes.
- Para fallos, HandleErrorsWith() empleando INotificationService para notificar al usuario.

# Toolkit Zafiro

Es mi propio toolkit. Disponible en https://github.com/SuperJMN/Zafiro. Muchos de los métodos que no conozcas pueden formar parte de este toolkit. Tenlo en consideración.

# Manejo de bytes (sin Streams imperativos)

- Usar Zafiro.DivineBytes para flujos de bytes evitables con Stream.
- ByteSource es la abstracción observable y componible equivalente a un stream de lectura.

# Refactorización guiada por responsabilidades

1. Leer el código y describir primero sus responsabilidades.
2. Enumerar cada responsabilidad como una frase nominal clara.
3. Para cada responsabilidad, crear una clase o método con nombre específico y semántico.
4. Extraer campos y dependencias según cada responsabilidad.
5. Evitar variables compartidas entre responsabilidades; si aparecen, replantear los límites.
6. No introducir patrones arbitrarios; mantener la interfaz pública estable.
7. No eliminar logs ni validaciones existentes.


# General guidelines about this repo

This file guides Warp (and future contributors) on how CI/CD and packaging work in this repository.

Scope: whole repository (DotnetPackaging).

CI/CD (DotnetDeployer.Fleet)
- There is no Azure Pipelines or GitHub Actions configuration in this repository.
- Releases are done by DotnetDeployer.Fleet, which watches master and, on every new commit:
  - Builds the root solution: dotnet build DotnetPackaging.sln -c Release --nologo
  - Runs the tests as the release gate: dotnet test DotnetPackaging.sln -c Release --nologo --no-build
  - Runs DotnetDeployer with deployer.yaml, which packs and pushes the NuGet packages.
- Pull requests (including those from forks) are not built: Fleet only tracks master and reports no commit statuses to GitHub. Run the build and test commands above locally before merging.
- Every merge to master is a release, so do not merge half-done work.
- Packable projects: every project with IsPackable/PackAsTool set. The CLI tool lives in src/DotnetPackaging.Tool (PackAsTool=true).
- The Windows EXE installer stub is not built here: it lives in its own standalone repository and is published to GitHub Releases from there.

Versioning (GitVersion)
- GitVersion.yml (GitHubFlow, ConfiguredNextVersion + Mainline) drives the version; packages use MajorMinorPatch.
- Fleet clones with full history so GitVersion can compute the version from tags.

Secrets
- deployer.yaml reads NUGET_API_KEY from the environment; the value is stored as a secret in Fleet.
- Do not hardcode secrets. Locally, export environment variables and pass them to the CLI tools.

Local replication
- Pack locally:
  - dotnet restore
  - dotnet build -c Release -p:ContinuousIntegrationBuild=true -p:Version=1.2.3 --no-restore
  - dotnet pack -c Release --no-build -p:IncludeSymbols=false -p:SymbolPackageFormat=snupkg -p:Version=1.2.3 -o ./artifacts/nuget
- Push to NuGet:
  - For each .nupkg (non-symbol): dotnet nuget push ./artifacts/nuget/<pkg>.nupkg --api-key "$env:NUGET_API_KEY" --source https://api.nuget.org/v3/index.json --skip-duplicate

Notes
- Because the CLI is a dotnet tool (PackAsTool=true) and is included in the solution, Fleet packs and publishes it to NuGet alongside the libraries.

Packaging formats: status and details
- AppImage (Linux)
  - Status: supported and used. Library: src/DotnetPackaging.AppImage (net10.0).
  - How it works: builds an AppDir from a published app directory, generates AppRun, .desktop and AppStream files, discovers icons, then creates a SquashFS and concatenates the official AppImage runtime.
  - Runtime retrieval: downloads AppImageKit runtime per architecture (x86_64/armhf/aarch64) via RuntimeFactory. No external tools required (no linuxdeploy, no appimagetool).
  - Update information: AppImageOptions.UpdateInformation (CLI --update-information on from-directory, from-project and from-appdir) is written into the runtime's .upd_info ELF section before the SquashFS is appended, and a zsyncmake 0.6.2 compatible <output>.zsync is generated in managed code from the AppImage written to disk (AppImageOutput, ZsyncFile). Without it, no .zsync is written.
  - Icon strategy: automatic discovery under the provided directory; if none, falls back to common names (icon.svg, icon-512.png, icon-256.png, icon.png). The resolved icon is written at the AppDir root as <icon-name>.png/.svg (the name in the .desktop Icon= key), under usr/share/icons/hicolor and, when a PNG is available, as .DirIcon; a warning is logged when no icon can be found.
  - Debugging: set DOTNETPACKAGING_VERBOSE=1 (or pass --verbose) for detailed logs; DOTNETPACKAGING_DEBUG=1 is also accepted.
- Debian .deb (Linux)
  - Status: supported and used. Library: src/DotnetPackaging.Deb.
  - How it works: lays out files under /opt/<package>, generates .desktop under /usr/local/share/applications and a wrapper under /usr/local/bin/<package>.
  - Packaging: fully managed (no external dpkg-deb required). Icons are optionally embedded under hicolor/<size>/apps/<package>.png.
- RPM .rpm (Linux)
  - Status: supported and used. Library: src/DotnetPackaging.Rpm; exposed via CLI.
  - How it works: stages files under /opt/<package>, writes a .desktop in /usr/share/applications and a wrapper in /usr/bin/<package>.
  - Packaging: fully managed (no external rpmbuild tooling required).
  - Portability: no auto-generated dependency/provides are emitted, keeping self-contained .NET apps installable across RPM-based distros.
  - Ownership: the package only owns directories under /opt/<package>; system directories (/usr, /usr/bin, etc.) are not owned to avoid conflicts with filesystem packages.
- Arch .pkg.tar.zst (Arch Linux / Omarchy)
  - Status: experimental. Library: src/DotnetPackaging.Arch; exposed as `arch`.
  - Layout: `.PKGINFO`, self-contained app under /opt/<package>, launcher under /usr/bin, desktop metadata and icons.
  - Compression: fully managed GNU tar + Zstandard via SharpCompress; installable with `pacman -U`.
- MSIX (Windows)
  - Status: experimental/preview. Library: src/DotnetPackaging.Msix with tests in test/DotnetPackaging.Msix.Tests.
  - CLI: exposed via msix from-directory (alias: pack) and msix from-project (publishes then packs). Generates AppxManifest.xml and visual assets automatically when missing, and signs packages in pure .NET (self-signed by default, --pfx for custom cert, --for-store for Store validation).
- DMG .dmg (macOS)
  - Status: experimental cross-platform builder. Library: src/DotnetPackaging.Dmg.
  - How it works: emits a native HFS+ payload wrapped in UDIF (DMG) format, with optional .app scaffolding if none exists. Root-level adornments like .background, .DS_Store, and .VolumeIcon.icns are preserved at the image root when present.
  - Notes: intended for simple drag-and-drop installs. Embedded default layout files fill only missing pieces when enabled; signing, notarization, and advanced Finder layouts are out of scope for now.
- Windows EXE (.exe) — preview
  - Status: preview. Dotnet-only SFX builder. Library: src/DotnetPackaging.Exe. (The Avalonia Windows installer bootstrap stub lives in its own standalone repository and is downloaded from GitHub Releases by default.)
  - How it works: produces a self-extracting installer by concatenating [stub.exe][payload.zip][Int64 length]["DPACKEXE1"]. The payload contains metadata.json and Content/ (publish output). Supports pure-.NET Authenticode signing (--pfx, --pfx-password, --timestamp-url).
  - CLI: exe from-directory and exe from-project. Si omites --stub, el packer descargará automáticamente el stub que corresponda desde GitHub Releases; puedes pasar --stub para forzar uno concreto.
  - Cross-platform build: el empaquetado (concatenación) y la firma Authenticode funcionan desde cualquier SO. El stub se descarga por RID (win-x64/win-arm64).
  - Defaults: self-contained=true al generar desde proyecto; en hosts no Windows, especifica --arch (x64/arm64) para elegir el stub/target correcto.

CLI tool (dotnet tool)
- Project: src/DotnetPackaging.Tool (PackAsTool=true, ToolCommandName=dotnetpackager).
- Commands available (canonical subcommands: from-project and from-directory; legacy `<format> --directory` is deprecated):
  - appimage: from-directory, from-project, appdir, from-appdir (all but appdir accept --update-information and then also write <output>.zsync).
  - deb: from-directory, from-project (supports --service systemd options).
  - rpm: from-directory, from-project (supports --service systemd options).
  - arch: from-directory, from-project (supports --service systemd options).
  - msix (experimental): from-directory (alias: pack), from-project.
  - dmg (experimental): from-directory, from-project, verify.
  - exe (preview): from-directory, from-project (downloads stub automatically unless --stub is provided; supports --pfx Authenticode signing).
- Examples:
  - AppImage (dir):     dotnetpackager appimage from-directory --directory /path/to/publish --output /path/out/MyApp.AppImage --application-name "MyApp"
  - AppImage (project): dotnetpackager appimage from-project --project /path/to/MyApp.csproj --arch x64 --output /path/out/MyApp.AppImage --application-name "MyApp"
  - Deb (dir):          dotnetpackager deb from-directory --directory /path/to/publish --output /path/out/myapp_1.0.0_amd64.deb --application-name "MyApp"
  - Deb (project):      dotnetpackager deb from-project --project /path/to/MyApp.csproj --arch x64 --output /path/out/myapp_1.0.0_amd64.deb --application-name "MyApp"
  - RPM (dir):          dotnetpackager rpm from-directory --directory /path/to/publish --output /path/out/myapp-1.0.0-1.x86_64.rpm --application-name "MyApp"
  - RPM (project):      dotnetpackager rpm from-project --project /path/to/MyApp.csproj --arch x64 --output /path/out/myapp-1.0.0-1.x86_64.rpm --application-name "MyApp"
  - Arch (dir):         dotnetpackager arch from-directory --directory /path/to/publish --output /path/out/myapp-1.0.0-1-x86_64.pkg.tar.zst --application-name "MyApp"
  - Arch (project):     dotnetpackager arch from-project --project /path/to/MyApp.csproj --arch x64 --output /path/out/myapp-1.0.0-1-x86_64.pkg.tar.zst --application-name "MyApp"
  - MSIX (dir):         dotnetpackager msix from-directory --directory /path/to/publish --output /path/out/MyApp.msix
  - MSIX (project):     dotnetpackager msix from-project --project /path/to/MyApp.csproj --arch x64 --output /path/out/MyApp.msix --version 1.0.0.0
  - DMG (dir):          dotnetpackager dmg from-directory --directory /path/to/publish --output /path/out/MyApp.dmg --application-name "MyApp"
  - DMG (project):      dotnetpackager dmg from-project --project /path/to/MyApp.csproj --arch arm64 --output /path/out/MyApp.dmg --application-name "MyApp"
  - EXE (dir):          dotnetpackager exe from-directory --directory /path/to/win-x64/publish --output /path/out/Setup.exe --arch x64 --application-name "MyApp" --appId com.example.myapp --version 1.0.0 --vendor "Vendor"
  - EXE (project):      dotnetpackager exe from-project --project /path/to/MyApp.csproj --arch x64 --output /path/out/Setup.exe --application-name "MyApp" --appId com.example.myapp --version 1.0.0 --vendor "Vendor"

Tests
- test/DotnetPackaging.AppImage.Tests: AppImage and SquashFS tests.
- test/DotnetPackaging.Deb.Tests: DEB metadata and tar/ar layout tests.
- test/DotnetPackaging.Rpm.Tests: managed RPM writer and layout tests.
- test/DotnetPackaging.Arch.Tests: Arch archive metadata and layout tests.
- test/DotnetPackaging.Dmg.Tests & test/DotnetPackaging.Hfs.Tests: DMG/UDIF and HFS+ tests.
- test/DotnetPackaging.Msix.Tests: MSIX packaging and signing tests.
- test/DotnetPackaging.Exe.Tests: EXE metadata, concatenation, and Authenticode signing tests.
- test/DotnetPackaging.E2E.Tests: end-to-end packaging tests.

Developer workflow tips
- AppStream screenshots (AppImage, RPM, Arch)
  - `from-project` reads `AppStreamScreenshots` as semicolon-separated URLs. Repeat `--screenshot <url>` (alias `--screenshot-urls`) or use `FromDirectoryOptions.WithScreenshotUrls` to replace the list. The first is the default. Publish the images at absolute HTTPS URLs before packaging so `appstreamcli validate` can reach them.
- Publish input
  - AppImage/Deb/RPM/MSIX/DMG/EXE consume a folder produced by dotnet publish. from-project subcommands invoke DotnetPublisher + ProjectPackagingContext and reuse the same pipelines.
  - For AppImage, ensure an ELF executable is present (self-contained single-file publish is acceptable). If not specified, the first eligible ELF is chosen.
- RID/self-contained
  - from-project defaults:
    - All formats publish self-contained=true and Configuration=Release by default.
    - rpm/deb/appimage: auto-detect CPU architecture on Linux; pass --arch (x64/arm64) when cross-publishing.
    - msix/exe: pass --arch (x64/arm64) when cross-publishing on non-Windows hosts.
    - dmg: requires --arch (x64 or arm64) on non-macOS hosts; --single-file defaults to true.
- RPM prerequisites
  - No external tooling required.
  - The RPM builder emits no auto-deps/provides, keeping self-contained .NET apps portable across distros.
  - The package does not own system directories; only /opt/<package> and files explicitly installed (wrapper under /usr/bin and .desktop in /usr/share/applications).
- Icon handling
  - The CLI and libraries attempt to discover icons automatically. You can override via --icon or supply common names in the root (icon.svg, icon-512.png, icon-256.png, icon.png; plus .icns for DMG).
- Debug
  - Pass --verbose / -v or set DOTNETPACKAGING_VERBOSE=1 (DOTNETPACKAGING_DEBUG=1 also supported).

Repository map (relevant)
- src/DotnetPackaging: core options, ProjectPackagingContext, DotnetPublisher, icon discovery, Authenticode signing.
- src/DotnetPackaging.AppImage: AppImage packager + runtime/squashfs internals.
- src/DotnetPackaging.Deb: Debian packager + tar/ar internals.
- src/DotnetPackaging.Rpm: RPM packaging (layout builder and managed RPM writer).
- src/DotnetPackaging.Arch: Arch package metadata, layout and managed zstd archive writer.
- src/DotnetPackaging.Dmg, src/DotnetPackaging.Dmg.Hfs, src/DotnetPackaging.Dmg.Udif, src/DotnetPackaging.Dmg.MachO: macOS DMG/HFS+/UDIF builders.
- src/DotnetPackaging.Msix: MSIX packaging (manifest, assets, builder, signing).
- src/DotnetPackaging.Exe: Windows SFX packer (concatenation, metadata, Authenticode signing).
- src/DotnetPackaging.Tool: CLI (dotnet tool, command name `dotnetpackager`) with commands appimage, deb, rpm, dmg, msix, exe.
- docs/* & llms.txt: user documentation (CLI reference, C# library guide, CI/CD guide, Windows code signing) and LLM quick reference.
- test/*: unit, integration, and E2E test suites for all formats.

Resumen de cambios recientes
- RPM ahora se genera de forma totalmente administrada (lead/header/payload cpio+gzip), sin rpmbuild.
- Se agregaron tests de RPM y se habilito el E2E de RPM en el proyecto de pruebas existente.
- Se ajusto la documentacion para reflejar la eliminacion de tooling externo para RPM.

Backlog / Future work
- Add CLI E2E tests (including rpm/exe).
- Optional: enrich icon detection strategies and metadata mapping (e.g., auto-appId from name + reverse DNS).

<!-- batch-flow:begin -->
## Working in this repository

The live user request or issue defines the task. Current source and
executable tests describe implemented behaviour.

Before choosing or starting an issue, follow `docs/workflow/Claiming.md`
"Choosing and claiming work": other sessions share this machine, and
`tools/agent/issue.py` claims, publishes and cleans up an issue's work. Put
scratch files in a fresh directory of your own (`mktemp -d -p <session temp
dir>`, inside `$TMP` once claimed). In a worktree, run `git` as a plain
command with literal paths and write scripts or message bodies as files
rather than inline shell text.

Report to the user briefly, in the user's language and plain words; commits,
pull requests, issues and their comments are in English. Credit no AI agent
in anything published. `docs/AgentWorkflow.md` is the index of the workflow:
it holds what every session needs and names the document under
`docs/workflow/` to read when an activity applies. Change the rules of those
documents, of the agents in `.claude/agents/` and of the skills in
`.claude/skills/` in a change of their own, not inside a feature change.
Keep the rules few and short: a change of rules adds one only for a failure
that neither review nor a tool catches, and removes what it replaces.
<!-- batch-flow:end -->
