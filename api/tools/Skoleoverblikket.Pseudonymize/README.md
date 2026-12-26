# Pseudonymiser for school files

Swaps the names, initials, contact details and school details in a school's sample files for random identifiers, so a Scaleway model can help us read a new format or do a migration without seeing who anyone is. The rules for when that is allowed: [ai-data-boundary](../../../docs/adr/ai-data-boundary.md), decision 8.

It runs only on your machine and has no network code. Run it **in your own terminal, never through Claude**: it prints real names. It refuses to start inside Claude Code.

## Before you start

- An existing customer has **Tillad AI-funktioner** on. A yes in an email isn't enough. A school that isn't a customer yet has said yes to AI help in its request.
- The school has accepted databehandleraftale 1.3 or later, the first version that covers migration help.
- The original files are on an encrypted disk, outside any git repo and any synced folder.
- For scanned PDFs only: [Tesseract](https://tesseract-ocr.github.io/tessdoc/Installation.html) with the `dan` and `osd` models, and Poppler (`pdftoppm`), on PATH.

## Steps

Build once, then use the short name `pseudonymize` below. On Windows:

```powershell
dotnet build api/tools/Skoleoverblikket.Pseudonymize -c Release
Set-Alias pseudonymize "$PWD/api/tools/Skoleoverblikket.Pseudonymize/bin/Release/Skoleoverblikket.Pseudonymize.exe"
```

On Linux and macOS:

```bash
dotnet build api/tools/Skoleoverblikket.Pseudonymize -c Release
alias pseudonymize="$PWD/api/tools/Skoleoverblikket.Pseudonymize/bin/Release/Skoleoverblikket.Pseudonymize"
```

1. **Create a key** for the school. The short name is your own choice.

   ```powershell
   pseudonymize init laerkely
   ```

2. **Add the names.** Use our own export (**Hent alt** under Eksporter), the school's staff list as CSV, or type them. `--rooms` also replaces room names from the export.

   ```powershell
   pseudonymize names laerkely --from export.zip --rooms
   pseudonymize names laerkely --from personale.csv
   pseudonymize names laerkely --from -
   ```

   Typed lines are `rolle;navn;initialer;email`. Always add the school's own details too, because the export has no address:

   ```text
   lærer;Hanne Jensen;HJ;hj@example.dk
   skole;Lærkely Friskole
   domæne;example.dk
   adresse;Skolevej 12, 8450 Hammel
   ```

3. **Scan** the files for names the key doesn't have. It asks about every word with a capital letter that isn't an ordinary schedule word. Say who it is, or `i` to ignore it.

   ```powershell
   pseudonymize scan laerkely skema1.xlsx skema2.pdf
   ```

4. **Apply.** The output folder must be new and outside any git repo. The files are checked before they are written, and nothing is written if the check finds something real. It can't find everything, so step 5 is not optional.

   ```powershell
   pseudonymize apply laerkely skema1.xlsx skema2.pdf --out C:/migrering/laerkely-ud
   ```

5. **Look the files through yourself.** See [what it can't find](#what-it-cant-find).
6. **Give the output to the Scaleway model.** Never to Claude, GitHub or another AI: it is still personal data, because we hold the key.
7. **Restore** the real names in what the model made (`.json`, `.csv`, `.txt`). It stops if the model made up an identifier, or if the result has random initials that were drawn again since.

   ```powershell
   pseudonymize restore laerkely migration.json
   ```

8. **Forget** the school when the reader has shipped or the migration is done. This permanently deletes the key and the original files it lists.

   ```powershell
   pseudonymize forget laerkely
   ```

   Delete these yourself, because `forget` doesn't:

   - Files you only gave to `scan`, never to `apply` or `names`.
   - Originals that have changed since. It names them.
   - The output folder, what the model made, and the `.restored` file, which has real names.

`verify <school> <folder>` runs the check from step 4 again, for example after you edited a file.

## What becomes what

| Real | Becomes |
|---|---|
| A person | `Lærer-014`, `Pædagog-003`, `Vikar-021`, `Elev-0041`, `Forælder-0102`, `Bestyrelse-007`. The same in every file. |
| A first name or surname several people have | `Navn-023` |
| Initials | Random ones of the same length: `HMK` → `QXV` |
| Staff email | `laerer-014@skole-a.invalid` |
| The school and its domain | `Skole-A`, `skole-a.invalid` |
| Rooms (only with `--rooms`) | `Rum-012` |
| Other emails, phone numbers, CPR numbers, addresses | `[fjernet]` |
| Klasser, fag, times | Unchanged |

CSV stays CSV. Excel keeps its values, formatting and layout, hidden sheets included; formulas become their results, and comments, pictures, links, headers and document properties are left out. A PDF becomes the text the schedule import would read. Files are named `fil-01`, `fil-02` and so on, because a file name can hold a name.

## What it can't find

- Names that aren't in the key and are written without a capital letter ("spørg hanne").
- Names and initials run together with another word in lower case ("tavlehanne"). It does find them next to a schedule word ("skemahanne").
- Initials with only one letter. `names` says so when the list has them.
- Things that point to a person without naming them: a birthday, an illness, "the new music teacher".
- Names spelled in a way neither the key nor `scan` shows you. `scan` does ask about a scanner's misreadings, such as "Hannc": answer with the real name, `l Hanne Jensen`.

It replaces too much rather than too little. If a pupil is called Maj, the month becomes that pupil's identifier as well, and a teacher with the initials DA takes the fag code DA along. `restore` turns initials back exactly, and a name into the person's full name.

Only one command at a time can run for a school.

## Where the key is

In `%LOCALAPPDATA%/Skoleoverblikket/pseudonym/<school>/key.json`. Set `PSEUDONYMIZE_HOME` to use another folder. The key is not encrypted, so the disk must be.
