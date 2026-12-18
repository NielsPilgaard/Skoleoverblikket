import { useMemo } from 'react'
import type { NavItem } from './navItems'
import { searchHitPath, useRecordSearch } from './recordSearch'
import { searchPages } from './search'

/**
 * The search in the sidebar and in Mere: this person's pages by label and keyword, then klasser,
 * medarbejdere, lokaler and elever for staff and admins.
 */
export function useNavSearch(query: string, pages: readonly NavItem[]) {
  const pageHits = useMemo(() => searchPages(pages, query), [pages, query])
  const records = useRecordSearch(query)
  // Never show or open record hits left over from earlier text.
  const recordHits = records.pending ? [] : records.hits
  const firstRecord = recordHits[0]

  return {
    /** True once something is typed. */
    searching: query.trim() !== '',
    pages: pageHits,
    records: recordHits,
    /** Records are searched for this person (staff and admins). */
    recordsEnabled: records.enabled,
    /** True once the text is long enough to search records. */
    recordsActive: records.active,
    pending: records.pending,
    failed: records.failed,
    /** Where Enter goes: the first page, else the first record. */
    firstPath: pageHits[0]?.to ?? (firstRecord ? searchHitPath(firstRecord) : null),
    /** What to say when nothing matches. */
    emptyText: records.failed
      ? 'Kunne ikke søge i klasser og personer. Prøv igen.'
      : records.active
        ? 'Intet matcher'
        : 'Ingen sider matcher',
  }
}
