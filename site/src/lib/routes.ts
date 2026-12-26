import { changelog } from '../../../web/src/content/changelog'

/** The section a page is listed under in llms.txt and sitemap.md. */
export type Section =
  | 'Produkt'
  | 'Priser og prøveperiode'
  | 'Jura og databehandling'
  | 'Kontakt'
  | 'Optional'

export interface Route {
  path: string
  /** Link text in llms.txt and sitemap.md. */
  title: string
  /** One line for llms.txt: what an agent finds on the page. */
  note: string
  section: Section
  /** ISO date the page's content last changed. Set it when you change a page. */
  lastModified: string
  changefreq: 'weekly' | 'monthly' | 'yearly'
  priority: number
}

const newestChange = changelog[0].date

// The front page lists features and the changelog's newest entry is usually a new one, so its date
// is the later of that and the last edit of the page itself. Set this one when you change the page.
const frontPageEdited = '2026-12-25'

/**
 * Every page of the site, except 404. The build fails if a page is missing here or a route has no
 * page (scripts/markdown-variants.mjs), so a new page always gets a Markdown copy, a sitemap entry
 * and an llms.txt line.
 */
export const routes: Route[] = [
  {
    path: '/',
    title: 'Forside',
    note: 'Hvad Skoleoverblikket er, alle funktioner, gratis flyttehjælp, priser, spørgsmål og svar, og hvordan I får en demo',
    section: 'Produkt',
    lastModified: newestChange > frontPageEdited ? newestChange : frontPageEdited,
    changefreq: 'weekly',
    priority: 1,
  },
  {
    path: '/skift-system',
    title: 'Skift til Skoleoverblikket',
    note: 'Hvordan en skole flytter fra Skoleintra, Docendo, Untis, Tabulex, Lectio eller regneark, og hvad vi gør gratis',
    section: 'Produkt',
    lastModified: '2026-12-25',
    changefreq: 'monthly',
    priority: 0.8,
  },
  {
    path: '/om',
    title: 'Om Skoleoverblikket',
    note: 'Hvem står bag, og hvorfor systemet er bygget så enkelt',
    section: 'Produkt',
    lastModified: '2026-12-19',
    changefreq: 'monthly',
    priority: 0.6,
  },
  {
    path: '/book-demo',
    title: 'Book en demo',
    note: 'Formular: få en gratis gennemgang af systemet, eller gratis hjælp til at flytte fra jeres nuværende system (?emne=flytning)',
    section: 'Kontakt',
    lastModified: '2026-12-23',
    changefreq: 'monthly',
    priority: 0.7,
  },
  {
    path: '/kontakt',
    title: 'Kontakt',
    note: 'E-mail til support og spørgsmål, svar inden for 1–2 hverdage',
    section: 'Kontakt',
    lastModified: '2026-11-11',
    changefreq: 'monthly',
    priority: 0.6,
  },
  {
    path: '/privatlivspolitik',
    title: 'Privatlivspolitik',
    note: 'Hvordan personoplysninger om skoler, medarbejdere og forældre behandles',
    section: 'Jura og databehandling',
    lastModified: '2026-12-25',
    changefreq: 'yearly',
    priority: 0.3,
  },
  {
    path: '/databehandleraftale',
    title: 'Databehandleraftale',
    note: 'Aftalen (GDPR art. 28), som skolen accepterer ved oprettelse',
    section: 'Jura og databehandling',
    lastModified: '2026-12-25',
    changefreq: 'yearly',
    priority: 0.3,
  },
  {
    path: '/underdatabehandlere',
    title: 'Underdatabehandlere',
    note: 'Leverandørerne, der behandler data, hvad de bruges til, og hvor data ligger',
    section: 'Jura og databehandling',
    lastModified: '2026-12-25',
    changefreq: 'yearly',
    priority: 0.3,
  },
  {
    path: '/handelsbetingelser',
    title: 'Handelsbetingelser',
    note: 'Pris, betaling, opsigelse, ansvar og værneting for skolens abonnement',
    section: 'Jura og databehandling',
    lastModified: '2026-12-25',
    changefreq: 'yearly',
    priority: 0.3,
  },
  {
    path: '/databehandleraftale-1-2',
    title: 'Databehandleraftale, version 1.2',
    note: 'Den tidligere version af databehandleraftalen',
    section: 'Optional',
    lastModified: '2026-12-25',
    changefreq: 'yearly',
    priority: 0.1,
  },
  {
    path: '/nyheder',
    title: 'Nyheder',
    note: 'Nye funktioner, uge for uge',
    section: 'Optional',
    lastModified: newestChange,
    changefreq: 'weekly',
    priority: 0.6,
  },
]

export const markdownPath = (path: string) => (path === '/' ? '/index.md' : `${path}.md`)
