interface ChangelogEntry {
  /** ISO date the changes went live, e.g. '2026-10-03'. */
  date: string
  title: string
  /** One sentence per change, written for school staff and parents in plain Danish. */
  changes: string[]
}

/**
 * Shown on /nyheder, newest first. Drafted weekly from merged `feat` commits by
 * .github/workflows/changelog.yml, which reads the first `date` below to know where to start.
 */
export const changelog: ChangelogEntry[] = [
  {
    date: '2026-12-28',
    title: 'Få svar på "hvordan gør jeg?" i søgefeltet',
    changes: [
      'Skriv et spørgsmål i søgefeltet, fx "hvordan tilføjer jeg en ny lærer?", og få en kort vejledning trin for trin med en knap til siden, det handler om. Sider, der nævnes i vejledningen, er links, du kan trykke på.',
      'Med "Meld fejl eller idé" nederst i menuen, eller under "Mere" på telefonen, kan du skrive direkte til os fra den side, du står på.',
      'Ændrer du skolens ringetider, bliver lektionerne liggende på de tider, der stadig findes. Passer nogle lektioner ikke til de nye tider, spørger vi, før de bliver slettet.',
      'Kommer skolen fra et andet system, kan I under "Importer data" se, hvordan skiftet foregår, og sende os jeres nuværende skema, så sætter vi det op gratis.',
      'Databehandleraftalen er opdateret til version 1.3 og godkendes sammen med handelsbetingelserne. Skolen findes i CVR-registret ud fra navn eller CVR-nummer.',
    ],
  },
  {
    date: '2026-12-21',
    title: 'Importér klassens gamle skema',
    changes: [
      'I skemabyggeren kan du trykke "Importer skema" og hente klassens gamle skema fra Excel, CSV eller PDF. Lektionerne vises som forslag, og intet gemmes, før du selv tilføjer dem. Funktionen slås til under skolens indstillinger med "Tillad AI-funktioner".',
      'Lærere kan trykke "Foreslå indhold" i ugeplanen og få et udkast til beskrivelse og lektier ud fra klassens seneste lektioner i faget.',
      "Forsiden viser for hver klasse, hvad der mangler i skemaet, fx et klassetrin eller timer i forhold til UVM's timetal, med et link direkte til der, hvor det rettes.",
      'På computeren kan du søge øverst i menuen efter sider, klasser, medarbejdere, lokaler og elever. Sider findes også med de ord, man selv bruger: "sygemelding" finder fx Vikardækning.',
      'Forældre kan udskrive deres barns skema, og udskrevne skemaer og ugeplaner viser, hvornår hver lektion slutter.',
      'I kontaktbogen har hvert barn én samtale, som både forældre og medarbejdere skriver videre i. Forældre kan vælge, hvem der skal have beskeden, og vælger de ingen, får klassens lærere og pædagoger besked.',
    ],
  },
  {
    date: '2026-12-14',
    title: 'Ny menu og søgning på telefonen',
    changes: [
      'På telefonen har menuen fået faste knapper i bunden af skærmen til de sider, du bruger mest. Under "Mere" finder du resten, de sider du senest har besøgt, og et søgefelt lige ved tommelfingeren.',
      'Medarbejdere kan søge efter klasser, elever, medarbejdere og lokaler fra "Mere" og åbne fx en lærers skema eller en klasses skema direkte.',
      'Hver elev har fået et kontaktkort med forældrenes telefon og e-mail, som du åbner fra søgningen eller fra listen over elever. Er en familie adressebeskyttet, vises deres kontaktoplysninger ikke.',
      'Mangler der fremmøde i dag, får klassen, du har nu eller som den næste, en stor knap øverst på forsiden. En vikar kan notere fremmøde i den klasse, vedkommende dækker.',
      'På telefonen viser lister tydeligt "Sortér efter" og om der sorteres stigende eller faldende.',
    ],
  },
  {
    date: '2026-12-07',
    title: 'Min konto og tofaktor-login',
    changes: [
      'Under "Min konto", som du finder ved at trykke på dit navn i menuen, kan du selv skifte adgangskode og logge ud på alle dine enheder, fx hvis du har mistet telefonen.',
      'Alle kan slå tofaktor til på deres login med en kode fra en app på telefonen eller en adgangsnøgle som Face ID, og får gendannelseskoder at falde tilbage på. Du får en e-mail, når der bliver ændret i dit login.',
      'Har en medarbejder eller forælder mistet sin telefon, kan kontoret nulstille personens tofaktor, så vedkommende kan logge ind igen.',
    ],
  },
  {
    date: '2026-11-23',
    title: 'Ny ugeplan til forældre',
    changes: [
      'Forældre lander på dagens ugeplan, eller næste skoledag efter kl. 15, og ser først lærerens "Generelt for ugen" og derefter et kort overblik over dagens timer, ændringer og lektier. Har man flere børn, skifter man nemt mellem dem.',
      'Lærere behøver ikke trykke Gem i ugeplanen: teksten gemmes, mens der skrives, "Næste" går direkte til næste lektion, og "Fortryd mine ændringer" henter det gamle frem igen.',
      'Når en fil skal vedhæftes en lektion, foreslås filer til faget og dem, du har brugt for nylig, og du kan uploade eller tage et billede direkte fra telefonen.',
      'Alle lister, fx medarbejdere, elever, forældre, lokaler og filer, kan nu søges i, filtreres og sorteres, og på telefonen vises de som overskuelige kort.',
      'Uger, dage og måneder bladres på samme måde overalt med ‹ Uge 45 ›, og på Ugeplan og SFO kan du hoppe direkte til en bestemt uge.',
    ],
  },
  {
    date: '2026-11-16',
    title: 'Mere overskuelig menu',
    changes: [
      'Links har fået plads under "Filer & Eksport" i menuen, så menuen er kortere og nemmere at overskue.',
    ],
  },
  {
    date: '2026-10-26',
    title: 'Lærer og forælder med samme login',
    changes: [
      'En medarbejder, der også har børn på skolen, bruger nu ét login til begge dele og skifter mellem Medarbejder og Forælder under "Vis som" i menuen.',
      'Når du bliver inviteret, vælger du selv din adgangskode på invitationssiden og er logget ind med det samme.',
    ],
  },
  {
    date: '2026-10-12',
    title: 'Hent alle skolens data på én gang',
    changes: [
      'Under Eksporter kan I nu hente alle skolens data og uploadede filer samlet i én ZIP-fil med knappen "Hent alt".',
      'Bestyrelsesmedlemmer har fået deres egen side, Bestyrelse, under Stamdata i menuen, i stedet for at ligge i skolens indstillinger.',
    ],
  },
  {
    date: '2026-10-05',
    title: 'Fravær og vikardækning',
    changes: [
      'Fravær: læreren registrerer dagens fremmøde for klassen, også fra telefonen, forældre kan søge om fri, og kontoret ser fraværet pr. kvartal med markering ved 10 % og 15 % ulovligt fravær.',
      'Vikardækning: medarbejdere melder selv fravær under "Mit fravær", og kontoret ser hver lektion, der mangler dækning, med ledige kolleger foreslået, og kan sætte en vikar på, som får besked.',
      'Stå mål med: fag uden vejledende timetal på et klassetrin, fx dansk i 0. klasse, vises nu som ekstra timer i stedet for en advarsel.',
      'Databehandleraftalen kan nu godkendes direkte i Skoleoverblikket, og hvis skolen opsiger abonnementet, slettes alle skolens data efter 90 dage med en advarsel på e-mail 7 dage før.',
      'Nye skoler får nu 30 dages gratis prøveperiode i stedet for 14.',
      'Notifikationsklokken og fraværssiderne fungerer nu bedre på telefonen.',
    ],
  },
  {
    date: '2026-09-13',
    title: 'Klassechat og forsider efter rolle',
    changes: [
      'Klassechat: forældre og lærere i samme klasse kan nu skrive sammen i én fælles samtale.',
      'Forsiden efter login er tilpasset din rolle, så ledelse, lærere og forældre ser det, der er vigtigst for dem.',
    ],
  },
  {
    date: '2026-08-25',
    title: 'Nemmere fraværsindberetning',
    changes: [
      'Fravær: vælg datoen i en kalender, vælg årsagen med ét klik, og få et ekstra spørgsmål før en indberetning annulleres.',
      'Stå mål med: gem øjebliksbilleder af dækningen pr. fag og klasse.',
      'Skift mellem månedlig og årlig betaling direkte under Abonnement.',
      'Telefonnumre og postnumre på forældre bliver nu tjekket, så tastefejl fanges med det samme.',
    ],
  },
  {
    date: '2026-08-18',
    title: 'Årlig betaling og profilside til forældre',
    changes: [
      'Alle moduler kan nu betales årligt — det svarer til to måneder gratis.',
      'Forældre har fået en profilside, hvor de selv kan rette deres oplysninger.',
    ],
  },
  {
    date: '2026-08-15',
    title: 'Kontaktbogen er blevet bedre',
    changes: [
      'Forældre vælger selv, hvilke medarbejdere der skal have besked, når de skriver i kontaktbogen.',
      'Beskeder i kontaktbogen vises nu som samlede samtaler.',
    ],
  },
  {
    date: '2026-08-06',
    title: 'Importér klasser fra regneark',
    changes: ['Klasser kan nu importeres fra et regneark — også direkte fra opsætningsguiden.'],
  },
]
