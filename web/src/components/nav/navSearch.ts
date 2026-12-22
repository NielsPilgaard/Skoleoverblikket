import { useMemo } from 'react'
import { articlePage, helpArticlePath, searchArticles, useHelpArticles } from './helpArticles'
import type { NavItem } from './navItems'
import { searchHitPath, useRecordSearch } from './recordSearch'
import { searchPages } from './search'

/**
 * The search in the sidebar and in Mere: this person's pages by label and keyword, then klasser,
 * medarbejdere, lokaler and elever, then help articles, for staff and admins. An article whose page
 * isn't in this person's menu (its module is off) is left out.
 */
export function useNavSearch(query: string, pages: readonly NavItem[]) {
  const pageHits = useMemo(() => searchPages(pages, query), [pages, query])
  const records = useRecordSearch(query)
  // Never show or open record hits left over from earlier text.
  const recordHits = records.pending ? [] : records.hits
  const firstRecord = recordHits[0]
  const { articles } = useHelpArticles()
  const articleHits = useMemo(
    () =>
      searchArticles(
        articles.filter((a) => !a.page || articlePage(a, pages)),
        query
      ),
    [articles, pages, query]
  )

  return {
    /** True once something is typed. */
    searching: query.trim() !== '',
    pages: pageHits,
    records: recordHits,
    articles: articleHits,
    /** Records are searched for this person (staff and admins). */
    recordsEnabled: records.enabled,
    /** True once the text is long enough to search records. */
    recordsActive: records.active,
    pending: records.pending,
    failed: records.failed,
    /** Where Enter goes: the first page, else the first record, else the first article. */
    firstPath:
      pageHits[0]?.to ??
      (firstRecord ? searchHitPath(firstRecord) : null) ??
      (articleHits[0] ? helpArticlePath(articleHits[0].slug) : null),
    /** What to say when nothing matches. */
    emptyText: records.failed
      ? 'Kunne ikke søge i klasser og personer. Prøv igen.'
      : records.active
        ? 'Intet matcher'
        : 'Ingen sider matcher',
  }
}
