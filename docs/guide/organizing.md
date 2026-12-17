# Organizing pages

The **Organize** tab holds everything for rearranging pages and splitting or merging files.

![The Organize tab with page 3 turned](/screenshots/organize.png)

::: tip Nothing is final until you save
Page changes are kept as a plan until you press **Save** (**Ctrl+S**) or **Save as**. The tab shows a dot and
the status bar says **Unsaved changes** while you have some. Close without saving and the file is untouched.
:::

## Choosing pages

Most Organize commands work on the **pages selected in the Pages panel**. If none are selected, they work on the
current page.

- Click a thumbnail to select it.
- **Ctrl**-click to add or remove single pages.
- **Shift**-click to select a run of pages.

## Rotate

- **Rotate left** (**Ctrl+[**) and **Rotate right** (**Ctrl+]**) turn the selected pages 90°.
- To turn just the page you're looking at, use **↺** and **↻** in the status bar. The number between them
  shows how far the page is turned.

Rotation is lossless: Folio changes the page's orientation setting and doesn't re-render the contents.

## Move

**Move up** and **Move down** move the selected pages one place earlier or later. The view follows the moved
page, so you can see where it went even when zoomed in.

## Delete

**Delete** removes the selected pages. You can also press the **Delete** key while the Pages panel has focus.

## Extract

**Extract** saves the selected pages as a new PDF. Folio asks where to save it. The original file isn't changed.

## Combine files

**Combine** (also on the Create tab, the File menu and the start screen) merges several PDFs into one. Pick the
files, and the combined document opens in a new tab, ready to save.

To add another PDF's pages into the document you're working on instead, use
**Create → Insert PDF** (see [Creating PDFs](/guide/creating#insert-pages)).

## Split

Type the ranges you want in the box on the Organize tab, then press **Enter** or click **Split**. Folio writes
one PDF for each range.

| You type | You get |
| --- | --- |
| `1-4, 5-12, 13-` | Pages 1–4, pages 5–12, and page 13 to the end |
| `1, 3, 5-6` | Page 1, page 3, and pages 5–6 |
| `every 2` | A file for every two pages: 1–2, 3–4, 5–6, … |

## Forms and notes are kept

Rotating, moving, deleting, combining and splitting keep form fields working as real fields, and notes and
highlights travel with their pages.

::: warning
Saving currently drops the document's outline (bookmarks). See [Known limits](/reference/faq#known-limits).
:::
