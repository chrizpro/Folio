# Known limits and FAQ

## Known limits

Folio is young. These are the gaps we know about:

- **Saving drops the outline** (bookmarks) of a document.
- **Password-protected PDFs** show an error instead of asking for the password.
- **No OCR**: scanned pages without a text layer can't be searched, selected, read aloud or used by the assistant.
- **No printing** yet, and **no form filling** (forms are kept intact, but you can't type into fields yet).
- **Pages with their own rotation**: search highlights and text selection may be offset on pages that are stored
  rotated in the file.
- **Signing**: no incremental "sign again", so signing a file that's already signed invalidates the earlier
  signatures (Folio warns you). No timestamp server or long-term validation data.
- **Platforms**: the installer is Windows-only. macOS and Linux builds work from source, but there is no Apple
  Silicon or ARM build yet, reading aloud is Windows-only, and smart cards are found through the Windows
  certificate store (use a `.pfx` file elsewhere).

## FAQ

### Does Folio send my documents anywhere?

No, except when you use the [assistant](/guide/assistant), which sends the document's text to the Codex CLI with
your own account. Viewing, editing, reading aloud and signing all happen on your computer.

### My CAC isn't listed in the Sign tab.

Make sure the card is fully inserted and your reader works (Windows should see the card's certificates), then
click **Refresh**. If you use ActivClient, check that it's running.

### Why does my signature say "signer not trusted"?

The document is intact, but this computer doesn't trust the certificate authority that issued your certificate.
For CAC certificates, install the DoD root certificates with DISA's InstallRoot tool.

### A PDF opens fine elsewhere but Folio complained while editing it.

Some PDFs use syntax that Folio's editing library rejects. When that happens Folio quietly makes a clean copy in
memory and edits that instead; the file on disk is only read. If it still fails, please
[open an issue](https://github.com/chrizpro/Folio/issues) with the error message.

### I changed something by mistake. Can I undo?

There's no undo yet, but nothing reaches the file until you save. Close the tab and choose not to save, then open
the file again.

### Where are my settings?

`%APPDATA%\Folio\settings.json`. Delete the file to go back to the defaults.

## Reporting a problem

Please [open an issue on GitHub](https://github.com/chrizpro/Folio/issues). It helps to include what you did,
what you expected, the message Folio showed, and (if you can share it) a PDF that shows the problem.
