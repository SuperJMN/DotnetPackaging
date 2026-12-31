# C# Library Guide

Every format supported by `dotnetpackager` is also available as a standalone NuGet library, so you can embed packaging directly inside your own build tools, release orchestrators, or custom CLIs.

## NuGet packages

| Package | What it provides |
|---|---|
| `DotnetPackaging` | Core options (`FromDirectoryOptions`, `ProjectPackagingContext`, `ServiceDefinition`), `DotnetPublisher`, and icon discovery |
| `DotnetPackaging.AppImage` | `AppImagePackager` (`.AppImage` and AppDir) |
| `DotnetPackaging.Deb` | `DebPackager` (`.deb`) |
| `DotnetPackaging.Rpm` | `RpmPackager` (`.rpm`) |
| `DotnetPackaging.Arch` | `ArchPackager` (`.pkg.tar.zst` with a gzip-compressed `.MTREE` for `pacman -Qkk`) |
| `DotnetPackaging.Dmg` | `DmgPackager` (`.dmg` with HFS+ and UDIF) |
| `DotnetPackaging.Msix` | `MsixPackager` (`.msix` with manifest generation & signing) |
| `DotnetPackaging.Exe` | `ExePackager` (`.exe` self-extracting installer & Authenticode signing) |

Install only the packages you need:

```bash
dotnet add package DotnetPackaging.Deb
dotnet add package DotnetPackaging.Rpm
dotnet add package DotnetPackaging.AppImage
```

All APIs return `Result` / `Result<IByteSource>` from `CSharpFunctionalExtensions` and stream output bytes via `IByteSource` (`Zafiro.DivineBytes`).

---

## Three ways to package from C#

### 1. Publish and package in one call (`PackProject` / `FromProject`)

`PackProject` reads `.csproj` metadata, publishes the project for the target RID, packages it, and writes the output file to disk. Use `FromProject` if you want an `IByteSource` stream instead of writing directly to a file.

```csharp
using CSharpFunctionalExtensions;
using DotnetPackaging;
using DotnetPackaging.Deb;

var result = await new DebPackager().PackProject(
    "./src/MyApp/MyApp.csproj",
    "./artifacts/myapp_1.0.0_amd64.deb",
    options => options
        .WithName("My App")
        .WithVersion("1.0.0")
        .WithSummary("A friendly .NET app"),
    publish =>
    {
        publish.Rid = "linux-x64";
        publish.SelfContained = true;
        publish.Configuration = "Release";
    });

if (result.IsFailure)
{
    Console.Error.WriteLine(result.Error);
}
```

For a multi-target project, set `publish.Framework = "net10.0";` in the publish callback to select one entry from `TargetFrameworks`. This passes `--framework` to `dotnet publish` and applies the same target when reading conditional project metadata. Leave it unset for a single-target project.

The same `PackProject` / `FromProject` pattern is available on:
- `AppImagePackager` (`options => options.PackageOptions.WithVersion("1.0.0")`)
- `DebPackager` (`options => options.WithVersion("1.0.0")`)
- `RpmPackager` (`options => options.WithVersion("1.0.0")`)
- `DmgPackager` (`metadata => { metadata.VolumeName = Maybe.From("My App"); metadata.BundleIdentifier = Maybe.From("com.example.myapp"); }`)
- `ExePackager` (`metadata => { metadata.Vendor = Maybe.From("Example Co."); metadata.PfxPath = Maybe.From("./cert.pfx"); }`)
- `MsixPackager` (`metadata => { metadata.DisplayName = "My App"; metadata.Version = "1.0.0.0"; }`)

For Debian and RPM packages, `WithVersion("1.0.0-beta.2+build.5")` writes `1.0.0~beta.2` so the package manager can upgrade to `1.0.0`. Hyphens within a prerelease become dots, and build metadata is omitted.

> **Note:** When `publish.SelfContained` is `true` (the default), you must set `publish.Rid` (for example `"linux-x64"`, `"osx-arm64"`, or `"win-x64"`).

---

### 2. Publish once, package multiple formats (`ProjectPackagingContext`)

When building `.deb`, `.rpm`, and `.AppImage` for the same Linux RID, you can publish once with `DotnetPublisher` and reuse both the published container and `.csproj`-derived metadata across all packagers via `ProjectPackagingContext`:

