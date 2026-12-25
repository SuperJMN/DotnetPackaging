# DotnetPackaging

[![Sponsor](https://img.shields.io/badge/Sponsor-%E2%9D%A4-ea4aaa?logo=githubsponsors&logoColor=white)](https://github.com/sponsors/SuperJMN)

Package your .NET app into the formats people actually install: AppImage, DEB, RPM, DMG, MSIX and Windows EXE installers, from one friendly .NET toolbox.

<p align="center">
  <img src="docs/images/dotnetpackaging.jpg" alt="DotnetPackaging: package .NET apps into DEB, RPM, DMG, EXE, MSIX and AppImage" width="500" />
</p>

Use it however it fits your workflow:

- **CLI:** install `DotnetPackaging.Tool` and run `dotnetpackager` from your terminal, CI runner, or AI coding agent.
- **Libraries:** reference the NuGet packages directly and build packaging into your own tools.

The nice part: the packagers are pure .NET. You can create Linux packages, Authenticode-signed Windows installers, and even macOS DMGs from Linux, Windows, or macOS without collecting a different native toolchain for every format.

## Supported formats

| Output | Great for | Highlights | Status |
|---|---|---|---|
| `.AppImage` | Portable Linux desktop apps | Pure-.NET SquashFS + AppImage runtime, no `appimagetool` | Supported |
| `.deb` | Debian, Ubuntu, Mint, Raspberry Pi OS | Pure-.NET `ar`/`tar`, desktop apps & `systemd` services | Supported |
| `.rpm` | Fedora, openSUSE, RHEL-like distros | Pure-.NET RPM writer, desktop apps & `systemd` services | Supported |
| `.pkg.tar.zst` | Arch Linux, Omarchy, Manjaro | Arch `.PKGINFO` + managed zstd tar writer; install with `pacman -U` | Experimental |
| `.dmg` | macOS drag-and-drop installers | Pure-.NET HFS+ & UDIF, auto `.app` bundle, no Mac needed | Experimental |
| `.msix` | Windows app packages & Microsoft Store | Auto manifest/assets + pure-.NET signing (`--for-store`) | Experimental |
| `.exe` | Windows self-extracting installers | GUI installer + uninstaller + pure-.NET Authenticode signing | Preview |

## Install the CLI

```bash
dotnet tool install --global DotnetPackaging.Tool
```

For reproducible team or CI setups, install it as a local tool manifest:

```bash
dotnet new tool-manifest
dotnet tool install DotnetPackaging.Tool
dotnet tool run dotnetpackager -- --help
```

> **Note:** The NuGet tool package is `DotnetPackaging.Tool`, and the CLI command is `dotnetpackager`.

## Package a project

Point `dotnetpackager` at a `.csproj` and it reads your project metadata and icons, runs `dotnet publish`, and packages the app in one go.

### Linux desktop apps (AppImage, DEB, RPM, Arch)

```bash
dotnetpackager appimage from-project \
  --project ./src/MyApp/MyApp.csproj \
  --arch x64 \
  --output ./artifacts/MyApp.AppImage \
  --application-name "My App" \
  --version 1.0.0

dotnetpackager deb from-project \
  --project ./src/MyApp/MyApp.csproj \
  --arch x64 \
  --output ./artifacts/myapp_1.0.0_amd64.deb \
  --application-name "My App" \
  --version 1.0.0

dotnetpackager rpm from-project \
  --project ./src/MyApp/MyApp.csproj \
  --arch x64 \
  --output ./artifacts/myapp-1.0.0-1.x86_64.rpm \
  --application-name "My App" \
  --version 1.0.0

dotnetpackager arch from-project \
  --project ./src/MyApp/MyApp.csproj \
  --arch x64 \
  --output ./artifacts/myapp-1.0.0-1-x86_64.pkg.tar.zst \
  --application-name "My App" \
  --version 1.0.0
```

### Linux services (`systemd`)

DEB, RPM, and Arch can package background workers, web APIs, and daemons as `systemd` services with `--service`:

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
  --service-environment DOTNET_ENVIRONMENT=Production
```

### macOS DMG

Pass `--arch` (`arm64` for Apple Silicon or `x64` for Intel). DotnetPackaging generates the `.app` bundle and `/Applications` symlink automatically:

```bash
dotnetpackager dmg from-project \
  --project ./src/MyApp/MyApp.csproj \
  --arch arm64 \
  --output ./artifacts/MyApp-arm64.dmg \
  --application-name "My App" \
  --appId com.example.myapp \
  --version 1.0.0
```

### Windows EXE installer & MSIX

```bash
# Windows self-extracting EXE installer
dotnetpackager exe from-project \
  --project ./src/MyApp/MyApp.csproj \
  --arch x64 \
  --output ./artifacts/MyAppSetup.exe \
  --application-name "My App" \
  --appId com.example.myapp \
  --vendor "Example Co." \
  --version 1.0.0

# Windows MSIX package (4-part version x.y.z.w; auto self-signed for dev/sideloading)
dotnetpackager msix from-project \
  --project ./src/MyApp/MyApp.csproj \
  --arch x64 \
  --output ./artifacts/MyApp.msix \
  --application-name "My App" \
  --appId com.example.myapp \
  --version 1.0.0.0
```

### Signing Windows packages

Pass `--pfx` (and `--pfx-password` if needed) to sign Windows packages from Linux, macOS, or Windows without `signtool`:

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

When `--pfx` is provided for `exe`, DotnetPackaging automatically signs your unsigned app binaries, the embedded uninstaller, and the final installer with Authenticode SHA-256 and adds an RFC 3161 timestamp (customizable with `--timestamp-url`, or `--timestamp-url none` to disable). Pre-signed runtime/vendor DLLs keep their original signatures.

`msix` also signs automatically (using `--pfx` or a self-signed development certificate by default; add `--for-store` with your Partner Center identity for Microsoft Store submissions).

See [docs/windows-code-signing.md](docs/windows-code-signing.md) for a full walkthrough, including generating a test certificate, verifying signatures, and setting up CI/CD.

## Automatic metadata & icon discovery

With `from-project`, you only need to pass flags when you want to override what is already in your `.csproj`. DotnetPackaging automatically reads `AssemblyName`, `Product`/`Title`, `Version`, `Description`, `Authors`, `Company`, `PackageLicenseExpression`, `PackageProjectUrl`/`RepositoryUrl`, `OutputType`, and project icons (`icon.png`, `icon.svg`, `icon.icns`, etc.).

## Package an existing publish folder

Already have `dotnet publish` output (or want to publish once and produce multiple Linux formats)? Use `from-directory`:

```bash
dotnet publish ./src/MyApp/MyApp.csproj -c Release -r linux-x64 --self-contained -o ./publish/MyApp

dotnetpackager appimage from-directory \
  --directory ./publish/MyApp \
  --output ./artifacts/MyApp.AppImage \
  --application-name "My App" \
  --version 1.0.0
```

Swap `appimage` for `deb`, `rpm`, `dmg`, `msix`, or `exe` when you want a different artifact.
On Arch Linux and Omarchy, use `arch` for a package installable with `pacman -U`.

## Use it as a C# library

The CLI is built on the same NuGet packages you can use in your own build tools and automation:

- `DotnetPackaging`
- `DotnetPackaging.AppImage`
- `DotnetPackaging.Deb`
- `DotnetPackaging.Rpm`
- `DotnetPackaging.Arch`
- `DotnetPackaging.Dmg`
- `DotnetPackaging.Msix`
- `DotnetPackaging.Exe`

Publish and package directly from a `.csproj`:

```csharp
using DotnetPackaging.Deb;

var result = await new DebPackager().PackProject(
    "./src/MyApp/MyApp.csproj",
    "./artifacts/myapp_1.0.0_amd64.deb",
    options => options
        .WithName("My App")
        .WithVersion("1.0.0")
        .WithSummary("A friendly .NET app"),
    publish => publish.Rid = "linux-x64");
```

Or package an already-published directory:

```csharp
using System.IO.Abstractions;
using CSharpFunctionalExtensions;
using DotnetPackaging;
using DotnetPackaging.Deb;
using Zafiro.DivineBytes;
using Zafiro.DivineBytes.System.IO;

var publishDir = new DirectoryContainer(new FileSystem().DirectoryInfo.New("./publish/MyApp"));
var options = new FromDirectoryOptions()
    .WithName("My App")
    .WithPackage("myapp")
    .WithVersion("1.0.0")
    .WithSummary("A friendly .NET app");

var result = await new DebPackager()
    .Pack(publishDir.AsRoot(), options)
    .Bind(package => package.WriteTo("./artifacts/myapp_1.0.0_amd64.deb"));
```

See [docs/library-guide.md](docs/library-guide.md) for all formats, `ProjectPackagingContext` (publish once, pack multiple formats), services, and signing in C#.

## Using DotnetPackaging with AI coding agents

DotnetPackaging provides a deterministic, single-command CLI so coding agents (Claude Code, Codex, Copilot, Cursor, etc.) do not have to maintain fragile multi-OS CI scripts. Point your agent at [`llms.txt`](llms.txt) for a concise, machine-friendly reference of every command, default, and cross-platform rule.

## Documentation

- [CLI Reference](docs/cli-reference.md) — every command, subcommand, flag, default, and troubleshooting tip.
- [C# Library Guide](docs/library-guide.md) — `PackProject`, shared-publish `ProjectPackagingContext`, `from-directory`, services, and signing.
- [CI/CD Guide](docs/ci-cd.md) — GitHub Actions workflow packaging Linux, macOS, and Windows from a single `ubuntu-latest` runner.
- [Windows Code Signing](docs/windows-code-signing.md) — pure-.NET Authenticode signing, RFC 3161 timestamping, test certificates, and Microsoft Store MSIX.
- [`llms.txt`](llms.txt) — concise quick reference for AI coding agents and LLMs.

## Sponsors

DotnetPackaging is built and maintained by one independent developer. If it saves you or your team time, [sponsoring](https://github.com/sponsors/SuperJMN) is what keeps new formats, fixes and .NET updates coming.

### 🏢 Company sponsors

*Your company's logo could be here.* [Become a Company Sponsor](https://github.com/sponsors/SuperJMN/sponsorships?tier_id=695809)

### 🚀 Backers

*Your logo could be here.* [Become a Backer](https://github.com/sponsors/SuperJMN/sponsorships?tier_id=695808)

### ☕ Coffee Fuel

*Your name could be here.* [Fuel the next release](https://github.com/sponsors/SuperJMN/sponsorships?tier_id=695807)

## License

MIT. See [LICENSE](LICENSE).
