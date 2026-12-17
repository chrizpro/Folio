# Assistant

The assistant is an optional chat panel that can summarize the open PDF, answer questions about it, and carry
out Folio commands for you. Open it with **Ask AI** on the Home tab or **Ctrl+J**.

![The assistant summarizing the sample report](/screenshots/assistant.png)

## What you need

The assistant uses the **Codex CLI** from OpenAI, with your own account. Folio doesn't include an AI service of
its own, and everything else in Folio works without it.

1. Install the Codex CLI (see OpenAI's instructions for `codex`).
2. In Folio's [settings](/guide/settings), under **Assistant (Codex CLI)**, click **Sign in…**. This runs
   `codex login` in a window so you can sign in.
3. Click **Test** to check that it works.

If Folio can't find `codex.exe` on its own, type its path in settings.

## What you can ask

Start with one of the buttons (**Summarize this PDF**, **Key points**, **Explain this page**,
**What's on each page?**) or type your own question. Page references in answers are buttons: click one to go there.

You can also tell it what to do, for example:

- "Go to the hiring plan."
- "Find every mention of runway."
- "Rotate page 3." / "Move page 7 to the front."
- "Delete the last page." (it asks first)
- "Extract pages 2 to 4." / "Insert a blank page after page 5."
- "Add page numbers." / "Add a DRAFT watermark."
- "Set the title to Q3 Board Report."

Commands change only the unsaved working copy, the same as doing them yourself. Nothing is written to disk until
you save.

## Privacy

- Folio sends the **document's text** in the prompt. Codex gets no access to your files or a shell.
- For long documents Folio sends the pages that best match your question; for a summary it sends the start of
  every page.
- Use the **⟲** button at the top of the panel to start a new conversation.

Don't use the assistant on documents you aren't allowed to share with an online AI service.

## Options

In settings:

- **Model**: leave blank for Codex's default, or type a model name.
- **Use my Codex config**: off by default, so your `~/.codex/config.toml` (coding models, MCP servers) doesn't
  get in the way. Tick it to use your own setup.

::: info Scanned PDFs
A scanned page has no text for the assistant to read. Folio can't run OCR yet.
:::
