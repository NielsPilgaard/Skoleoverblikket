export const SITE_URL = 'https://skoleoverblikket.dk'
export const SITE_NAME = 'Skoleoverblikket'

/** The app: login, signup and everything after. PUBLIC_APP_URL overrides it in development. */
export const APP_URL = (
  import.meta.env.PUBLIC_APP_URL ?? 'https://app.skoleoverblikket.dk'
).replace(/\/$/, '')

export const appLink = (path: string) => `${APP_URL}${path}`
