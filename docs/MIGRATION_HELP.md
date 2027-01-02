---
title: 'Migration help runbook'
description: >-
  Step by step for doing a school's free migration (gratis flyttehjælp):
  reply, check access, receive the schema file, fill in the migration template,
  apply it to their tenant with the migrate CLI, check it, hand over, and have the school remove our support login. Ready-to-copy Danish email templates.
  Students and parents are always pasted in by the school.
status: 'Living'
purpose: 'Lets anyone do a migration the same way every time, with no memory of the last one (task 56).'
---

# Migration help runbook

## TL;DR

A request arrives as an email to kontakt@ with the subject `Flyttehjælp: {skole} (fra {system})`. Reply with template A within 1–2 working days. The school invites `support+<slug>@skoleoverblikket.dk` as administrator and sends its current schema. We fill in the Excel template and run `validate` → `plan` → `apply` with the [migrate CLI](#the-migrate-cli), check the conflicts, delete everything we received and send template C. The school pastes in students and parents itself. The school removes the support login; after 14 days, remind them if it's still there. Why it's free and why the school keeps child data in its own hands: [switching-from-existing-systems](adr/switching-from-existing-systems.md), [task 56](../tasks/56-free-migration-help.md) D2–D6.

## What we do and don't do

| We set up | The school does | Not moved |
|---|---|---|
| Ringetider/lektioner, lokaler, fag, medarbejdere, klasser, the weekly schema | Students and parents, pasted in at **Importer data** (we can help on a 30-minute video call) | Message history, old ugeplaner, fraværshistorik, files |

This split is about GDPR and the children's privacy: child data stays in the school's hands and never travels by email or sits in our inbox. Say so when a school asks why. Never accept a file of students, parents or CPR numbers. If one arrives anyway, delete it without opening it further and tell the school (template D).

## Steps

1. **Reply** within 1–2 working days with [template A](#a-first-reply). Fill in the school's slug (from the signup, or ask them to sign up first at app.skoleoverblikket.dk/signup).
2. **Check preconditions** before touching their data:
   - The school has accepted the databehandleraftale (signup does this; the admin dashboard shows a banner if not).
   - The invitation to `support+<slug>@skoleoverblikket.dk` has arrived in the `support@` mailbox (OVHcloud). Every `support+<anything>@` address must reach it: send a test before relying on it. Accept it and set a password from the password manager.
   - The school has then given the support user **Administratoradgang** (an admin can only tick it once the invitation is accepted). Remind them if not.
3. **Receive files** into `~/skoleoverblikket-migrations/<slug>/` on an encrypted disk. Never in the repo, never pasted into Claude, ChatGPT or another AI tool. The only AI that may help is a Scaleway model, and only with files that have been through the [local pseudonymiser](../api/tools/Skoleoverblikket.Pseudonymize/README.md). Only when the school has accepted databehandleraftale 1.3 or later, the first version that covers it ([89](../tasks/89-dpa-v1-2.md)). The folder is excluded from any sync or backup outside the EU (OneDrive, iCloud, Google Drive, Dropbox and similar are out unless set to EU data residency).
4. **Set up** with the [migrate CLI](#the-migrate-cli), from `web/`. `<dir>` is the school's folder from step 3.
   1. `npm run migrate -- template <dir>/skabelon.xlsx` writes an Excel file with one sheet each for ringetider, lokaler, fag, medarbejdere, klasser, skemaer and lektioner. Fill it in from what the school sent. Rows that start with "Eksempel" are skipped. Leave an e-mail empty if the school hasn't given one. A lektion can have several people, separated by `;`.
   2. `npm run migrate -- from-xlsx <dir>/skabelon.xlsx <dir>/<slug>.migration.json`
   3. `npm run migrate -- validate <dir>/<slug>.migration.json` checks the file without logging in. Fix what it lists in the Excel file and repeat from 2.
   4. Turn on the login client in Keycloak ([Migration CLI login](DEPLOYMENT.md#migration-cli-login)).
   5. `npm run migrate -- plan <dir>/<slug>.migration.json` shows what will be created (`+`), changed (`~`) and left alone (`=`). Approve the login in a browser where you are logged in as `support+<slug>@skoleoverblikket.dk`. Check the school's name on the first line, and read every `~`: it changes something the school already had.
   6. `npm run migrate -- apply <dir>/<slug>.migration.json --school <slug>` does it. If it stops, fix the cause and run it again: it continues where it stopped.
   7. Turn the login client off again.

   A klasse's schedule that is long to type can be read from the school's file instead: leave its lektioner out, and after `apply` open its schema under **Klasser** and use **Importer skema**. It uses AI, so the school must have **Tillad AI-funktioner** on under **Indstillinger**; ask before turning it on for them.

   From Untis, skip the CLI: **Importer data** → Skema takes the whole school at once from GPU001 and GPU003 to GPU006 ([help article](../api/Skoleoverblikket.Api/HelpArticles/skema-untis.md)). It creates missing klasser, fag, medarbejdere and lokaler, and needs the ringetider first (**Indstillinger** → **Skoledag**). Refuse files about students.
5. **Check**: `apply` ends with `0 oprettes, 0 rettes` and the conflicts per schema. A lektion two klasser have together shows as a conflict, which is fine. The hours per fag and klasse (**Eksporter** → timer fordelt på fag og klasse) roughly match the source. Note anything you couldn't place for the hand-over email.
6. **Optional call**: if the school wants help with students and parents, book a 30-minute video call ([template B](#b-video-call)). Share nothing; they paste, we guide.
7. **Clean up, then hand over**: delete the local folder, the received emails (inbox and trash) and, if you used the pseudonymiser, its key (`forget`). `forget` leaves the output folder, the model's result and the `.restored` file with real names, so delete those too, wherever they are. Check that everything is gone. Only then send [template C](#c-hand-over), which tells the school their files are deleted. Log the hours and the source system in the private hours sheet.
8. **After 14 days**: if the support login still works, send [template E](#e-reminder-to-remove-our-access). One of the school's own administrators must remove it, because nobody can delete their own account or end their own Administratoradgang. The migration is finished when the support login no longer gets into the school.

## The migrate CLI

`web/scripts/migrate` applies one `migration.json` per school through the normal admin API, logged in as our support user. It never deletes records or lektioner, never sends invitations, and has no fields for students, parents, CPR numbers, addresses or phone numbers. What the file leaves out stays as it is at the school. `npm run migrate` lists the commands.

Good to know:

- **Names must say who.** Two people with the same name both need an e-mail in the file. If the school already has someone by that name without an e-mail, the CLI stops: write the e-mail on them under **Medarbejdere** if it's the same person, or rename one of them.
- **The right school.** The file's `Skole`, `--school` and the login must all be the same slug, or nothing is changed.
- **Changing who is on a lektion removes vikarer.** If the file takes someone off an existing lektion, the vikarer booked to cover that person from today on go too. `plan` warns with `OBS`.
- **Pauser come as a whole list.** If the file lists pauser, they replace the school's. If it lists none, the school's stay.
- **Lektioner that are only at the school** are counted in a note, not deleted. Delete them in the schema builder if they're wrong.
- **Files stay out of git.** The CLI refuses files inside a git repo, except the made-up example.

### First time on a new machine, and before each migration

1. `cd web && npm install`.
2. Start the local stack with `aspire run`. The first time, sign up a practice school at `http://localhost:5173/signup` with the e-mail `ovelse@eksempelskolen.dk`. Don't use Debugskolen: the e2e tests leave fag and klasser with the same names there, which the CLI refuses.
3. Practice run with the made-up example. Approve the login as the practice school. The last `plan` must show `0 oprettes, 0 rettes`:

   ```bash
   npm run migrate -- plan scripts/migrate/fixtures/eksempelskolen.migration.json --local
   npm run migrate -- apply scripts/migrate/fixtures/eksempelskolen.migration.json --school ovelse@eksempelskolen.dk --local
   npm run migrate -- plan scripts/migrate/fixtures/eksempelskolen.migration.json --local
   ```

   "Login kunne ikke startes (invalid_client)" means your local Keycloak is older than the client. Add it as in [Migration CLI login](DEPLOYMENT.md#migration-cli-login), or start over with an empty Keycloak database.

`migrate-cli.spec.ts` runs the same steps on a school of its own in every PR.

## Templates

### A. First reply

> Emne: Gratis flyttehjælp til {skole}
>
> Hej {navn}
>
> Tak for jeres henvendelse. Vi sætter gerne jeres skema og stamdata op gratis.
>
> Sådan kommer vi i gang:
>
> 1. Opret skolen på app.skoleoverblikket.dk/signup, hvis I ikke allerede har gjort det. Det er gratis i 30 dage.
> 2. Invitér os: gå til **Medarbejdere**, tryk **Opret medarbejder**, skriv navnet "Skoleoverblikket Support" og e-mailen support+{slug}@skoleoverblikket.dk, og tryk **Gem**. Når vi har taget imod invitationen, skriver vi til jer. Så trykker I på os i listen, vælger **Rediger** og sætter flueben ved **Administratoradgang**. I kan se og fjerne vores adgang når som helst.
> 3. Send os jeres nuværende skema som svar på denne mail: Excel, PDF eller skærmbilleder er fint. Send gerne ringetiderne med.
>
> Send ikke elev- eller forældrelister. Af hensyn til GDPR og børnenes privatliv sætter I dem selv ind under **Importer data**. Det tager få minutter, og vi hjælper gerne over et kort videoopkald.
>
> Vi sletter jeres filer, når vi er færdige.
>
> Venlig hilsen
> Niels, Skoleoverblikket

### B. Video call

> Emne: Elever og forældre ind i Skoleoverblikket
>
> Hej {navn}
>
> Skal vi tage en halv time sammen, hvor I sætter elever og forældre ind? I kopierer listen fra jeres nuværende system, og jeg viser, hvor den skal sættes ind. Passer {forslag 1} eller {forslag 2}?
>
> Venlig hilsen
> Niels

### C. Hand-over

> Emne: Jeres skema er sat op
>
> Hej {navn}
>
> Skemaet er sat op. Vi har oprettet {antal} klasser, {antal} fag, {antal} lokaler og {antal} medarbejdere, og alle skemaer er uden konflikter.
> {Evt.: Det her kunne vi ikke placere: ...}
>
> Tjek det gerne, og fjern så "Skoleoverblikket Support" under **Medarbejdere**. Det skal en af jeres egne administratorer gøre, for vi kan ikke fjerne os selv. Vi minder jer om det efter 14 dage, hvis I ikke har nået det.
>
> Vi har slettet de filer, I sendte os.
>
> Venlig hilsen
> Niels, Skoleoverblikket

### D. Child data received by mistake

> Hej {navn}
>
> I kom til at sende os en liste med elever eller forældre. Vi har slettet den uden at bruge den. Af hensyn til GDPR og børnenes privatliv sætter I den slags selv ind under **Importer data**, så det ikke skal sendes på mail.
>
> Venlig hilsen
> Niels

### E. Reminder to remove our access

> Emne: Husk at fjerne vores adgang
>
> Hej {navn}
>
> Vi har stadig adgang til jeres skole. Gå til **Medarbejdere**, og slet "Skoleoverblikket Support". Skriv gerne til os, når det er gjort.
>
> Venlig hilsen
> Niels, Skoleoverblikket
