import { type ReactNode, useMemo } from 'react'
import { Link, useNavigate, useParams } from 'react-router-dom'
import { Markdown } from '../components/markdown/Markdown'
import { articlePage, useHelpArticles } from '../components/nav/helpArticles'
import { useNavItems } from '../components/nav/navItems'
import { usePageTitle } from '../hooks/usePageTitle'
import { feedbackEnabled, openFeedback } from '../lib/feedback'

/** The article about reporting a bug: its button opens the feedback dialog, not a page. */
const FEEDBACK_ARTICLE = 'fejl-meld'

/** A help article from the "Hvad vil du?" search: the steps, and a button to the page they happen on. */
export default function HelpArticlePage() {
  const { slug = '' } = useParams()
  const navigate = useNavigate()
  const { articles, loading, failed, refetch } = useHelpArticles()
  const { items, footer } = useNavItems()
  const pages = useMemo(() => [...items, ...footer], [items, footer])
  const article = articles.find((a) => a.slug === slug)
  const page = article ? articlePage(article, pages) : undefined
  // A page name in the steps links to that page, if this person has it in the menu (a module may be off).
  const visible = useMemo(() => new Map(pages.map((p) => [p.to.split('?')[0], p.to])), [pages])
  const renderLink = (href: string, text: ReactNode) => {
    const to = visible.get(href)
    if (!to) return text
    return (
      <Link
        to={to}
        data-testid="help-article-link"
        className="inline-flex items-center gap-1 text-brand-700 underline underline-offset-2 hover:text-brand-800"
      >
        {text}
        <LinkIcon />
      </Link>
    )
  }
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
        className="rounded-xl border border-gray-200 bg-white px-5 py-4 text-[15px] leading-relaxed text-gray-800 [&_li]:my-2 [&_ol]:pl-6 [&_p]:my-3 [&_strong]:font-semibold [&_strong]:text-gray-900 [&_a_strong]:text-brand-700"
      >
        <Markdown renderLink={renderLink}>{article.body}</Markdown>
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
      {article.slug === FEEDBACK_ARTICLE && feedbackEnabled && (
        <button
          type="button"
          onClick={openFeedback}
          data-testid="help-article-feedback"
          className="inline-flex items-center justify-center min-h-11 px-5 rounded-lg bg-brand-600 text-white font-medium hover:bg-brand-700"
        >
          Meld fejl eller idé
        </button>
      )}
    </article>
  )
}

function LinkIcon() {
  return (
    <svg
      aria-hidden="true"
      className="w-3.5 h-3.5 shrink-0"
      viewBox="0 0 24 24"
      fill="none"
      stroke="currentColor"
      strokeWidth="2"
      strokeLinecap="round"
      strokeLinejoin="round"
    >
      <path d="M10 13a5 5 0 0 0 7.54.54l3-3a5 5 0 0 0-7.07-7.07l-1.72 1.71" />
      <path d="M14 11a5 5 0 0 0-7.54-.54l-3 3a5 5 0 0 0 7.07 7.07l1.71-1.71" />
    </svg>
  )
}
