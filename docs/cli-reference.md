# CLI Reference (`dotnetpackager`)

`DotnetPackaging.Tool` installs the `dotnetpackager` command-line tool for creating Linux, macOS, and Windows installers directly in pure .NET.

## Installation

### Global tool

```bash
dotnet tool install --global DotnetPackaging.Tool
```

Update later:

```bash
dotnet tool update --global DotnetPackaging.Tool
```

### Local tool manifest (recommended for teams and CI)

```bash
dotnet new tool-manifest
dotnet tool install DotnetPackaging.Tool
dotnet tool run dotnetpackager -- --help
```

## Command structure

Every packaging format follows the same two canonical workflows:

- `dotnetpackager <format> from-project --project <MyApp.csproj> --output <path> [options]`
  Reads metadata and icons from the `.csproj`, runs `dotnet publish`, and creates the package.
- `dotnetpackager <format> from-directory --directory <publish-dir> --output <path> [options]`
  Creates the package from an already-published directory.

Supported `<format>` commands: `appimage`, `deb`, `rpm`, `arch`, `dmg`, `msix`, `exe`.

> **Note:** Calling `dotnetpackager <format> --directory ...` without `from-directory` is deprecated and prints a warning. Always use `from-project` or `from-directory`.

## Global options and environment variables

| Option / Env var | Description |
|---|---|
| `--verbose`, `-v`, `--debug`, `-d` | Enable verbose debug logging (recursive across all subcommands). |
| `DOTNETPACKAGING_VERBOSE=1` | Enable verbose logging via environment variable (`1`, `true`, or `yes`). |
| `--help`, `-h` | Show help for any command or subcommand. |
| `--version` | Show installed tool version. |

On failure, `dotnetpackager` prints extracted build or packaging errors to stderr and exits with a non-zero status code (`1`).

## Common `from-project` options

Available on `appimage`, `deb`, `rpm`, `arch`, `dmg`, `msix`, and `exe` `from-project` subcommands:

| Option | Required | Default | Description |
|---|---|---|---|
| `--project <path>` | Yes | — | Path to the `.csproj` file. |
| `--output <path>` | Yes | — | Destination path for the generated package. |
| `--arch <arch>` | Conditional | Host CPU (`x64`/`arm64`) on matching OS | Target architecture: `x64` (or `amd64`) or `arm64`. **Always pass `--arch` when cross-packaging** (required for `dmg` on non-macOS hosts). |
| `--configuration <cfg>` | No | `Release` | Build configuration passed to `dotnet publish`. |
| `--framework <tfm>`, `-f <tfm>` | No | Project default | Select the target framework for `dotnet publish` and project metadata. |
| `--single-file` | No | `true` for `dmg`, `false` for others | Publish as a single-file executable. |
| `--trimmed` | No | `false` | Enable IL trimming during publish. |

All `from-project` subcommands publish self-contained by default (`--self-contained` exists as a deprecated compatibility flag).

For a project with multiple entries in `<TargetFrameworks>`, select one of them with `-f`. For example, to package the `net10.0` build and use its conditional assembly name and version:

```bash
dotnetpackager deb from-project --project ./MyApp.csproj -f net10.0 --arch x64 --output ./MyApp.deb
```

Omit the option for a single-target project. The tool passes the selection to the .NET SDK, which checks that the project supports it.

## Common metadata options

Used by `appimage`, `deb`, `rpm`, `arch`, `dmg`, and `exe` (`msix` has its own specialized option set listed below):

