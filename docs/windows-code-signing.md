# Windows Code Signing

DotnetPackaging can Authenticode-sign Windows installers (`.exe`) and app packages (`.msix`) completely in managed .NET, from Windows, Linux or macOS, without installing `signtool` or the Windows SDK.

You only need a `.pfx` (PKCS#12) code signing certificate.

## Quick start: sign a Windows EXE installer

### From a `.csproj`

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

### From an existing `dotnet publish` directory

```bash
dotnet publish ./src/MyApp/MyApp.csproj -c Release -r win-x64 --self-contained -o ./publish/MyApp

dotnetpackager exe from-directory \
  --directory ./publish/MyApp \
  --arch x64 \
  --output ./artifacts/MyAppSetup.exe \
  --application-name "My App" \
  --appId com.example.myapp \
  --vendor "Example Co." \
  --version 1.0.0 \
  --pfx ./cert.pfx \
  --pfx-password "$PFX_PASSWORD"
```

## What happens automatically

When `--pfx` is supplied for `exe`, DotnetPackaging handles the entire signing sequence in the right order:

1. **Application binaries:** signs every unsigned PE file (`.exe`, `.dll`) in your publish output. Pre-signed files—such as Microsoft `.NET` runtime DLLs—keep their original signatures untouched.
2. **Embedded uninstaller:** signs the `Uninstaller.exe` embedded inside the installer payload, so uninstalling later also runs a signed binary.
3. **Final installer:** embeds the signed payload and signs the final `Setup.exe`.
4. **RFC 3161 timestamping:** countersigns every signature with an RFC 3161 timestamp so signatures stay valid even after your certificate expires.

## Timestamping options

Timestamping is enabled automatically using `http://timestamp.digicert.com`:

- **Default (automatic):** uses `http://timestamp.digicert.com`. If the build machine is offline or the timestamp server is temporarily unreachable, DotnetPackaging logs a warning and continues with a valid signature without a timestamp.
- **Custom timestamp server:** pass `--timestamp-url <url>` (for example `http://timestamp.sectigo.com`). When an explicit URL is specified, timestamp failures fail the build instead of being ignored.
- **Disable timestamping:** pass `--timestamp-url none` (useful for offline or local test builds).

```bash
dotnetpackager exe from-project \
  --project ./src/MyApp/MyApp.csproj \
  --arch x64 \
  --output ./artifacts/MyAppSetup.exe \
  --pfx ./cert.pfx \
  --pfx-password "$PFX_PASSWORD" \
  --timestamp-url http://timestamp.sectigo.com
```

## Using the C# library

```csharp
using CSharpFunctionalExtensions;
using DotnetPackaging;
using DotnetPackaging.Exe;

var result = await new ExePackager().PackProject(
    "./src/MyApp/MyApp.csproj",
    "./artifacts/MyAppSetup.exe",
    metadata =>
    {
        metadata.Options = new Options
        {
            Name = Maybe.From("My App"),
            Id = Maybe.From("com.example.myapp"),
            Version = Maybe.From("1.0.0")
        };
        metadata.Vendor = Maybe.From("Example Co.");
        metadata.RuntimeIdentifier = Maybe.From("win-x64");
        metadata.PfxPath = Maybe.From("./cert.pfx");
        metadata.PfxPassword = Maybe.From(Environment.GetEnvironmentVariable("PFX_PASSWORD") ?? string.Empty);
        // Optional: override or disable timestamping
        // metadata.TimestampUrl = Maybe.From("http://timestamp.sectigo.com");
        // metadata.EnableTimestamp = false;
    });
```

## Testing locally with a self-signed certificate

You do not need a paid certificate to test the signing workflow. You can generate a self-signed code signing `.pfx` locally and verify the resulting installer on Windows.

### Generate a test `.pfx` on Windows (PowerShell)

```powershell
$cert = New-SelfSignedCertificate `
  -Type CodeSigningCert `
  -Subject "CN=Example Co." `
  -CertStoreLocation Cert:\CurrentUser\My

$pwd = ConvertTo-SecureString -String "test-password" -Force -AsPlainText
Export-PfxCertificate -Cert $cert -FilePath .\test-cert.pfx -Password $pwd
```

### Generate a test `.pfx` on Linux or macOS (`openssl`)

```bash
openssl req -x509 -newkey rsa:2048 -nodes \
  -keyout test-cert.key -out test-cert.crt -days 365 \
  -subj "/CN=Example Co." \
  -addext "keyUsage=critical,digitalSignature" \
  -addext "extendedKeyUsage=codeSigning"

openssl pkcs12 -export \
  -inkey test-cert.key -in test-cert.crt \
  -out test-cert.pfx -passout pass:test-password
```

### Verify the signed installer on Windows

```powershell
Get-AuthenticodeSignature .\artifacts\MyAppSetup.exe | Format-List
```

With a self-signed certificate, Windows reports `Status: UnknownError` (untrusted root) unless you import the public `.crt` into `Trusted Root Certification Authorities` on your test machine—after importing it, `Status` becomes `Valid` and `TimeStamperCertificate` shows the RFC 3161 timestamp authority.

## Using signing in CI/CD

Never commit `.pfx` files or passwords to your repository. Store the certificate as a base64-encoded secret (`WIN_CERT_PFX_BASE64`) and its password as another secret (`WIN_CERT_PASSWORD`), then decode it during the build:

```bash
echo "$WIN_CERT_PFX_BASE64" | base64 --decode > ./signing-cert.pfx

dotnetpackager exe from-project \
  --project ./src/MyApp/MyApp.csproj \
  --arch x64 \
  --output ./artifacts/MyAppSetup.exe \
  --application-name "My App" \
  --version 1.0.0 \
  --pfx ./signing-cert.pfx \
  --pfx-password "$WIN_CERT_PASSWORD"

rm -f ./signing-cert.pfx
```

## Signing MSIX packages

`msix` signs packages automatically by default:

- **Development / sideloading:** if you omit `--pfx`, DotnetPackaging generates a temporary self-signed certificate matching `--publisher`. Pass `--pfx` and `--pfx-password` to use your own certificate.
- **Microsoft Store:** you do not need to buy a code signing certificate. Pass `--for-store` with the identity and names of your app in Partner Center, and Microsoft Store replaces the package signature when you publish:

```bash
dotnetpackager msix from-project \
  --project ./src/MyApp/MyApp.csproj \
  --arch x64 \
  --output ./artifacts/MyApp.msix \
  --application-name "My reserved name" \
  --appId YOUR.PACKAGE.NAME \
  --version 1.0.0.0 \
  --icon ./icon.png \
  --for-store \
  --publisher "CN=YOUR-PARTNER-CENTER-PUBLISHER-ID" \
  --publisher-display-name "Your publisher name"
```

## A note on Windows SmartScreen

A valid Authenticode signature proves publisher identity and file integrity and removes "Unknown Publisher" warnings. However, Windows SmartScreen also relies on certificate and download reputation: newly issued standard certificates may still show a SmartScreen warning initially until the certificate builds reputation over time.
