/**
 * Features shown on the marketing site's front page (site/src/pages/index.astro), in display
 * order. Single source of truth: the site renders these, and the changelog workflow
 * (.github/workflows/changelog.yml) adds new ones. Plain TypeScript with no imports at runtime, so
 * the site can import it too. Write for Hanne: what the feature saves her, in plain Danish, one or
 * two sentences.
 */
interface Feature {
  key: string
  title: string
  description: string
  /** Inner markup of a 24×24 outline icon (stroke, no fill); the site wraps it in an <svg>. */
  icon: string
}

export const features = [
  {
    key: 'conflicts',
    title: 'Konfliktkontrol i realtid',
    description:
      'Systemet advarer øjeblikkeligt om dobbeltbookede lærere eller lokaler — uden manuel kontrol.',
    icon: '<path d="M12 22s8-4 8-10V5l-8-3-8 3v7c0 6 8 10 8 10z" />',
  },
  {
    key: 'schemaBuilder',
    title: 'Skemabygger',
    description:
      'Træk og slip lektioner på plads, eller importer jeres gamle skema fra Excel, CSV eller PDF. Nemt at lære for alle.',
    icon: '<rect x="3" y="3" width="18" height="18" rx="2" /> <path d="M3 9h18M9 21V9" />',
  },
  {
    key: 'search',
    title: 'Søg dig frem',
    description:
      'Skriv det, du leder efter: en elev, en klasse, en kollega eller fx “sygemelding”, så kommer du til den rigtige side. Spørg fx “hvordan tilføjer jeg en lærer?”, og få en kort vejledning trin for trin.',
    icon: '<circle cx="11" cy="11" r="8" /> <path d="m21 21-4.3-4.3" />',
  },
  {
    key: 'staffSchedules',
    title: 'Medarbejderoversigt',
    description: 'Se alle medarbejderes skemaer samlet — lærere, pædagoger og vikarer.',
    icon: '<path d="M17 21v-2a4 4 0 0 0-4-4H5a4 4 0 0 0-4 4v2" /> <circle cx="9" cy="7" r="4" /> <path d="M23 21v-2a4 4 0 0 0-3-3.87" /> <path d="M16 3.13a4 4 0 0 1 0 7.75" />',
  },
  {
    key: 'substitute',
    title: 'Vikardækning med egne kolleger',
    description:
      'Læreren melder sig syg, og kontoret ser straks hvilke lektioner der mangler dækning, med skolens egne ledige medarbejdere foreslået først. Ingen kobling til vikarbureauer.',
    icon: '<path d="M16 21v-2a4 4 0 0 0-4-4H6a4 4 0 0 0-4 4v2" /> <circle cx="9" cy="7" r="4" /> <polyline points="16 11 18 13 22 9" />',
  },
  {
    key: 'weekPlan',
    title: 'Ugeplan',
    description:
      'Lærerne skriver ugeplanen pr. klasse og vedhæfter filer til lektionerne. Et klik foreslår næste lektion og lektier ud fra klassens seneste uger. Forældrene ser den med det samme.',
    icon: '<path d="M4 19.5A2.5 2.5 0 0 1 6.5 17H20" /> <path d="M6.5 2H20v20H6.5A2.5 2.5 0 0 1 4 19.5v-15A2.5 2.5 0 0 1 6.5 2z" />',
  },
  {
    key: 'calendar',
    title: 'Skolekalender',
    description:
      'Ferier, arrangementer og faste begivenheder samlet ét sted — og forældrene kan se dem.',
    icon: '<rect x="3" y="4" width="18" height="18" rx="2" /> <path d="M16 2v4M8 2v4M3 10h18" />',
  },
  {
    key: 'print',
    title: 'Udskriv skemaer',
    description: 'Udskriv klasse-, lærer- og lokaleskemaer med ét klik. Print-venligt format.',
    icon: '<polyline points="6 9 6 2 18 2 18 9" /> <path d="M6 18H4a2 2 0 0 1-2-2v-5a2 2 0 0 1 2-2h16a2 2 0 0 1 2 2v5a2 2 0 0 1-2 2h-2" /> <rect x="6" y="14" width="12" height="8" />',
  },
  {
    key: 'files',
    title: 'Filhåndtering',
    description: 'Upload og del filer pr. fag. Let tilgængeligt for alle medarbejdere.',
    icon: '<path d="M14 2H6a2 2 0 0 0-2 2v16a2 2 0 0 0 2 2h12a2 2 0 0 0 2-2V8z" /> <polyline points="14 2 14 8 20 8" />',
  },
  {
    key: 'parentModule',
    title: 'Forældremodul',
    description:
      'Forældre ser klassens skema, kalender og ugeplan. Kontaktbog med én samtale pr. barn, klassechat, beskeder og kontaktbibliotek er med.',
    icon: '<path d="M17 21v-2a4 4 0 0 0-4-4H5a4 4 0 0 0-4 4v2" /> <circle cx="9" cy="7" r="4" /> <path d="M23 21v-2a4 4 0 0 0-3-3.87" /> <path d="M16 3.13a4 4 0 0 1 0 7.75" /> <path d="M3 13h4M9 13h4" />',
  },
  {
    key: 'absence',
    title: 'Fravær',
    description:
      'Læreren noterer fremmøde fra telefonen, forældre melder sygdom og søger fri, og kontoret ser fraværet pr. kvartal med advarsel ved 10 % og 15 % ulovligt fravær.',
    icon: '<circle cx="12" cy="12" r="10" /> <polyline points="12 6 12 12 16 14" />',
  },
  {
    key: 'board',
    title: 'Bestyrelse',
    description:
      'Bestyrelsesmedlemmer får deres eget login med statistikker, deres egne dokumenter og skolens stå mål med-overblik.',
    icon: '<rect x="2" y="7" width="20" height="14" rx="2" /> <path d="M16 7V5a2 2 0 0 0-2-2h-4a2 2 0 0 0-2 2v2" /> <line x1="12" y1="12" x2="12" y2="16" /> <line x1="10" y1="14" x2="14" y2="14" />',
  },
  {
    key: 'complianceCoverage',
    title: 'Stå mål med',
    description:
      "Se for hver klasse og hvert fag, om skemaet giver de timer, UVM's vejledende timetal lægger op til. Projekttimer kan tælle med i flere fag. Gem et øjebliksbillede til tilsynet.",
    icon: '<path d="M22 11.08V12a10 10 0 1 1-5.93-9.14" /> <polyline points="22 4 12 14.01 9 11.01" />',
  },
  {
    key: 'links',
    title: 'Links samlet ét sted',
    description:
      'Aula, fraværsblanket, buskort og klassens Facebook-gruppe på én side. Forældre ser kun de links, der gælder deres barns klasse, så kontoret slipper for at svare på de samme spørgsmål.',
    icon: '<path d="M10 13a5 5 0 0 0 7.54.54l3-3a5 5 0 0 0-7.07-7.07l-1.72 1.71" /> <path d="M14 11a5 5 0 0 0-7.54-.54l-3 3a5 5 0 0 0 7.07 7.07l1.71-1.71" />',
  },
  {
    key: 'sfo',
    title: 'SFO ugeplan',
    description:
      "Byg og udskriv SFO's ugeoverblik med ét klik. Printvenligt format — klar til opslagstavlen.",
    icon: '<rect x="3" y="4" width="18" height="18" rx="2" /> <path d="M16 2v4M8 2v4M3 10h18" /> <path d="M8 14h.01M12 14h.01M16 14h.01M8 18h.01M12 18h.01M16 18h.01" />',
  },
  {
    key: 'vacation',
    title: 'Ferieindmelding',
    description:
      'Forældre melder ind om barnet har behov for pasning i ferien. Overblik over tilmeldte, og eksport til CSV med ét klik.',
    icon: '<path d="M9 5H7a2 2 0 0 0-2 2v12a2 2 0 0 0 2 2h10a2 2 0 0 0 2-2V7a2 2 0 0 0-2-2h-2" /> <rect x="9" y="3" width="6" height="4" rx="1" /> <polyline points="9 12 11 14 15 10" />',
  },
  {
    key: 'reports',
    title: 'Timetal og eksport',
    description:
      "Eksportér lærernes timer til Excel og sammenlign med UVM's vejledende timetal — klar til ledelsen. Hent alle skolens data og filer med ét klik.",
    icon: '<line x1="18" y1="20" x2="18" y2="10" /> <line x1="12" y1="20" x2="12" y2="4" /> <line x1="6" y1="20" x2="6" y2="14" />',
  },
  {
    key: 'import',
    title: 'Nem import fra Excel og Untis',
    description:
      'Indsæt elever, forældre, medarbejdere og lokaler fra Excel, og indlæs hele skolens skema fra Untis, også når det ændrer sig. Det er med i Basis. Bruger I Tabulex, Lexon, tplan eller andet, så send os en fil, og vi sørger for, at den kan indlæses.',
    icon: '<path d="M21 15v4a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2v-4" /> <polyline points="17 8 12 3 7 8" /> <line x1="12" y1="3" x2="12" y2="15" />',
  },
  {
    key: 'security',
    title: 'Sikkert login',
    description:
      'Alle kan slå tofaktor til med en app på telefonen eller en adgangsnøgle og logge ud på alle enheder. Data gemmes i EU, og databehandleraftalen er klar, når skolen opretter sig.',
    icon: '<rect x="3" y="11" width="18" height="11" rx="2" /> <path d="M7 11V7a5 5 0 0 1 10 0v4" />',
  },
] as const satisfies readonly Feature[]

export type FeatureKey = (typeof features)[number]['key']
