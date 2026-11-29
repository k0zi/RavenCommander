# Third-party notices

RavenCommander's own source code is licensed under the MIT License (see `LICENSE`); its icon and header images are
the author's own work.
The release packages (.deb, .rpm) and the self-contained build also redistribute the third-party components
listed below. These components keep their own licenses, and the full license texts are in `licenses/`.
Listing them here does not relicense them or imply endorsement.

## Redistributed libraries (self-contained linux-x64 / linux-arm64 build)

| Component | Source | License / local copy |
| --- | --- | --- |
| .NET runtime and libraries, incl. Microsoft.Extensions.DependencyInjection.Abstractions, Microsoft.Extensions.Logging.Abstractions | https://github.com/dotnet/runtime | MIT: licenses/dotnet-runtime-MIT.txt; upstream component notices: licenses/dotnet-runtime-THIRD-PARTY-NOTICES.txt |
| Avalonia (Avalonia, Avalonia.Desktop, Avalonia.X11, Avalonia.FreeDesktop, Avalonia.FreeDesktop.AtSpi, Avalonia.Skia, Avalonia.HarfBuzz, Avalonia.Themes.Fluent, Avalonia.Fonts.Inter, Avalonia.Remote.Protocol, Avalonia.Native, Avalonia.Win32) | https://github.com/AvaloniaUI/Avalonia | MIT: licenses/Avalonia-MIT.txt; notice: licenses/Avalonia-NOTICE.txt |
| AvaloniaEdit (Avalonia.AvaloniaEdit; text editor, based on AvalonEdit) | https://github.com/AvaloniaUI/AvaloniaEdit | MIT: licenses/AvaloniaEdit-MIT.txt |
| Inter font (bundled by Avalonia.Fonts.Inter) | https://github.com/rsms/inter | OFL-1.1: licenses/Inter-OFL-1.1.txt |
| Symbols Nerd Font (Nerd Fonts v3.5.1, file icons of the panels; bundled unmodified in the application assembly) | https://github.com/ryanoasis/nerd-fonts | MIT: licenses/NerdFonts-MIT.txt; glyphs from icon sets under MIT, Apache-2.0, CC BY 4.0 (Codicons, Font Awesome) and OFL-1.1 (Pomicons, Weather Icons): licenses/NerdFonts-icon-sets.txt |
| SkiaSharp (SkiaSharp, SkiaSharp.NativeAssets.Linux) incl. native Skia | https://github.com/mono/SkiaSharp | MIT: licenses/SkiaSharp-MIT.txt; upstream component notices: licenses/SkiaSharp-THIRD-PARTY-NOTICES.txt |
| HarfBuzzSharp (HarfBuzzSharp, HarfBuzzSharp.NativeAssets.Linux) incl. native HarfBuzz | https://github.com/mono/SkiaSharp | MIT: licenses/HarfBuzzSharp-MIT.txt; upstream component notices: licenses/HarfBuzzSharp-THIRD-PARTY-NOTICES.txt |
| MicroCom.Runtime | https://github.com/kekekeks/MicroCom | MIT: licenses/MicroCom-MIT.txt |
| KD.Avalonia.Rice | NuGet: KD.Avalonia.Rice | MIT: licenses/KD.Avalonia.Rice-MIT.txt; upstream component notices: licenses/KD.Avalonia.Rice-THIRD-PARTY-NOTICES.txt |
| Material.Icons, Material.Icons.Avalonia | https://github.com/SKProCH/Material.Icons, https://github.com/AvaloniaUtils/Material.Icons.Avalonia | MIT: licenses/Material.Icons-MIT.txt, licenses/Material.Icons.Avalonia-MIT.txt |
| Material Design Icons (icon data inside Material.Icons) | https://github.com/Templarian/MaterialDesign | Pictogrammers Free License / Apache-2.0: licenses/MaterialDesignIcons-Pictogrammers-Free-License.txt, licenses/Apache-2.0.txt |
| CommunityToolkit.Mvvm | https://github.com/CommunityToolkit/dotnet | MIT: licenses/CommunityToolkit-MIT.txt; upstream component notices: licenses/CommunityToolkit-THIRD-PARTY-NOTICES.txt |
| SharpCompress | https://github.com/adamhathcock/sharpcompress | MIT: licenses/SharpCompress-MIT.txt |
| FluentFTP | https://github.com/robinrodricks/FluentFTP | MIT: licenses/FluentFTP-MIT.txt |
| SSH.NET | https://github.com/sshnet/SSH.NET | MIT: licenses/SSH.NET-MIT.txt; upstream component notices: licenses/SSH.NET-THIRD-PARTY-NOTICES.txt |
| BouncyCastle.Cryptography (dependency of SSH.NET) | https://github.com/bcgit/bc-csharp | MIT: licenses/BouncyCastle-MIT.txt |
| Tmds.DBus.Protocol | https://github.com/tmds/Tmds.DBus | MIT: licenses/Tmds.DBus-MIT.txt |

## Not redistributed

The following are used only to build or test RavenCommander and are not included in the packages:
Nerdbank.GitVersioning, Microsoft.NET.ILLink.Tasks, Avalonia.BuildServices, Avalonia.Headless, Avalonia.Headless.XUnit,
xunit.v3 (and its runner, assert, analyzers and extensibility packages), xunit.runner.visualstudio, Microsoft.NET.Test.Sdk,
Microsoft.Testing.* and Microsoft.TestPlatform.*, Microsoft.CodeCoverage, Microsoft.ApplicationInsights,
Microsoft.Bcl.AsyncInterfaces, Microsoft.Win32.Registry, Newtonsoft.Json, nfpm (packaging tool, downloaded at build time).
Platform packages for other operating systems (Avalonia.Angle.Windows.Natives, SkiaSharp/HarfBuzzSharp NativeAssets for
Windows, macOS and WebAssembly) are restored but not part of the Linux output.

The test fixtures use pyftpdlib (FTP test server) and the system's OpenSSH server only at test time.

At run time the program can call external programs that are installed on the system, but does not ship them:
7-Zip (`7z`, for 7z, password-protected and multi-volume archives), the CUPS `lp` command (printing), `ssh-agent`
(SFTP keys), `xdg-open` and the desktop's MIME applications. The accessibility test uses Xvfb, at-spi2-core and
python3-gi only at test time.

## Maintenance

When you add copied code or assets, or change the dependencies, record the source, version, author and license here,
and update the license copies in `licenses/`. Before a release, check the publish output
(`dotnet publish src/RavenCommander.Desktop -r linux-x64 --self-contained`) for new native libraries, and run
`python3 -I ~/.claude/skills/dotnet-third-party-licenses/scripts/license-audit.py . --publish-dir <dir>`.
