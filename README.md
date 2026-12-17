# Folio

A lightweight PDF workbench for Windows, macOS and Linux, built with C# and Avalonia 11: view, search and
organize PDFs.

**User guide: <https://chrizpro.github.io/Folio/>** (source in [`docs/`](docs), built with VitePress).

The look follows mockup B ("Workbench"): dark chrome, a ribbon of command tabs, a left rail
with Pages / Outline / Search, a document inspector on the right.

## Layout

| Project | What it holds |
| --- | --- |
| `src/Folio.Core` | Engine-neutral model: `IPdfEngine`/`IPdfDocument`, `IPdfWriter`, `IPdfComposer` + `PageSetup`/`TextMarkup` (creating PDFs), `IPdfSigner`/`ICertificateStore` (signing), `PagePlan`, `PageRangeParser`, zoom and page-stack layout math, `SerialWorkQueue`. No UI, no PDF library. |
| `src/Folio.Pdf` | The engines: `PdfiumEngine` (rendering, search, outline, metadata, signature checking via PDFiumCore), `PdfSharpWriter` (save, extract, combine, split), `PdfSharpComposer` (blank, pictures, text/Markdown, insert, page numbers, watermark), `PdfSharpSigner` + `SystemCertificateStore` (CAC/PIV and .pfx signing), `SystemFontResolver`. |
| `src/Folio.UI` | Avalonia app: `App`, `MainWindow`, view models (CommunityToolkit.Mvvm), `PageView` (lazy page rendering), themes and icons. |
| `src/Folio.Desktop` | Desktop entry point (`Folio.exe`). Debug builds include the inspector (Ctrl+Shift+F12). |
| `tests/*` | xUnit: Core logic, the real engines against generated PDFs (`MiniPdf`), and headless UI tests that drive `MainWindow`. |

## Commands

```
dotnet build Folio.slnx
dotnet test Folio.slnx
dotnet run --project src/Folio.Desktop -- "samples/Q3 Board Report.pdf"
```

Screenshots for design review (headless):

```
$env:FOLIO_SCREENSHOT_DIR = "$PWD/shots"; $env:FOLIO_SCREENSHOT_PDF = "$PWD/samples/Q3 Board Report.pdf"
dotnet test tests/Folio.UI.Tests --filter FullyQualifiedName~Screenshot
```

## How it works

- PDFium is not thread-safe: every call holds `PdfiumEngine.Sync`, and page renders go through one
  `SerialWorkQueue` thread, newest request first, so the page on screen wins while scrolling.
- Files are loaded into memory, so they are never locked and Save can overwrite them in place.
- The last 10 files opened or saved are listed under **File → Open recent** (Alt+F, R, then 1–9) and on the
  start screen, and kept in `%APPDATA%\Folio\settings.json`. A file that has gone missing is dropped when picked.
- Page edits (rotate, move, delete) are a `PagePlan` until Save; saving writes the plan with PDFsharp
  (atomically, via a temp file) and reopens the result.
- The viewer is a plain `StackPanel` of pages whose positions `PageStackLayout` computes exactly, so
  "which page is on screen" and "scroll to page N" never depend on virtualization estimates.

## Creating PDFs (Create tab)

- **Blank**, **Pictures** (JPEG/PNG/BMP/GIF/TIFF, one per page) and **Text** (`.txt` kept line by line;
  `.md` with headings, lists, quotes, code blocks and rules) open as new, unsaved tabs. Save asks where.