| Option | Aliases | Description |
|---|---|---|
| `--application-name <name>` | `--productName`, `--appName` | Human-readable application display name. |
| `--package <name>` | — | Optional [Linux package name](#default-package-name-linux-formats) for `appimage`, `deb`, `rpm` and `arch`. Leaves the display name unchanged. |
| `--appId <id>` | — | Reverse-DNS application ID (e.g., `com.example.myapp`). |
| `--version <ver>` | — | Application version (e.g., `1.0.0`). |
| `--vendor <name>` | `--company` | Vendor or publisher name. |
| `--summary <text>` | — | Short one-line summary (without trailing period). |
| `--comment <text>` | — | Longer description / desktop entry comment. |
| `--homepage <uri>` | — | Application website URL. |
| `--license <spdx>` | — | License identifier (e.g., `MIT`, `Apache-2.0`). |
| `--icon <path>` | — | Path to the application icon (`.png`, `.svg`, or `.icns` depending on format). |
| `--executable-name <name>` | — | Main executable filename inside the publish directory (auto-detected if omitted). |
| `--is-terminal` | — | Mark as a terminal/console application (`.desktop` `Terminal=true`). |
| `--wm-class <class>` | — | Linux desktop `StartupWMClass`. |
| `--main-category <cat>` | — | Freedesktop main category: `AudioVideo`, `Audio`, `Video`, `Development`, `Education`, `Game`, `Graphics`, `Network`, `Office`, `Settings`, `Utility`. |
| `--additional-categories <cats...>` | — | One or more additional Freedesktop categories. |
| `--keywords <words...>` | — | Search keywords for Linux desktop launchers. |
| `--screenshot <url>` | `--screenshot-urls` | Repeat to supply [AppStream screenshots](#appstream-screenshots) in order. Overrides the entire project list. |

## Automatic metadata and icon discovery

When using `from-project`, DotnetPackaging automatically reads your `.csproj` and infers defaults whenever CLI flags are omitted:

| Package field | Inferred from `.csproj` |
|---|---|
| Display name | `Product` / `Title` / `AssemblyName` |
| App ID | `ApplicationId` / `PackageId` / `AssemblyName` |
| Version | `Version` |
| Description / Comment | `Description` |
| Maintainer | `Authors` |
| Vendor / Company | `Company` |
| License | `PackageLicenseExpression` |
| Homepage / URL | `PackageProjectUrl` or `RepositoryUrl` |
| Executable name | `AssemblyName` or `.csproj` filename |
| Terminal mode | `OutputType == Exe` |
| Icon | Project icon assets or common root filenames (`icon.svg`, `icon-512.png`, `icon-256.png`, `icon.png`, and for DMG also `icon.icns`, `app.icns`, `AppIcon.icns` in project root or `Assets/`) |

CLI flags always override inferred values.

## Default package name (Linux formats)

For `appimage`, `deb`, `rpm` and `arch`, the package name (`<package>`) is used in `/opt/<package>`, `/usr/bin/<package>`, package metadata, icon names, and the fallback component ID (`com.<package>`).

Use `--package` on `from-directory`, `from-project` or `appimage appdir` to keep an existing package name or choose one independently of the display name. For example, `--application-name "計算機" --package LegacyApp.Tools` displays `計算機` and produces the package name `legacyapp.tools`. The CLI requires at least one ASCII letter or digit. Like `FromDirectoryOptions.WithPackage`, the option lowercases the name, preserves dots and leaves CamelCase words together.

Debian also requires the normalized name to start with an ASCII letter or digit. For example, `deb` rejects both `.foo` and `_foo` (normalized to `-foo`).

Without `--package` or `WithPackage`, DotnetPackaging derives a conventional name from `--application-name` (or from the executable filename with `.Desktop`/`-desktop`/`_desktop`/` desktop` stripped when no application name is given):

1. Decomposes Unicode (NFD) and drops combining marks (`Calculadora Científica` → `calculadora-cientifica`, `Año Nuevo` → `ano-nuevo`).
2. Splits CamelCase into words before lowercasing: between a lowercase letter or digit and an uppercase letter (`FifoCalculator` → `fifo-calculator`, `Mp3Player` → `mp3-player`, `Win32Tool` → `win32-tool`), and before the last uppercase letter of an acronym followed by lowercase (`FIFOCalculator` → `fifo-calculator`, `MyHTTPServer` → `my-http-server`).
3. Lowercases and replaces whitespace, `_`, `.`, and any other character outside `[a-z0-9+-]` with `-` (`Foo/Bar` → `foo-bar`, `Angor.Avalonia` → `angor-avalonia`, `DotnetDeployer.Fleet` → `dotnet-deployer-fleet`). `+` is preserved (`Notepad++` → `notepad++`).
4. Collapses consecutive `-` into one, and trims `-` from both ends and `+` from the start so the name begins with a letter or digit (`My - App` / `-My App-` → `my-app`).
5. Falls back to `app` with a warning if nothing remains (for example, a name without Latin letters or digits).

**Changed from earlier versions:**

- Earlier versions deleted accented letters instead of transliterating them, kept CamelCase unsplit and dots intact, and left leading/trailing hyphens or dots (`FifoCalculator` → `fifocalculator`, `Angor.Avalonia` → `angor.avalonia`).
- For apps whose derived name changes (CamelCase or dotted names without an explicit package name), installed packages are not upgraded in place: the new name is a separate package, so users remove the old one.
- Because `PackageMetadata.ComponentId` falls back to `com.<package>` when no `--appId` / `ApplicationId` is given, the fallback AppStream ID and desktop entry filename (`<id>.desktop`) change too. Apps that set `--appId` or `ApplicationId` keep theirs.
- Windows (`exe`) and macOS (`dmg`) derive their identifiers separately and are not affected.

## Files and permissions (Linux formats and `dmg`)

- Programs (native executables and scripts that start with `#!`) get execution permission, and the other files do not. Their content decides, not the permissions they have on disk, so the result is the same when packaging from Windows. A `.app` bundle that already exists in the `dmg` input keeps its permissions.
- A symbolic link to a file is packaged as a copy of the file it points to.

## Desktop entry and AppStream metadata (Linux formats)

`appimage`, `deb`, `rpm` and `arch` name the desktop entry after the application ID, and `appimage`, `rpm` and `arch` also ship the same AppStream metainfo:

| File | Name |
|---|---|
| Desktop entry | `<id>.desktop` |
| AppStream metainfo | `<id>.metainfo.xml` (its `id`, `launchable` and `provides` match these names) |

`<id>` is `--appId` (or the project's App ID) exactly as given, or `com.<package>` when there is none. AppStream validators require a reverse-DNS ID such as `io.github.owner.app`, so pass one to publish in software centers or the AppImage catalog.

The desktop entry is the same in every format, UTF-8 encoded:

| Key | Value |
|---|---|
| `Name` | `--application-name` |
| `Comment` | `--comment`, else `--summary`, else the description; omitted when none is known |
| `Icon` | the icon name: always in AppImages; in `deb`, `rpm` and `arch` only when the package installs an icon |
| `Exec`, `Terminal` | the installed executable; `--is-terminal` |
| `Categories` | `--main-category` and `--additional-categories`; `Utility` with a warning when none is given |
| `Keywords` | `--keywords`; omitted when none are given |
| `StartupWMClass` | `--wm-class` (or the inferred one) |
| `X-Developer-Name` | `--vendor`; omitted when none is given |
| `X-AppImage-Version` | `--version`, in AppImages only |

Lists end with `;`, and values (including leading spaces, `Exec` and `Icon`) are escaped as the Desktop Entry specification requires.

The metainfo takes `project_license` from `--license`, `developer_name` from `--vendor`, the homepage, and the screenshots; each element is omitted when its value is unknown. Packages built with `--service` contain neither file.

**Changed from earlier versions:**

- AppImages named the metainfo `<id>.appdata.xml`.
- `deb`, `rpm` and `arch` packages named the desktop entry `<package>.desktop`, and `rpm` and `arch` the metainfo `<package>.metainfo.xml`. Upgrading an installed package replaces the old files; launchers that users pinned under the old desktop file name must be pinned again.
- The component ID in `rpm` and `arch` metainfo was always lowercased, and was the lowercased application name when there was no App ID.
- `rpm` and `arch` service packages contained a metainfo file.
- `deb` and `rpm` wrote the desktop entry as ASCII (non-ASCII characters became `?`); `deb`, `rpm` and `arch` entries had no `Categories` when none were given, did not end lists with `;`, used only `--comment` for `Comment`, and carried `X-AppImage-Version`. AppImage entries had blank lines for absent keys, preferred the description over the summary for `Comment`, and lacked `X-Developer-Name`.
- `appimage appdir` without `--appId` removed spaces and hyphens from the package name used in the ID and the icon name: `--application-name "My App"` gave `com.myapp`, and now gives `com.my-app`, as `appimage from-directory` does.

### AppStream screenshots

Publish the images before packaging. `appstreamcli validate` checks that the URLs are reachable. DotnetPackaging only writes the links. It preserves their order, marks the first screenshot as the default and omits `<screenshots>` when there are none.

For AppImage, RPM and Arch, `from-project` reads a semicolon-separated MSBuild property from the project. It trims surrounding whitespace and ignores empty entries.

```xml
<PropertyGroup>
  <AppStreamScreenshots>https://example.org/main.png;https://example.org/settings.png</AppStreamScreenshots>
</PropertyGroup>
```

Use `--screenshot` to replace the project list or to supply screenshots when packaging a directory. The existing `--screenshot-urls` spelling also works.

```bash
dotnetpackager appimage from-project --project MyApp.csproj --arch x64 --output MyApp.AppImage \
  --screenshot https://example.org/home.png --screenshot https://example.org/about.png
```

Use absolute HTTPS URLs. Relative and non-HTTPS references produce a warning. A malformed URI that cannot be parsed is skipped with a warning in the project and rejected on the command line.

---

## Format-specific reference

### `appimage` (Linux portable AppImage)

Subcommands:
- `dotnetpackager appimage from-project`
- `dotnetpackager appimage from-directory`
- `dotnetpackager appimage appdir --directory <publish-dir> --output-dir <appdir>` — generate an AppDir without packing `.AppImage`.
- `dotnetpackager appimage from-appdir --directory <appdir> --output <file.AppImage> [--executable-relative-path usr/bin/MyApp]` — pack an existing AppDir.

Downloads the official AppImageKit runtime for the target architecture automatically (no `linuxdeploy` or `appimagetool` required). Each AppImage carries the `appimagetool`-compatible MD5 checksum in the runtime's `.digest_md5` section. The packager writes it after any update information and before generating the `.zsync` file.

#### Update information and `.zsync`

`from-project`, `from-directory` and `from-appdir` accept `--update-information "<string>"`, so tools such as AppImageUpdate can update the AppImage in place:

- The string is embedded in the runtime's `.upd_info` section, and `./MyApp.AppImage --appimage-updateinformation` prints it.
- A `<output>.zsync` file is written beside the AppImage (for example `MyApp-1.0.0-x86_64.AppImage.zsync`). Its `Filename` and `URL` are the AppImage's file name, so publish both files side by side. The file is generated in pure .NET, in the same format as `zsyncmake` 0.6.2.
- Accepted forms (fields cannot contain `|` or control characters):
  - `zsync|<https://example.com/MyApp-x86_64.AppImage.zsync>`
  - `gh-releases-zsync|<owner>|<repo>|<release: latest or a tag>|<zsync file name pattern, e.g. MyApp-*-x86_64.AppImage.zsync>`
  - `pling-v1-zsync|<product id>|<AppImage file name pattern, e.g. MyApp-*-stable-x86_64.AppImage>` — Pling makes the `.zsync` of every uploaded file itself, so upload only the AppImage there, not the generated `.zsync`.
- Without `--update-information` the AppImage still carries the checksum and no `.zsync` file is written.

```bash
dotnetpackager appimage from-project \
  --project ./src/MyApp/MyApp.csproj \
  --arch x64 \
  --output ./artifacts/MyApp-1.0.0-x86_64.AppImage \
  --update-information "gh-releases-zsync|me|myapp|latest|MyApp-*-x86_64.AppImage.zsync"
# writes MyApp-1.0.0-x86_64.AppImage and MyApp-1.0.0-x86_64.AppImage.zsync
```

```bash
dotnetpackager appimage from-project \
  --project ./src/MyApp/MyApp.csproj \
  --arch x64 \
  --output ./artifacts/MyApp.AppImage \
  --application-name "My App" \
  --version 1.0.0
```

---

### `deb` and `rpm` (Linux packages & systemd services)

Subcommands:
- `dotnetpackager deb from-project` / `dotnetpackager deb from-directory`
- `dotnetpackager rpm from-project` / `dotnetpackager rpm from-directory`

Both are 100% managed .NET implementations (no `dpkg-deb` or `rpmbuild` required). Applications are installed under `/opt/<package>` with launcher wrappers and `.desktop` entries (or systemd unit files when `--service` is enabled). RPM packages intentionally do not own system directories such as `/usr` or `/usr/bin` to avoid filesystem conflicts on Fedora/RHEL/openSUSE.

The contents of `deb` packages are compressed with gzip. Their control file includes `Installed-Size`, and also `Homepage`, `Recommends`, `Vcs-Git` and `Vcs-Browser` when supplied.

Both formats convert SemVer prereleases in `--version` to use `~` so that dpkg and RPM sort each prerelease before its stable release. Hyphens inside the prerelease become dots, and build metadata is dropped. For example, `1.0.0-rc.1+build.5` becomes `1.0.0~rc.1`, `1.0.0-x-y.z` becomes `1.0.0~x.y.z`, and `1.0.0+build.5` becomes `1.0.0`. RPM keeps `Release` set to `1`.

The package manager still determines the order among prereleases. RPM sorts numeric segments after alphabetic ones, so `1.0.0~beta` precedes `1.0.0~1` on RPM. Debian and SemVer put the numeric prerelease first.

#### Systemd service options (`deb`, `rpm`, and `arch`)

| Option | Default | Description |
|---|---|---|
| `--service` | `false` | Package as a `systemd` service/daemon instead of a desktop app. |
| `--service-type <type>` | `simple` | `systemd` service type: `simple`, `notify`, `forking`, `oneshot`, `idle`. |
| `--service-restart <policy>` | `on-failure` | Restart policy: `on-failure`, `always`, `no`, `on-abnormal`, `on-abort`, `on-watchdog`. |
| `--service-user <user>` | — | Linux user account that runs the service. |
| `--service-environment <K=V...>` | — | One or more environment variables (e.g., `DOTNET_ENVIRONMENT=Production`). |

```bash
dotnetpackager deb from-project \
  --project ./src/MyWorker/MyWorker.csproj \
  --arch x64 \
  --output ./artifacts/myworker_1.0.0_amd64.deb \
  --version 1.0.0 \
  --service \
  --service-type notify \
  --service-restart always \
  --service-user myworker \
  --service-environment DOTNET_ENVIRONMENT=Production ASPNETCORE_URLS=http://+:5000
```

---

### `arch` (Arch Linux and Omarchy)

Subcommands:
- `dotnetpackager arch from-project`
- `dotnetpackager arch from-directory`

Produces a standard `.pkg.tar.zst` with `.PKGINFO`, launcher, desktop/AppStream metadata and the published application under `/opt/<package>`. Install it with `pacman -U <file>` on Arch or Omarchy. No `makepkg` or PKGBUILD is required. The `--service` options documented above are also supported.

Run `pacman -Qkk <package>` after installation to check the installed files against the package's gzip-compressed `.MTREE` manifest. Desktop and service packages both include it.

`--version` (SemVer) becomes `pkgver` so that pacman sorts prereleases before their release: the prerelease is attached without its hyphen (`1.0.0-beta.2` → `1.0.0beta.2`), a prerelease that starts with a digit gets an `A` marker (`1.0.0-1` → `1.0.0A1`), hyphens inside it become dots, and build metadata (`+...`) is dropped. `pkgrel` is always `1`.

---

### `dmg` (macOS disk image)

Subcommands:
- `dotnetpackager dmg from-project`
- `dotnetpackager dmg from-directory`
- `dotnetpackager dmg verify --file <path.dmg>` — validate that a `.dmg` has a macOS-compatible layout.

Builds a native HFS+ volume wrapped in UDIF (`.dmg`) format completely in .NET, automatically generating a `.app` bundle and `/Applications` symlink if your input directory does not already contain one. Preserves user-supplied root adornments (`.background`, `.DS_Store`, `.VolumeIcon.icns`).

| Extra option | Default | Description |
|---|---|---|
| `--compress` | `true` | Compress the DMG payload (`from-project`). |
| `--with-default-layout` | `true` | Fill missing Finder layout files with embedded defaults while preserving custom adornments. |
| `--info-plist <path>` | Auto-generated or project `Info.plist` | Path to a custom `Info.plist` to embed in the `.app` bundle. |

> **Important:** `--arch` (`x64` or `arm64`) is **required** when running `dmg from-project` on Linux or Windows. `--single-file` defaults to `true`.

```bash
dotnetpackager dmg from-project \
  --project ./src/MyApp/MyApp.csproj \
  --arch arm64 \
  --output ./artifacts/MyApp-arm64.dmg \
  --application-name "My App" \
  --appId com.example.myapp \
  --version 1.0.0
```

---

### `exe` (Windows self-extracting installer)

Subcommands:
- `dotnetpackager exe from-project`
- `dotnetpackager exe from-directory`

Produces a self-extracting Windows installer containing an interactive wizard, your application payload, and an embedded uninstaller. If `--stub` is omitted, the matching architecture stub (`win-x64` or `win-arm64`) is downloaded automatically from GitHub Releases. Each DotnetPackaging version uses a fixed stub version and verifies its SHA-256.

The generated installer keeps the files it did not install. When its folder already has a file of another origin with the name of one of its own, it fails without changing anything.

It can also run without showing any window, and its exit code is 0 on success and 1 on failure:

```powershell
Setup.exe --silent                          # or /S
Setup.exe --silent --dir "C:\Tools\My App"  # the folder must be a full path
```

To uninstall silently, run the `QuietUninstallString` that the installer writes to the Windows registry.

| Extra option | Default | Description |
|---|---|---|
| `--stub <path>` | Auto-downloaded | Path to a prebuilt Windows installer stub `.exe` (useful for air-gapped environments). |
| `--setup-logo <path>` | Auto-discovered | Custom logo image shown in the installer and uninstaller wizards. |
| `--pfx <path>` | — | PKCS#12 (`.pfx`) certificate for pure-.NET Authenticode signing (works on Linux/macOS/Windows). |
| `--pfx-password <pwd>` | — | Password for `--pfx`. |
| `--timestamp-url <url>` | `http://timestamp.digicert.com` | RFC 3161 timestamp server URL when signing. Pass `none` to disable timestamping. |

See [Windows Code Signing](windows-code-signing.md) for signing details, test certificates, and CI setup.

```bash
dotnetpackager exe from-project \
  --project ./src/MyApp/MyApp.csproj \
  --arch x64 \
  --output ./artifacts/MyAppSetup.exe \
  --application-name "My App" \
  --appId com.example.myapp \
  --vendor "Example Co." \
  --version 1.0.0 \
  --pfx ./cert.pfx \
  --pfx-password "$PFX_PASSWORD"
```

---

### `msix` (Windows App Package / Microsoft Store)

Subcommands:
- `dotnetpackager msix from-project`
- `dotnetpackager msix from-directory` (alias: `pack`)

Generates `AppxManifest.xml` and visual assets automatically when they are not already present in the input directory (an existing `AppxManifest.xml` is used as it is, so the options that describe the manifest have no effect), and signs the resulting `.msix` package in pure .NET.

| Option | Default | Description |
|---|---|---|
| `--application-name <name>` | — | Display name of the application. |
| `--appId <id>` | — | Package identity name (e.g., `com.example.myapp`). |
| `--version <x.y.z.w>` | `1.0.0.0` | 4-part MSIX version (e.g., `1.0.0.0`). Missing parts are 0. |
| `--publisher <dn>` | `CN=DeveloperPackage` | Publisher distinguished name (e.g., `CN=YourName` or Partner Center `CN=GUID`). Required with `--for-store`. |
| `--publisher-display-name <name>` | Derived from `--publisher` | Publisher display name shown to users. |
| `--executable-name <name>` | The one the project builds, or the only one in the directory | Main executable filename (e.g., `MyApp.exe`). Required when the directory has several. |
| `--description <text>` | — | Application description. |
| `--icon <path>` | Plain placeholders | Source PNG or ICO icon used to generate required MSIX visual assets. |
| `--arch <arch>` | `from-directory`: the one of the executable | Processor architecture (`x64`, `x86`, `arm64`). In `from-project`, the one to publish for (`x64`, `arm64`). |
| `--background-color <color>` | `transparent` | Tile background color. |
| `--sign` | `true` | Sign the package (`--sign false` skips signing). |
| `--pfx <path>` | Auto self-signed | Custom `.pfx` certificate for signing. `--publisher` must be the subject of the certificate, or Windows would refuse the package. |
| `--pfx-password <pwd>` | — | Password for `--pfx`. |
| `--timestamp-url <url>` | `http://timestamp.digicert.com` | RFC 3161 server that timestamps signatures made with `--pfx`, so that the package still installs once the certificate expires. `none` disables it. |
| `--for-store` | `false` | Fail when the Microsoft Store would reject the package: identity (`--appId`, `--publisher`), names (`--application-name`, `--publisher-display-name`), a version whose first number is 0 or whose last one is not, no `--icon`, or a missing executable. |

```bash
# Development / sideloading build (auto self-signed)
dotnetpackager msix from-project \
  --project ./src/MyApp/MyApp.csproj \
  --arch x64 \
  --output ./artifacts/MyApp.msix \
  --application-name "My App" \
  --appId com.example.myapp \
  --version 1.0.0.0

# Microsoft Store submission build
dotnetpackager msix from-project \
  --project ./src/MyApp/MyApp.csproj \
  --arch x64 \
  --output ./artifacts/MyApp-Store.msix \
  --application-name "My reserved name" \
  --appId YOUR.PACKAGE.NAME \
  --version 1.0.0.0 \
  --icon ./icon.png \
  --for-store \
  --publisher "CN=YOUR-PARTNER-CENTER-PUBLISHER-ID" \
  --publisher-display-name "Your publisher name"
```

---

## Troubleshooting

| Symptom | Cause & fix |
|---|---|
| `dotnetpackaging: command not found` | The command name is **`dotnetpackager`** (package ID is `DotnetPackaging.Tool`). |
| `--arch is required when building ... on non-... hosts` | Pass `--arch x64` or `--arch arm64` explicitly when cross-packaging. |
| Deprecation warning about `--directory` | Use `dotnetpackager <format> from-directory --directory ...` instead of `dotnetpackager <format> --directory ...`. |
| Publish fails with unclear reason | Re-run with `--verbose` (or `DOTNETPACKAGING_VERBOSE=1`) to view full publish diagnostics. |
| Timestamping fails in offline build (`exe --pfx`) | Pass `--timestamp-url none` for offline/local builds. |
| `--for-store` rejected in `msix` | The error lists every problem. Copy the identity and names from Partner Center > your app > Product identity. |
