import { useQuery } from '@tanstack/react-query'
import { getApiV1HelpArticlesOptions } from '../../api/generated/@tanstack/react-query.gen'
import type { HelpArticleDto } from '../../api/generated/types.gen'
import { useAuth } from '../../auth/useAuth'
import type { NavItem } from './navItems'
import { foldForSearch } from './search'

/** Words that say nothing about what someone wants: "hvordan tilføjer jeg en ny lærer?" searches "tilføjer lærer". */
const STOPWORDS = new Set(
  [
    'hvordan',
    'hvad',
    'hvor',
    'hvem',
    'hvornår',
    'hvorfor',
    'jeg',
    'du',
    'vi',
    'man',
    'de',
    'den',
    'det',
    'der',
    'en',
    'et',
    'og',
    'at',
    'på',
    'til',
    'af',
    'for',
    'med',
    'om',
    'fra',
    'kan',
    'skal',
    'vil',
    'gør',
    'gøre',
    'får',
    'når',
    'min',
    'mit',
    'mine',
    'vores',
    'ind',
    'ud',
    'op',
    'ny',
    'nyt',
    'nye',
    'sig',
    'mig',
    'have',
    'har',
    'lave',
    'laver',
  ].map(foldForSearch)
)

/** Typed words this short only count in full ("syg", "sfo"). */
const MIN_WORD_LENGTH = 3
/** An article word this long also matches a typed word it starts: "tilføj" matches "tilføjer". */
const MIN_STEM_LENGTH = 4
const MAX_HITS = 4

function words(text: string): string[] {
  return foldForSearch(text)
    .split(/[^\p{L}\p{N}]+/u)
    .filter((w) => w.length >= MIN_WORD_LENGTH && !STOPWORDS.has(w))
}

/**
 * Help articles for the text, best first, by title and keywords only (no AI). Each typed word counts
 * when it starts an article word, or an article word of four letters or more starts it. Only the
 * articles with the most words counting show, and only when that is at least half, so a whole
 * question still finds its article without the ones that share a single word with it.
 */
export function searchArticles(
  articles: readonly HelpArticleDto[],
  query: string
): HelpArticleDto[] {
  const typed = words(query)
  if (typed.length === 0) return []
  const ranked: { article: HelpArticleDto; hits: number; score: number }[] = []
  for (const article of articles) {
    const titleWords = words(article.title)
    const allWords = [...titleWords, ...(article.keywords ?? []).flatMap(words)]
    const matches = (pool: string[], t: string) =>
      pool.some((w) => w.startsWith(t) || (w.length >= MIN_STEM_LENGTH && t.startsWith(w)))
    const hits = typed.filter((t) => matches(allWords, t)).length
    if (hits * 2 < typed.length || hits === 0) continue
    const inTitle = typed.filter((t) => matches(titleWords, t)).length
    ranked.push({ article, hits, score: hits * 2 + inTitle / typed.length })
  }
  const best = Math.max(0, ...ranked.map((r) => r.hits))
  return ranked
    .filter((r) => r.hits === best)
    .sort((a, b) => b.score - a.score)
    .slice(0, MAX_HITS)
    .map((r) => r.article)
}

export const helpArticlePath = (slug: string) => `/hjaelp/${slug}`

/** The menu item an article's page is, for this person: undefined when it isn't in their menu. */
export function articlePage(
  article: HelpArticleDto,
  pages: readonly NavItem[]
): NavItem | undefined {
  return article.page ? pages.find((p) => p.to.split('?')[0] === article.page) : undefined
}

/**
 * This person's help articles, for staff and admins (parents and board get none). Fetched once:
 * they only change with a deploy.
 */
export function useHelpArticles() {
  const { actingAs, isParent, isBoard } = useAuth()
  const enabled = actingAs === 'staff' && !isParent && !isBoard
  const { data, isLoading, isError, refetch } = useQuery({
    ...getApiV1HelpArticlesOptions(),
    enabled,
    staleTime: Number.POSITIVE_INFINITY,
  })
  return {
    articles: data ?? [],
    loading: enabled && isLoading,
    failed: enabled && isError,
    refetch,
  }
}
