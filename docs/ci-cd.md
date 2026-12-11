# CI/CD Guide (GitHub Actions)

Because DotnetPackaging is written in pure .NET, you can package Linux (`.deb`, `.rpm`, `.AppImage`), macOS (`.dmg`), and Windows (`.exe`, `.msix`) artifacts from a **single `ubuntu-latest` runner** — without paying for macOS runners or maintaining native packaging toolchains across three operating systems.

## All-in-one GitHub Actions workflow (single Linux runner)

The example below runs on `ubuntu-latest`, installs `DotnetPackaging.Tool`, builds packages for Linux, macOS, and Windows, and uploads them to a GitHub Release when you push a version tag (`v*`):

```yaml
name: Release Packages

on:
  push:
    tags:
      - 'v*'
  workflow_dispatch:

permissions:
  contents: write

jobs:
  package:
    runs-on: ubuntu-latest
    steps:
      - uses: actions/checkout@v4

      - name: Setup .NET
        uses: actions/setup-dotnet@v4
        with:
          dotnet-version: '10.0.x'

      - name: Install DotnetPackaging CLI
        run: dotnet tool install --global DotnetPackaging.Tool

      - name: Compute version
        id: version
        run: |
          VERSION="${GITHUB_REF_NAME#v}"
          if [[ ! "$VERSION" =~ ^[0-9]+\.[0-9]+\.[0-9]+$ ]]; then
            VERSION="0.0.1"
          fi
          echo "semver=$VERSION" >> "$GITHUB_OUTPUT"
          echo "msix=${VERSION}.0" >> "$GITHUB_OUTPUT"

      - name: Package Linux (AppImage, DEB, RPM, Arch)
        run: |
          mkdir -p ./artifacts

          dotnetpackager appimage from-project \
            --project ./src/MyApp/MyApp.csproj \
            --arch x64 \
            --output "./artifacts/MyApp-${{ steps.version.outputs.semver }}-x64.AppImage" \
            --version "${{ steps.version.outputs.semver }}"

          dotnetpackager deb from-project \
            --project ./src/MyApp/MyApp.csproj \
            --arch x64 \
            --output "./artifacts/myapp_${{ steps.version.outputs.semver }}_amd64.deb" \
            --version "${{ steps.version.outputs.semver }}"

          dotnetpackager rpm from-project \
            --project ./src/MyApp/MyApp.csproj \
            --arch x64 \
            --output "./artifacts/myapp-${{ steps.version.outputs.semver }}-1.x86_64.rpm" \
            --version "${{ steps.version.outputs.semver }}"

          dotnetpackager arch from-project \
            --project ./src/MyApp/MyApp.csproj \
            --arch x64 \
            --output "./artifacts/myapp-${{ steps.version.outputs.semver }}-1-x86_64.pkg.tar.zst" \
            --version "${{ steps.version.outputs.semver }}"

      - name: Package macOS (DMG for Apple Silicon & Intel)
        run: |
          dotnetpackager dmg from-project \
            --project ./src/MyApp/MyApp.csproj \
            --arch arm64 \
            --output "./artifacts/MyApp-${{ steps.version.outputs.semver }}-arm64.dmg" \
            --version "${{ steps.version.outputs.semver }}"

          dotnetpackager dmg from-project \
            --project ./src/MyApp/MyApp.csproj \
            --arch x64 \
            --output "./artifacts/MyApp-${{ steps.version.outputs.semver }}-x64.dmg" \
            --version "${{ steps.version.outputs.semver }}"

      - name: Package Windows (EXE & MSIX)
        run: |
          dotnetpackager exe from-project \
            --project ./src/MyApp/MyApp.csproj \
            --arch x64 \
            --output "./artifacts/MyApp-${{ steps.version.outputs.semver }}-x64-Setup.exe" \
            --version "${{ steps.version.outputs.semver }}"

          dotnetpackager msix from-project \
            --project ./src/MyApp/MyApp.csproj \
            --arch x64 \
            --output "./artifacts/MyApp-${{ steps.version.outputs.semver }}-x64.msix" \
            --version "${{ steps.version.outputs.msix }}"

      - name: Upload build artifacts
        uses: actions/upload-artifact@v4
        with:
          name: packages
          path: ./artifacts/*

      - name: Create GitHub Release
        if: startsWith(github.ref, 'refs/tags/v')
        env:
          GH_TOKEN: ${{ secrets.GITHUB_TOKEN }}
        run: |
          gh release create "${GITHUB_REF_NAME}" ./artifacts/* \
            --title "MyApp ${GITHUB_REF_NAME}" \
            --generate-notes
```

## Signing Windows installers in CI

You can Authenticode-sign `.exe` and `.msix` packages directly on `ubuntu-latest` without `signtool` or a Windows runner.

1. Base64-encode your `.pfx` certificate once locally:
   ```bash
   base64 -w 0 cert.pfx
   ```
2. Store it in GitHub repository secrets as `WIN_CERT_PFX_BASE64`, and its password as `WIN_CERT_PASSWORD`.
3. Decode the certificate in the packaging step and delete it right after:

```yaml
      - name: Package and sign Windows EXE
        env:
          WIN_CERT_PFX_BASE64: ${{ secrets.WIN_CERT_PFX_BASE64 }}
          WIN_CERT_PASSWORD: ${{ secrets.WIN_CERT_PASSWORD }}
        run: |
          echo "$WIN_CERT_PFX_BASE64" | base64 --decode > ./signing-cert.pfx
          trap 'rm -f ./signing-cert.pfx' EXIT

          dotnetpackager exe from-project \
            --project ./src/MyApp/MyApp.csproj \
            --arch x64 \
            --output "./artifacts/MyApp-${{ steps.version.outputs.semver }}-x64-Setup.exe" \
            --version "${{ steps.version.outputs.semver }}" \
            --pfx ./signing-cert.pfx \
            --pfx-password "$WIN_CERT_PASSWORD"
```

See [Windows Code Signing](windows-code-signing.md) for RFC 3161 timestamp options and Microsoft Store MSIX configuration (`--for-store`).

## Pinning the tool version in CI

For reproducible builds, pin `DotnetPackaging.Tool` in a local `.config/dotnet-tools.json` manifest instead of installing globally:

```bash
# Once in your repo
dotnet new tool-manifest
dotnet tool install DotnetPackaging.Tool
```

Then in CI:

```yaml
      - name: Restore .NET tools
        run: dotnet tool restore

      - name: Package DEB
        run: |
          dotnet tool run dotnetpackager -- deb from-project \
            --project ./src/MyApp/MyApp.csproj \
            --arch x64 \
            --output ./artifacts/myapp_1.0.0_amd64.deb
```

## Faster Linux multi-format builds (publish once)

If you want to avoid running `dotnet publish` three times for `appimage`, `deb`, and `rpm` targeting the same Linux RID, publish once and call `from-directory`:

```bash
dotnet publish ./src/MyApp/MyApp.csproj -c Release -r linux-x64 --self-contained -o ./publish/linux-x64

for format in appimage deb rpm; do
  case "$format" in
    appimage) out="./artifacts/MyApp-x64.AppImage" ;;
    deb)      out="./artifacts/myapp_1.0.0_amd64.deb" ;;
    rpm)      out="./artifacts/myapp-1.0.0-1.x86_64.rpm" ;;
  esac

  dotnetpackager "$format" from-directory \
    --directory ./publish/linux-x64 \
    --output "$out" \
    --application-name "My App" \
    --version 1.0.0
done
```
