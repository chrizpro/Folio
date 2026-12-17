# Building from source

## Requirements

- The [.NET 10 SDK](https://dotnet.microsoft.com/download).
- Windows, macOS (Intel) or Linux (x64).
- Optional, for the Windows installer: [Inno Setup 6](https://jrsoftware.org/isdl.php).

## Build and run

```sh
git clone https://github.com/chrizpro/Folio.git
cd Folio
dotnet build Folio.slnx
dotnet run --project src/Folio.Desktop -- "samples/Q3 Board Report.pdf"
```

Run the tests with `dotnet test Folio.slnx`.

## Make a release build and installer (Windows)

```powershell
./build/publish.ps1            # runs the tests, publishes, then builds the installer
./build/publish.ps1 -SkipTests
./build/publish.ps1 -Version 1.2.3
```

- The app goes to `artifacts/publish/win-x64`. It's self-contained, so users don't need .NET installed.
- The installer goes to `artifacts/installer/Folio-Setup-<version>.exe`. Without Inno Setup the script still
  publishes the app folder.

## Working on this guide

The guide lives in `docs/` and is built with [VitePress](https://vitepress.dev). It's published to GitHub Pages
automatically when changes reach `main`.

```sh
cd docs
npm install
npm run docs:dev      # live preview at http://localhost:5173/Folio/
```

The screenshots are rendered from the app itself, using the sample PDF, by a headless test:

```powershell
$env:FOLIO_DOCS_SHOTS = "$PWD/docs/public/screenshots"
dotnet test tests/Folio.UI.Tests --filter FullyQualifiedName~DocsScreenshot
```

Re-run it after changing the UI so the pictures stay current.
