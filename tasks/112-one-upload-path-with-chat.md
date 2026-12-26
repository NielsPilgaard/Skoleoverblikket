---
title: 'One upload path, klassechat included'
purpose: 'Extend task 79 phase 3 so klassechat attachments use the same upload, quota and checks as staff and board files.'
description: >-
  Staff files, board files and klassechat each repeat the upload steps, with
  different quota sums and only klassechat checking that the file arrived. One
  service offers start and confirm for all three, and the web uses one upload
  function.
status: 'Ready'
---

# One upload path, klassechat included

## TL;DR

- Found in the 2026-12-26 architecture review. [79](79-architecture-deepening-round-1.md) phase 3 covers staff and board files. This task adds klassechat and settles the differences.
- Do it in the same PR as 79 phase 3, or right after.
- Size S on top of 79 phase 3. Owner: Agent.

## What differs today

| | Staff files | Board files | Klassechat |
|---|---|---|---|
| Checks that the file arrived in storage | No | No | Yes |
| Counts against the 100 GB quota | Staff files | Board files | Klassechat + staff files |
| Uses [upload.ts](../web/src/api/upload.ts) (progress, stall timeout) | Yes | Yes | No |

[FileUploadService.cs](../api/Skoleoverblikket.Api/Services/FileUploadService.cs) has 15 public methods, and each controller combines them itself.

## Steps

- [ ] The upload service offers two operations, start and confirm. Size limit, quota, file type, signed token, expiry and the arrival check are inside. Each feature passes its storage prefix, allowed types and how to create its row.
- [ ] Confirm checks that the file arrived with the right size, for all three.
- [ ] One quota: staff files, board files and klassechat attachments count together against the 100 GB. Update [PRICING.md](../docs/PRICING.md) if it says otherwise.
- [ ] Keep klassechat's list of allowed types and its cleanup of unused attachments (`ClassChatAttachmentSweeper`).
- [ ] [ClassChatPage.tsx](../web/src/pages/ClassChatPage.tsx) uses `upload.ts` instead of its own `fetch`, and shows progress.
- [ ] Integration tests for all three: too large, quota reached across features, confirm without an uploaded file.

## Done when

Only the upload service signs or checks upload tokens, and `/verify` and `/test` pass.
