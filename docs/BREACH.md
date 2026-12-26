---
title: 'Data breach runbook'
description: >-
  What to do when schools' personal data may have been lost, changed or seen by
  someone who shouldn't: stop it, write down the times, work out which schools
  and people are affected, tell each school within 48 hours, and what to put in
  the email. Danish email template included.
status: 'Living'
purpose: 'Keeps the promise in the databehandleraftale (§8) when there is no time to think.'
---

# Data breach runbook

## TL;DR

We are the processor, so **we tell the schools and the schools tell Datatilsynet**. The databehandleraftale promises notice without undue delay, within 48 hours. **Count from when we found out**, not from when we know which schools are affected. The school must report without undue delay and, where possible, within 72 hours of when **it** became aware, which can be before our email. Send what you know, and send the rest later.

A breach is any loss, change or unauthorised access or disclosure: a leaked login, a school seeing another school's data, a lost laptop with migration files, a restore that lost data, or a notice from a sub-processor.

## Steps

1. **Write down the time** you found out, and keep a log of what you see and do. Write down separately when you know which schools' data is affected. Version 1.2, which holds for every school that hasn't accepted 1.3, counts the 48 hours from the first time. Version 1.3 counts from the second. Use the first for everyone. If the scope isn't clear before then, tell the schools that may be affected what you know.
2. **Stop it**: revoke the login, key or token, or take the feature offline. Keep the evidence: export logs before they expire (30 days in Grafana, 90 days for login events in Keycloak). Data loss: [RESTORE.md](RESTORE.md).
3. **Find the scope**: which schools, which people (children?), which data, how many, from when to when. Health data and protected addresses make it more serious.
4. **Email each affected school's administrators** with the template below. One email per school. Never name one school to another.
5. **Follow up** when you know more, and when it is fixed.
6. **Our own customer data** (admins' names and emails, invoices): there we are the controller. Report to Datatilsynet within 72 hours at [virk.dk](https://virk.dk) if there is a risk to the people affected. If the risk to them is high, also tell them directly without undue delay (GDPR Art. 34).
7. **Keep the log** of the breach, its effects and what was done, also when it wasn't reported (GDPR Art. 33(5)). Keep it outside this repo: the repo is public.

A sub-processor's notice starts the same steps. Notices from OVHcloud, Scaleway, Grafana Labs and elmah.io go to the email address on the account, so keep those addresses current.

## Email template

> Emne: Sikkerhedsbrud i Skoleoverblikket, der berører {skole}
>
> Hej {navn}
>
> Vi har opdaget et brud på persondatasikkerheden, som berører jeres skoles data.
>
> **Hvad er der sket:** {kort beskrivelse, og fra hvornår til hvornår}
>
> **Hvilke oplysninger og personer:** {typer af oplysninger, grupper af personer, cirka antal}
>
> **Mulige konsekvenser:** {fx at uvedkommende kan have set …}
>
> **Hvad vi har gjort:** {tiltag}
>
> **Hvad I bør gøre:** Skolen er dataansvarlig og skal vurdere, om bruddet skal anmeldes til Datatilsynet. Det skal ske på virk.dk uden unødig forsinkelse og om muligt inden for 72 timer, efter at skolen blev opmærksom på bruddet. Vurder også, om de berørte personer skal have besked. Vi hjælper gerne med begge dele.
>
> Vi blev opmærksomme på bruddet {dato og klokkeslæt}. Vi skriver igen, når vi ved mere, senest {dato}.
>
> Venlig hilsen
> Niels, Skoleoverblikket
> kontakt@skoleoverblikket.dk
