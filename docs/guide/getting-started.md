# Install and first look

## Install on Windows

1. Go to the [Releases page](https://github.com/chrizpro/Folio/releases) and download `Folio-Setup-<version>.exe`.
2. Run it. By default it installs **for you only** and doesn't need administrator rights; you can choose
   **all users** instead.
3. Pick whether you want a desktop icon. Folio always gets a Start menu shortcut.

The installer includes everything Folio needs, so you don't have to install .NET or anything else first.

::: tip Folio doesn't take over your PDFs
The installer adds Folio to **Open with** for PDF files, but it doesn't make itself your default PDF app. To
open a PDF in Folio, right-click it and choose **Open with → Folio**. If you'd like Folio to be the default,
pick **Choose another app** there and tick **Always use this app**.
:::

**Uninstalling:** use **Settings → Apps** in Windows. Your settings in `%APPDATA%\Folio` are left in place in
case you reinstall; delete that folder if you want them gone.

::: info No release listed yet?
If the Releases page is empty, you can [build Folio from source](/reference/building) in a few minutes.
:::

### macOS and Linux

Folio is built with a cross-platform toolkit and runs on macOS (Intel) and Linux (x64) when
[built from source](/reference/building). There is no installer for them yet, and a few features are Windows-only:
printing, reading aloud (it uses Windows voices) and finding smart-card certificates (use a `.pfx` file instead).

## The Folio window

![The Folio window with a document open](/screenshots/overview.png)

From top to bottom:

- **Title bar**: the file name, and on the right the **settings** gear (theme, colour, voice and assistant).
- **Menu bar**: File, View, Document, Sign and Help. Every command is in a menu, so you can also reach them with
  the keyboard: press **Alt** and the underlined letter.
- **Ribbon**: five tabs of buttons.
  - **Home**: open, save and print, zoom, previous and next page, find, read aloud, highlight, note, and the assistant.
  - **Create**: new PDFs from pictures, text or a blank page; insert pages, page numbers and watermarks.
  - **Organize**: rotate, move, delete and extract pages; combine and split files.
  - **Sign**: choose a certificate, place a signature or a signature field, and check signatures.
  - **View**: reading mode, panels, page navigation, and read-aloud voice and speed.
- **Left rail and panel**: the icons switch the panel between **Pages** (thumbnails), **Outline** (chapters),
  **Search**, **Signatures** and **Notes**. The two icons at the bottom of the rail show or hide the document
  details on the right and the assistant.
- **Document tabs**: each open file gets a tab. A dot on the tab means it has unsaved changes.
- **Details (inspector)**: title, author, subject and keywords (you can edit these), plus file and page facts.
- **Status bar**: current page, zoom (**− 91% +**), a page-rotation control (**↺ 0° ↻**), messages, whether the
  file is saved, and three reading-mode buttons in the corner.

## Opening your first file

![The start screen with recent files](/screenshots/start.png)

When nothing is open, Folio shows a start screen. You can:

- click **Open PDF…** or press **Ctrl+O**,
- drag one or more PDFs from File Explorer anywhere onto the window,
- pick a file from the **Recent** list (the last 10 files you opened or saved), or
- click **Combine files…** to merge several PDFs into one.

You can have several files open at once, each in its own tab. Close a tab with its **✕** or **Ctrl+W**.

## How saving works

Folio works on a copy in memory. When you rotate, move or delete pages, add notes, insert pages or stamp a
watermark, **the file on disk doesn't change until you save**.

- **Save** (**Ctrl+S**) writes the changes back to the same file. Folio writes to a temporary file first and
  swaps it in, so a failed save can't leave you with half a file.
- **Save as** (**Ctrl+Shift+S**) writes a copy somewhere else and switches to it.
- Folio doesn't lock files it has open, so other programs can still read them, and Folio can save over them.

If you close a tab with unsaved changes, Folio asks first.

Next: [Opening and viewing](/guide/viewing).
