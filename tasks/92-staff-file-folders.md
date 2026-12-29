---
title: 'Staff create folders, rename and delete their own'
purpose: 'Checklist for letting teachers organise the staff file area without asking the office.'
description: >-
  Today only admins can create, rename or delete folders under Filer, so a
  teacher has to ask the office for every folder. Staff may create folders,
  and rename or delete folders they created. Needs a creator column on
  SchoolFileFolder, so a migration.
status: 'Ready'
---

# Staff create folders, rename and delete their own

## TL;DR

- Decided by Niels (2026-12-22, PR #229 review): any staff member may create a folder. Rename and delete only folders they created. Admins can still do everything.
- Today `POST`, `PUT` and `DELETE` on `/api/v1/files/folders` in `FilesController` are `[Authorize(Roles = Roles.Admin)]`, and `FileSystemBrowser` shows **Ny mappe** only to admins.
- Board files (`/api/v1/board-files`) are out of scope.
- Size S–M. Owner: Agent. The migration needs Niels's `migration-reviewed` label.

## Decided (Niels, 2026-12-29)

- Deleting your own folder when it holds files someone else uploaded is **blocked** with a message: "Mappen indeholder filer fra andre. Bed kontoret slette den." Subfolders count too. Admins can still delete it.

## Steps

- [ ] Add `CreatedByKeycloakSubject` (nullable) to `SchoolFileFolder` with `/add-migration`. Existing folders get null and stay admin-only.
- [ ] Move folder create, rename and delete into a `SchoolFileFolderService` (or the existing files service, if one owns folders by then), per AGENTS.md. The controller passes `User.GetKeycloakSubject()` and whether the caller is admin.
- [ ] Create: staff and admin. Rename and delete: admin, or staff whose subject matches the creator. Anything else returns a failure the controller maps to 403.
- [ ] Return `canEdit` per folder in the folder DTO, so the UI shows rename and delete only where they work. Regenerate the client with `/codegen`.
- [ ] `FileSystemBrowser`: show **Ny mappe** to staff, rename and delete where `canEdit`.
- [ ] Update [AUTHORIZATION.md](../docs/AUTHORIZATION.md) (the `/api/v1/files` row) and the help article [filer-upload.md](../api/Skoleoverblikket.Api/HelpArticles/filer-upload.md), which says only the office can create folders.
- [ ] Integration tests: staff creates a folder; staff renames and deletes their own; staff gets 403 on another's folder and on a folder with no creator; admin can do all of it.
- [ ] `/verify` and `/test` pass.
