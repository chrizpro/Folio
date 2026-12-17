# Opening and viewing

## Moving through a document

- Scroll with the mouse wheel or the scroll bar, or use **Previous** and **Next** on the Home tab
  (**Ctrl+Page Up** and **Ctrl+Page Down**).
- **Document → First page** and **Last page** jump to either end.
- Click a thumbnail in the **Pages** panel to go to that page.
- The status bar shows where you are, for example **Page 2 of 7**.

## Zoom

There are several ways to zoom, so use whichever is handy:

| How | What it does |
| --- | --- |
| **Ctrl + =** / **Ctrl + −** (or **Zoom in** / **Zoom out**) | Zoom in or out a step |
| **Ctrl+1** (**Actual**) | 100%, the page's real size |
| **Ctrl+2** (**Fit width**) | The page fills the width of the window |
| **Ctrl+0** (**Fit page**) | The whole page fits in the window |
| The zoom box on the Home tab | Type `150`, `150%`, `1.5x`, `width` or `page`, then press **Enter** |
| **− 91% +** in the status bar | Click the percentage for a list of sizes, Fit width and Fit page, or to type a value |

![The zoom menu in the status bar](/screenshots/zoom-menu.png)

## Reading modes

Choose how pages are laid out from the **View** tab, the **View** menu, or the three small buttons in the
bottom-right corner of the status bar.

- **Continuous**: one long column of pages. This is the default.
- **Book**: two pages side by side (1–2, 3–4, …), like an open book. An odd last page sits on the left, and a
  one-page document is centred.
- **Page**: one page at a time. Scroll past the end of the page and it turns to the next one.

<div class="screens">

![Book view: two pages side by side](/screenshots/book.png)

![Page view: one page at a time](/screenshots/page-mode.png)

</div>

## Outline

If the PDF has bookmarks (a table of contents), the **Outline** panel lists them. Click a chapter or section to
go there. The number on the right is its page.

![The Outline panel](/screenshots/outline.png)

You can also **Ctrl**- or **Shift**-click several sections and then choose **Read aloud** to hear just those
pages. See [Selecting and reading aloud](/guide/reading-aloud).

## Search

Press **Ctrl+F** (or click **Find**) to open the **Search** panel. Type a word or phrase and press **Enter**.

- Each match is listed with its page and the text around it. Click one to go there.
- Matches are highlighted on the page.
- Tick **Match case** to find only exact capitalization.

![Searching for "revenue"](/screenshots/search.png)

::: warning Scanned documents
Search, text selection, reading aloud and the assistant all need the PDF to contain real text. A scanned page
is just a picture of text, so there's nothing to find. Folio can't run OCR (text recognition) yet.
:::

## Panels you can hide

Want more room for the page? Use the **View** menu or tab:

- **Sidebar** hides the left panel (or click **✕** at its top right).
- **Inspector** hides the document details on the right.
- **Assistant** (**Ctrl+J**) shows or hides the chat panel.

## Recent files

**File → Open recent** lists the last 10 files you opened or saved. With the keyboard: **Alt+F**, **R**, then
**1** to **9**. The start screen shows the same list. If a file has been moved or deleted, Folio removes it from
the list when you pick it.

## Printing

Press **Ctrl+P**, click **Print** on the Home tab, or choose **File → Print…** to open the Print dialog.

![The Print dialog](/screenshots/print.png)

- **Printer**: lists the printers installed on Windows, with your default printer pre-selected and its current status shown underneath.
- **Pages**: print **All** pages, the **Current page**, the **Selected pages** from the Pages panel, or a **Custom** range such as `1-3, 5, 8-`.
- **Copies & Collate**: choose how many copies to print and whether multi-page copies should be collated (`1, 2, 3, 1, 2, 3`).
- **Color**: print in **Color** or **Black & white** (grayscale).
- **Scaling**: **Fit to page** scales pages to fill the printable area, **Shrink oversized pages** leaves smaller pages at 100%, and **Actual size (100%)** prints without scaling.
- **Orientation**: **Auto** matches each page's own portrait or landscape layout (useful for mixed-orientation documents), or force **Portrait** or **Landscape**.
- **Two-sided**: available when the selected printer supports automatic duplex (**Flip on long edge** or **Flip on short edge**).

Printing uses the pages in their current order and rotation, even if you haven't saved your edits yet.

## Document details

The **Document** panel on the right shows the title, author, subject and keywords. You can edit these; they're
written into the file when you save. Below them are facts about the file (when it was created, which program
made it, page count, size and folder) and the current page (number, paper size and any rotation).
