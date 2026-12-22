import type { SidebarRoute } from '../components/Sidebar'
import type { FeatureKey } from './features'

/**
 * Which front-page feature (content/features.ts) covers each sidebar page; null for basic setup pages not worth
 * marketing on their own. Adding a sidebar item without an entry here fails `tsc`, so every new
 * page gets a conscious "is this on the marketing site?" decision. Exported only so `noUnusedLocals`
 * keeps the check; nothing imports it.
 *
 * @public
 */
export const sidebarRouteFeatures = {
  '/dashboard': null,
  '/mig/oversigt': 'staffSchedules',
  '/mig/skema': 'staffSchedules',
  '/vikardaekning': 'substitute',
  '/mig/fravaer': 'substitute',
  '/klasser': 'schemaBuilder',
  '/staa-maal-med': 'complianceCoverage',
  '/kalender': 'calendar',
  '/sfo': 'sfo',
  '/ferieindmelding': 'vacation',
  '/aarsrul': null,
  '/medarbejdere': 'staffSchedules',
  '/fag': null,
  '/lokaler': null,
  '/elever': null,
  '/foraeldre': 'parentModule',
  '/bestyrelsesmedlemmer': 'board',
  '/import': 'import',
  '/filer': 'files',
  '/links': 'links',
  '/eksporter': 'reports',
  '/bestyrelse/oversigt': 'board',
  '/bestyrelse/filer': 'board',
  '/bestyrelse/staa-maal-med': 'complianceCoverage',
  '/bestyrelse/links': 'links',
  '/foraeldrevisning/skema': 'parentModule',
  '/foraeldrevisning/kalender': 'calendar',
  '/foraeldrevisning/ugeplan': 'weekPlan',
  '/foraeldrevisning/kontakt': 'parentModule',
  '/foraeldrevisning/ferieindmelding': 'vacation',
  '/foraeldrevisning/links': 'links',
  '/foraeldrevisning/fravaer': 'absence',
  '/foraeldrevisning/kontaktbog': 'parentModule',
  '/klassechat': 'parentModule',
  '/fravaer': 'absence',
  '/kontaktbog': 'parentModule',
  '/beskeder': 'parentModule',
} as const satisfies Record<SidebarRoute, FeatureKey | null>
