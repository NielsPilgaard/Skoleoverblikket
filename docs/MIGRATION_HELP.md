---
title: 'Migration help runbook'
description: >-
  Step by step for doing a school's free migration (gratis flyttehjælp):
  reply, check access, receive the schema file, set up ringetider, lokaler,
  fag, medarbejdere, klasser and the schema in their tenant, check it, hand
  over, and have the school remove our support login. Ready-to-copy Danish email templates.
  Students and parents are always pasted in by the school.
status: 'Living'
purpose: 'Lets anyone do a migration the same way every time, with no memory of the last one (task 56).'
---

# Migration help runbook

## TL;DR

A request arrives as an email to kontakt@ with the subject `Flyttehjælp: {skole} (fra {system})`. Reply with template A within 1–2 working days. The school invites `support+<slug>@skoleoverblikket.dk` as administrator and sends its current schema. We set up ringetider → lokaler → fag → medarbejdere → klasser → schema, check the conflict panel, delete everything we received and send template C. The school pastes in students and parents itself. The school removes the support login; after 14 days, remind them if it's still there. Why it's free and why the school keeps child data in its own hands: [switching-from-existing-systems](adr/switching-from-existing-systems.md), [task 56](../tasks/56-free-migration-help.md) D2–D6.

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
4. **Set up**, logged in as the support user, in this order:
   1. Ringetider: **Indstillinger** → **Skoledag**: lesson length, day start, breaks.
   2. Lokaler: **Importer data** → Lokaler.
   3. Fag: **Fag** → **Opret fag** (no import tab).
   4. Medarbejdere: **Importer data** → Personale. Leave e-mail empty if the school hasn't given one; don't send invitations unless the school asked for that.
   5. Klasser: **Importer data** → Klasser.
   6. Schema from Untis: **Importer data** → Skema takes the whole school at once from GPU001 and GPU003 to GPU006, without AI ([help article](../api/Skoleoverblikket.Api/HelpArticles/skema-untis.md)). It creates missing klasser, fag, medarbejdere and lokaler, so steps 2 to 5 can be skipped. Refuse files about students.
   7. Schema from anything else: per klasse, open the schema under **Klasser** and use **Importer skema** where the source is a file, or build it in the schema builder. The import uses AI, so the school must have **Tillad AI-funktioner** on under **Indstillinger**; ask before turning it on for them.
5. **Check**: the conflict panel on each klasse's schema is empty, and the hours per fag and klasse (**Eksporter** → timer fordelt på fag og klasse) roughly match the source. Note anything you couldn't place for the hand-over email.
6. **Optional call**: if the school wants help with students and parents, book a 30-minute video call ([template B](#b-video-call)). Share nothing; they paste, we guide.
7. **Clean up, then hand over**: delete the local folder, the received emails (inbox and trash) and, if you used the pseudonymiser, its key (`forget`). `forget` leaves the output folder, the model's result and the `.restored` file with real names, so delete those too, wherever they are. Check that everything is gone. Only then send [template C](#c-hand-over), which tells the school their files are deleted. Log the hours and the source system in the private hours sheet.
8. **After 14 days**: if the support login still works, send [template E](#e-reminder-to-remove-our-access). One of the school's own administrators must remove it, because nobody can delete their own account or end their own Administratoradgang. The migration is finished when the support login no longer gets into the school.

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
