import type { APIRoute } from 'astro'
import { features } from '../../../web/src/content/features'
import {
  BOARD_MODULE_MONTHLY_KR,
  BOARD_MODULE_YEARLY_KR,
  MONTHLY_PRICE_KR,
  PARENT_MODULE_MONTHLY_KR,
  PARENT_MODULE_YEARLY_KR,
  YEARLY_PRICE_KR,
} from '../../../web/src/content/pricing'
import { markdownPath, type Route, routes, type Section } from '../lib/routes'
import { appLink, SITE_URL } from '../lib/site'

// /llms.txt (https://llmstxt.org): what Skoleoverblikket is, for AI assistants, with links to the
// Markdown copy of every page. Built from the feature list, prices and route table, so it never
// drifts from the site. scripts/markdown-variants.mjs checks that every link resolves.

const kr = (n: number) => n.toLocaleString('da-DK')
const link = (r: Route) => `- [${r.title}](${SITE_URL}${markdownPath(r.path)}): ${r.note}`
const section = (name: Section) => routes.filter((r) => r.section === name).map(link)

const text = `# Skoleoverblikket

> Billig og enkel administrationssoftware til danske skoler, især friskoler og privatskoler. Skema med konfliktkontrol, SFO, ugeplan, vikardækning, fravær, ferieindmelding, forældrekontakt, filer og bestyrelse i ét system. Fra ${kr(MONTHLY_PRICE_KR)} kr./md. pr. skole, 30 dages gratis prøveperiode, data opbevares i EU.

Bygget til den typiske friskole med omkring 300 elever og 25 medarbejdere: skolesekretæren skal kunne bruge det uden oplæring. Skemaet bygges på computer; medarbejdere og forældre kan bruge alt på mobilen. Kun på dansk.

Funktioner:

${features.map((f) => `- ${f.title}: ${f.description}`).join('\n')}

## Produkt

${section('Produkt').join('\n')}

## Priser og prøveperiode

Alle priser er inkl. moms, pr. skole, uden bindingsperiode. Prøveperioden kræver intet kreditkort; derefter betaler skolen selv med kort.

- [Basis](${SITE_URL}/#priser): ${kr(MONTHLY_PRICE_KR)} kr./md. eller ${kr(YEARLY_PRICE_KR)} kr./år
- [Forældremodul](${SITE_URL}/#priser): +${kr(PARENT_MODULE_MONTHLY_KR)} kr./md. eller ${kr(PARENT_MODULE_YEARLY_KR)} kr./år (kræver Basis)
- [Bestyrelse & Tilsyn](${SITE_URL}/#priser): +${kr(BOARD_MODULE_MONTHLY_KR)} kr./md. eller ${kr(BOARD_MODULE_YEARLY_KR)} kr./år (kræver Basis)
- [Opret skole](${appLink('/signup')}): Start den gratis prøveperiode på 30 dage

## Jura og databehandling

${section('Jura og databehandling').join('\n')}

## Kontakt

${section('Kontakt').join('\n')}

## Optional

${section('Optional').join('\n')}
`

export const GET: APIRoute = () =>
  new Response(text, { headers: { 'Content-Type': 'text/plain; charset=utf-8' } })