```csharp
using CSharpFunctionalExtensions;
using DotnetPackaging;
using DotnetPackaging.AppImage;
using DotnetPackaging.Deb;
using DotnetPackaging.Publish;
using DotnetPackaging.Rpm;

var projectPath = "./src/MyApp/MyApp.csproj";

var request = new ProjectPublishRequest(projectPath)
{
    Rid = "linux-x64",
    Framework = "net10.0", // Optional for single-target projects
    SelfContained = true,
    Configuration = "Release"
};
var contextResult = ProjectPackagingContext.FromPublishRequest(request);
if (contextResult.IsFailure)
{
    Console.Error.WriteLine(contextResult.Error);
    return;
}

var context = contextResult.Value;
var publisher = new DotnetPublisher();

var publishResult = await publisher.Publish(request);

if (publishResult.IsFailure)
{
    Console.Error.WriteLine(publishResult.Error);
    return;
}

using var published = publishResult.Value;
var overrides = new FromDirectoryOptions().WithVersion("1.0.0");

var debResult = await new DebPackager().PackPublishedProject(published, context, "./artifacts/myapp_1.0.0_amd64.deb", overrides);
var rpmResult = await new RpmPackager().PackPublishedProject(published, context, "./artifacts/myapp-1.0.0-1.x86_64.rpm", overrides);

var appImageMetadata = new AppImagePackagerMetadata();
appImageMetadata.PackageOptions.WithVersion("1.0.0");
var appImageResult = await new AppImagePackager().PackPublishedProject(published, context, "./artifacts/MyApp-1.0.0-x64.AppImage", appImageMetadata);
```

`PackPublishedProject` and `FromPublishedProject` are also available on `DmgPackager`, `ExePackager`, and `MsixPackager`.

---

### 3. Package an existing directory (`Pack`)

If you already have a published directory (or an in-memory `IContainer`), call `Pack` directly and write the returned `IByteSource`:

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

Use `WithPackage` (CLI `--package`) to set the Linux package name independently of `WithName`. If omitted, the package name comes from the application name or executable name. `DebPackager` returns a failure if the normalized package name does not start with an ASCII letter or digit.