- **Paper** and **Layout** (Portrait, Landscape, Auto = each picture's page turns to suit it) apply to new pages.
- **Insert** a blank page, pictures or another PDF's pages after the current page; **Page numbers**
  ("Page n of N") and **Watermark** stamp every page. These edits go to a private working copy in
  `%TEMP%/Folio/working`; the real file changes only on Save.
- Title, Author, Subject and Keywords are editable in the inspector and written on Save.
- Text uses system fonts (Arial/Times/Consolas on Windows, Liberation or DejaVu on Linux) through `SystemFontResolver`.

## Signing (Sign tab)

- Folio lists the current user's certificates that have a private key and may sign. With a **CAC or PIV
  card** inserted, Windows (or ActivClient) puts the card's certificates there, so they appear marked
  *Smart card*; **Refresh** after inserting the card. **Load .pfx** signs with a certificate file instead.
- **Place signature**: drag a box on a page (a click gives a 3 × 1 in box; Esc cancels). **Sign invisibly**
  adds no visible block. Either way Folio asks where to save the signed copy, then switches to it.
- **Signature field** adds an empty "Sign here" block for someone to sign later: drag a box, optionally say
  who signs (shown under the line). It's a standard PDF signature field, so Acrobat and other readers offer to
  sign it too. Empty fields are listed in the **Signatures** panel with a **Sign** button (or click the box on
  the page); signing fills that field in place.
- Page edits, merges and splits now keep form fields as real fields (copying pages used to drop the form's
  field list).
- The signature is a detached CMS (PKCS #7, SHA-256, `adbe.pkcs7.detached`) made by .NET's `SignedCms`
  with the certificate's own key provider, so Windows shows the card's PIN prompt and the key never
  leaves the card. Intermediate certificates are embedded so other readers can build the chain.
- The **Signatures** panel checks every signature: the signed bytes, whether the file changed after signing,
  and whether the signer's certificate is trusted here. CAC signatures read "signer not trusted" until the
  DoD root certificates are installed (DISA InstallRoot).

## Page tools

- **Zoom box** (Home): type 150, 150%, 1.5x, `width` or `page` and press Enter.
- Status bar: **− 60% +** zooms; click the percentage for presets, Fit width/page, or to type any zoom.
  **↺ 90° ↻** turns just the current page in 90° steps (lossless, saved with the document).
- **Move up / down** glides the view after the moved page, so the reorder is visible even at high zoom.

## Selecting text and reading aloud

- **Select text** on a page by dragging. **Ctrl**-drag (or Ctrl-double/triple-click) adds another passage from
  any page; **Shift**-click extends the latest one; double-click selects a word, triple-click a paragraph.
  Ctrl+C copies the selection.
- **Read aloud** (Home or View tab, Ctrl+Shift+R) reads the selection, in the order you picked the passages;
  with no selection it reads the pages selected in the page strip, or from the current page on. The sentence
  being read is highlighted and kept in view; Pause/Stop are on the floating bar (Esc stops).
- Speech uses the Windows voices installed on the PC (SAPI): offline, no AI. Pick the voice and speed in
  settings (gear in the title bar) or on the View tab.
- In the **Outline** panel, Ctrl- or Shift-click chapters or sections, then **Read aloud** to hear just the pages they cover.
- The **Read** box (View tab, and settings) chooses what Read aloud reads: **What's selected** (the above),
  **From this page**, **Selected pages** (even one; Ctrl/Shift-click thumbnails) or **Outline sections** (picks
  count whichever panel is open). Choosing pages or sections opens that panel. The choice is remembered.

## Notes and highlights

- **Highlight** (Home, Ctrl+H) marks the selected text. **Note** (Ctrl+M) highlights the selection and opens its
  comment box; with nothing selected it pins a note to the page. Right-click a page for **Add note here**.
- The **Notes** panel (left rail) lists every note in page order: click a card to go there, type to comment,
  pick one of four colours, delete, or **Copy all** as Markdown. Clicking a note on the page opens its card.
- Notes are standard PDF highlight and text annotations, so Acrobat, Edge and other readers show them. They're
  saved with **Save**; page edits carry them along. Saving into a signed file breaks its signatures (you're asked).

## Reading modes (View tab and status bar)

- **Continuous** scrolls through every page. **Book** shows two pages side by side (1–2, 3–4, …; an odd last
  page sits on the left, and a one-page document is centred). **Page** shows one page at a time: scroll past the page's end and it turns to the next.
- The same three buttons sit in the bottom-right corner of the status bar.

## Settings

The gear in the title bar holds Folio's few settings, saved to `%APPDATA%\Folio\settings.json`:
appearance (Dark, Light or Match Windows), accent colour (presets or any #RRGGBB), read-aloud voice and speed, and the Codex CLI setup (path to
codex.exe, model, whether to use your own Codex config, **Sign in…** which runs `codex login`, and **Test**).

## Assistant (Ctrl+J)

A chat panel on the right, backed by the **Codex CLI** (`codex exec`), using whatever account `codex login`
signed in with. It summarizes the open PDF, answers questions with clickable page references, and can run
Folio commands (go to, find, zoom, select, rotate, move, delete — after asking —, extract, insert blank page,
page numbers, watermark, document properties). Commands change only the unsaved working copy.

- Folio sends the document text in the prompt (Codex gets no file or shell access). Long documents send
  the pages that best match the question; summaries send the start of every page.
- Your `~/.codex/config.toml` is ignored (unless you tick "Use my Codex config") so coding models and MCP
  servers don't get in the way; pick a model in settings (blank = Codex's default).
- Scanned PDFs without a text layer have nothing for the assistant to read (no OCR yet).

## Files PDFsharp can't parse

Some PDFs open fine in viewers but use syntax PDFsharp (the writer) rejects. When that happens Folio has
PDFium write a clean copy in memory and edits that instead; the file on disk is only read.

## Building a release and the installer

```powershell
./build/publish.ps1            # runs the tests, publishes, then builds the installer
./build/publish.ps1 -SkipTests
```

- The app goes to `artifacts/publish/win-x64`: self-contained win-x64, ReadyToRun, so users don't need .NET installed (~125 MB).
- The installer goes to `artifacts/installer/Folio-Setup-<version>.exe`. It needs [Inno Setup 6](https://jrsoftware.org/isdl.php); without it the script still publishes the app folder.
- The script is `installer/Folio.iss`. By default it installs per user with no admin rights, and offers "all users".
- Shortcuts: Start menu, plus an optional desktop icon.
- PDFs: it adds Folio to "Open with" for PDFs without taking over the default PDF app, and uninstalls cleanly. Settings in `%APPDATA%\Folio` are kept.
- The version comes from `Directory.Build.props`. Pass `-Version 1.2.3` to override it.
- On startup a splash shows while PDFium loads and the main window is built.

## Known limits (next steps)

- Signing writes a fresh copy, so signatures already in that file stop verifying (Folio warns first);
  there's no incremental "sign again" yet. No timestamp server (RFC 3161) or long-term validation data.
- Smart-card certificates are found through the Windows certificate store; on macOS/Linux use a .pfx file.

- Saving drops the document outline (PDFsharp import doesn't carry bookmarks yet).
- Search highlights assume pages without their own /Rotate.
- Password-protected files report an error instead of asking for the password.
- PDFiumCore ships natives for win-x64/x86, linux-x64 and osx-x64 only (no Apple Silicon/ARM yet).
- Not yet built: form filling, OCR for scanned pages.
- Text selection and highlights assume pages without their own /Rotate (same as search).

## License

Folio is released under the [MIT License](LICENSE). See [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md) for the licenses of bundled libraries and fonts (including PDFium, PDFsharp, Avalonia, and Inter).
