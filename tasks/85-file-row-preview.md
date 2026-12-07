---
title: 'Preview a file by clicking its row, and fix jpg preview'
purpose: 'Make clicking anywhere on a file row in /filer open the preview, and make image previews actually show the image.'
description: >-
  On /filer only folder rows are clickable; a file opens its preview only from
  the name button or the "Vis" menu. Image previews of jpg files also don't
  show on production. The cause is not known yet: the content type mapping and
  CSP look fine, so diagnose on prod first.
status: 'Proposed'
---

# Preview a file by clicking its row, and fix jpg preview

## TL;DR

- Two bugs on [/filer](https://skoleoverblikket.dk/filer), reported 2026-12-07:
  1. Clicking a file row does nothing. Only the file name button and the "Vis" menu item open the preview. Hanne expects the whole row to work, as it does for folders.
  2. Previewing a `.jpg` doesn't show the image.
- Size S. Owner: Agent (needs a prod or Staging login to reproduce bug 2).

## What we know

- **Bug 1**: [FileSystemBrowser.tsx](../web/src/components/files/FileSystemBrowser.tsx) passes `isRowClickable={(e) => e.kind === 'folder' && ...}` and `onRowClick` handles folders only. File rows need the same, calling `openPreview(e.file)`. The name is already a `<button>`; check that DataTable doesn't nest a second button around it (see the comment at the folder cell).
- **Bug 2**, ruled out by reading the code:
  - `FileUploadService.ResolveContentType` maps `.jpg` and `.jpeg` to `image/jpeg` ([FileExtensions.cs](../api/Skoleoverblikket.Api/Storage/FileExtensions.cs)), so `FilePreviewModal` takes the `isImage` branch and renders `<img src={url}>`.
  - [nginx.conf](../web/nginx.conf) sets no `img-src` or `default-src`, so CSP doesn't block it.
- **Bug 2**, still to check on prod with DevTools open:
  - The `<img>` request for the file's public URL (`S3ObjectStorage.BuildPublicUrl`): status code, response `Content-Type`, and whether the object is publicly readable. A 403 from the bucket would explain it.
  - The stored `ContentType` of the failing file. Files uploaded before the extension map existed, or with an upper-case or unusual extension (`.JPG`, `.jfif`), may be `application/octet-stream`, which falls through to the "no preview" branch.
  - Whether png previews work. If they do, it's jpg-specific (content type or the object's metadata); if not, it's the URL or bucket access.
  - Board files (`/board-files`) share the same component; check them too.

## Plan

1. Reproduce bug 2 on prod and record the cause in this file.
2. Fix the cause. If it's a stale `ContentType` on existing rows, fix it without editing old migrations (a new migration or a one-off data fix) and make the preview fall back to the file extension when the stored type is `application/octet-stream`.
3. Make file rows clickable and open the preview.
4. If you change preview logic, keep `/filer`'s data-testids stable for existing e2e.

## Testing

- Playwright: in the existing files flow, upload a small jpg, click its row (not the name), and assert the preview modal shows an `<img>` that has loaded (`naturalWidth > 0`). Add `data-testid`s as needed.
- An integration test only if the fix is server-side (for example the content type stored for `.JPG`).

## Done when

- Clicking anywhere on a file row in /filer opens the preview, on laptop and phone.
- A jpg uploaded on prod shows in the preview.
- The cause of bug 2 is written down here before the file moves to completed/.