Linux packages name the desktop entry `<id>.desktop` and the AppStream metainfo `<id>.metainfo.xml`, where `<id>` is the value of `WithId` (or `com.<package>`). `PackageMetadata.ComponentId`, `DesktopFileName` and `MetainfoFileName` expose those names. See [Default package name](cli-reference.md#default-package-name-linux-formats) and [Desktop entry and AppStream metadata](cli-reference.md#desktop-entry-and-appstream-metadata-linux-formats).

---

## Format-specific examples

### AppStream screenshots

AppImage, RPM and Arch read the semicolon-separated [`AppStreamScreenshots` project property](cli-reference.md#appstream-screenshots). To supply screenshots directly or replace the entire project list, use `FromDirectoryOptions.WithScreenshotUrls` (on `PackageOptions` for AppImage).

```csharp
var options = new FromDirectoryOptions().WithScreenshotUrls([
    new Uri("https://example.org/main.png"),
    new Uri("https://example.org/settings.png")
]);
```

The first URL is the default screenshot. An empty list suppresses screenshots. Publish the images before packaging because `appstreamcli validate` checks reachability. Relative and non-HTTPS URIs produce warnings.

### AppImage update information and `.zsync`

When the runtime has a `.digest_md5` section, the AppImage includes an `appimagetool`-compatible checksum. It covers the runtime with any update information and the SquashFS payload.

Set `AppImageOptions.UpdateInformation` so tools such as AppImageUpdate can update the AppImage in place. The string is embedded in the runtime's `.upd_info` section, and `PackProject` and `PackPublishedProject` also write `<outputPath>.zsync` beside the finished AppImage (its `Filename` and `URL` are the AppImage's file name, in the format of `zsyncmake` 0.6.2). Without update information no `.zsync` is written.

```csharp
using DotnetPackaging.AppImage;

var updateInformation = UpdateInformation.GitHubReleases("me", "myapp", "latest", "MyApp-*-x86_64.AppImage.zsync");
// Also: UpdateInformation.Zsync(new Uri("https://example.com/MyApp-x86_64.AppImage.zsync")) or UpdateInformation.Parse("<string>")

var result = await updateInformation.Bind(info => new AppImagePackager().PackProject(
    "./src/MyApp/MyApp.csproj",
    "./artifacts/MyApp-1.0.0-x86_64.AppImage",
    options => options.AppImageOptions.UpdateInformation = info,
    publish => publish.Rid = "linux-x64"));
// writes MyApp-1.0.0-x86_64.AppImage and MyApp-1.0.0-x86_64.AppImage.zsync
```

`Pack` returns only the AppImage. When you write it yourself, create the `.zsync` from the file on disk with `ZsyncFile.Create(FileByteSource.OpenRead(path), Path.GetFileName(path))` and write it to `path + ".zsync"`.

### Linux systemd service (`.deb` or `.rpm`)

```csharp
using DotnetPackaging;
using DotnetPackaging.Rpm;

var result = await new RpmPackager().PackProject(
    "./src/MyWorker/MyWorker.csproj",
    "./artifacts/myworker-1.0.0-1.x86_64.rpm",
    options => options
        .WithVersion("1.0.0")
        .WithService(service => service
            .WithType(ServiceType.Notify)
            .WithRestart(RestartPolicy.Always)
            .WithUser("myworker")
            .WithEnvironment("DOTNET_ENVIRONMENT=Production")),
    publish => publish.Rid = "linux-x64");
```

### macOS `.dmg`

```csharp
using CSharpFunctionalExtensions;
using DotnetPackaging.Dmg;

var result = await new DmgPackager().PackProject(
    "./src/MyApp/MyApp.csproj",
    "./artifacts/MyApp-arm64.dmg",
    dmg =>
    {
        dmg.VolumeName = Maybe.From("My App");
        dmg.BundleIdentifier = Maybe.From("com.example.myapp");
        dmg.BundleVersion = Maybe.From("1.0.0");
        dmg.Compress = Maybe.From(true);
        dmg.IncludeDefaultLayout = Maybe.From(true);
    },
    publish =>
    {
        publish.Rid = "osx-arm64";
        publish.SingleFile = true;
    });
```

### Windows `.exe` installer with Authenticode signing

```csharp
using CSharpFunctionalExtensions;
using DotnetPackaging;
using DotnetPackaging.Exe;

var result = await new ExePackager().PackProject(
    "./src/MyApp/MyApp.csproj",
    "./artifacts/MyAppSetup.exe",
    exe =>
    {
        exe.Options = new Options
        {
            Name = Maybe.From("My App"),
            Id = Maybe.From("com.example.myapp"),
            Version = Maybe.From("1.0.0")
        };
        exe.Vendor = Maybe.From("Example Co.");
        exe.RuntimeIdentifier = Maybe.From("win-x64");
        exe.PfxPath = Maybe.From("./cert.pfx");
        exe.PfxPassword = Maybe.From(Environment.GetEnvironmentVariable("PFX_PASSWORD") ?? string.Empty);
    },
    publish => publish.Rid = "win-x64");
```

### Windows `.msix`

```csharp
using CSharpFunctionalExtensions;
using DotnetPackaging.Msix;

var signing = Maybe.From(new SigningOptions
{
    PublisherCN = "CN=Example Co.",
    PfxPath = Maybe.From("./cert.pfx"),
    PfxPassword = Maybe.From(Environment.GetEnvironmentVariable("PFX_PASSWORD") ?? string.Empty)
    // Optional: override or disable timestamping
    // TimestampUrl = Maybe.From("http://timestamp.sectigo.com"),
    // EnableTimestamp = false
});

var result = await new MsixPackager().PackProject(
    "./src/MyApp/MyApp.csproj",
    "./artifacts/MyApp.msix",
    manifest =>
    {
        manifest.DisplayName = "My App";
        manifest.Name = "com.example.myapp";
        manifest.Publisher = "CN=Example Co.";
        manifest.Version = "1.0.0.0";
    },
    publish => publish.Rid = "win-x64",
    signingOptions: signing);
```

The manifest `Publisher` must be the subject of the certificate. `Executable` and `ProcessorArchitecture` come from the project and its build unless you set them. When the published output has its own `AppxManifest.xml`, it is used as it is and the metadata has no effect. `new MsixPackager { ForStore = true }` fails when the Microsoft Store would reject the package. Pass `sourceIcon` (PNG or ICO bytes) to generate the visual assets; without it, the ones missing from the published output are plain placeholders.

See [Windows Code Signing](windows-code-signing.md) for more signing and timestamping options.
