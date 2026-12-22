import { useMemo } from 'react'
import { Link, useNavigate, useParams } from 'react-router-dom'
import { Markdown } from '../components/markdown/Markdown'
import { articlePage, useHelpArticles } from '../components/nav/helpArticles'
import { useNavItems } from '../components/nav/navItems'
import { usePageTitle } from '../hooks/usePageTitle'

/** A help article from the "Hvad vil du?" search: the steps, and a button to the page they happen on. */
export default function HelpArticlePage() {
  const { slug = '' } = useParams()
  const navigate = useNavigate()
  const { articles, loading, failed, refetch } = useHelpArticles()
  const { items, footer } = useNavItems()
  const pages = useMemo(() => [...items, ...footer], [items, footer])
  const article = articles.find((a) => a.slug === slug)
  const page = article ? articlePage(article, pages) : undefined
  usePageTitle(article?.title ?? 'Hjælp')

  if (loading) return <p className="px-4 py-8 text-sm text-gray-400">Indlæser…</p>
  if (failed && !article) {
    return (
      <div className="px-4 py-8 space-y-2">
        <p className="text-sm text-gray-700">Vejledningen kunne ikke hentes.</p>
        <button
          type="button"
          onClick={() => refetch()}
          className="min-h-11 text-sm text-brand-700 underline"
        >
          Prøv igen
        </button>
      </div>
    )
  }
  if (!article) {
    return (
      <div className="px-4 py-8 space-y-2">
        <p className="text-sm text-gray-700">Vejledningen findes ikke.</p>
        <Link to="/" className="text-sm text-brand-700 underline">
          Til forsiden
        </Link>
      </div>
    )
  }

  return (
    <article data-testid="help-article" className="max-w-2xl mx-auto px-4 py-6 sm:py-8 space-y-5">
      <button
        type="button"
        onClick={() => navigate(-1)}
        className="min-h-11 text-sm text-gray-500 hover:text-gray-800"
      >
        ← Tilbage
      </button>
      <header>
        <p className="text-sm font-medium text-brand-700">Sådan gør du</p>
        <h1
          data-testid="help-article-title"
          className="font-display text-2xl font-semibold text-gray-900 break-words"
        >
          {article.title}
        </h1>
      </header>
      <div
        data-testid="help-article-body"
        className="rounded-xl border border-gray-200 bg-white px-5 py-4 text-[15px] leading-relaxed text-gray-800 [&_li]:my-2 [&_ol]:pl-6 [&_p]:my-3 [&_strong]:font-semibold [&_strong]:text-gray-900"
      >
        <Markdown>{article.body}</Markdown>
      </div>
      {page && (
        <Link
          to={page.to}
          data-testid="help-article-go"
          className="inline-flex items-center justify-center min-h-11 px-5 rounded-lg bg-brand-600 text-white font-medium hover:bg-brand-700"
        >
          Gå til {page.label}
        </Link>
      )}
    </article>
  )
}
