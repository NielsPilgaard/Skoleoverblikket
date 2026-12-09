import keycloak from '../../auth/keycloak'

/**
 * "Senest besøgt" in Mere: the nav pages this person opened last, newest first. Only nav targets
 * are stored, never record pages, so no child's name ends up in browser storage. The key holds
 * the school, the Keycloak user and the role, so a shared phone or a role switch keeps them apart.
 */
const PREFIX = 'recent-pages:'
const MAX_STORED = 10

export function recentPagesKey(role: string): string | null {
  const tenant = (keycloak.tokenParsed as { tenant_id?: unknown } | undefined)?.tenant_id
  const subject = keycloak.subject
  if (!subject) return null
  return `${PREFIX}${typeof tenant === 'string' ? tenant : 'none'}:${subject}:${role}`
}

export function readRecentPages(key: string): string[] {
  try {
    const parsed: unknown = JSON.parse(localStorage.getItem(key) ?? '[]')
    return Array.isArray(parsed) ? parsed.filter((v): v is string => typeof v === 'string') : []
  } catch {
    return []
  }
}

/** Moves `to` to the front and returns the new list. */
export function rememberRecentPage(key: string, to: string): string[] {
  const next = [to, ...readRecentPages(key).filter((v) => v !== to)].slice(0, MAX_STORED)
  try {
    localStorage.setItem(key, JSON.stringify(next))
  } catch {
    // Storage blocked or full: the list lasts until the page reloads.
  }
  return next
}

/** On logout: forget every user's list on this device. */
export function forgetRecentPages() {
  try {
    for (const key of Object.keys(localStorage)) {
      if (key.startsWith(PREFIX)) localStorage.removeItem(key)
    }
  } catch {
    // Storage blocked: nothing was kept.
  }
}
