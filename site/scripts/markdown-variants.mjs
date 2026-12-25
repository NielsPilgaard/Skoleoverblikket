// Astro integration: after the build, writes the files AI agents read instead of HTML.
// - A Markdown copy of every page next to its HTML (om.html -> om.md), with frontmatter and a
//   closing sitemap. nginx/negotiate.js serves it for `Accept: text/markdown` on the page's URL.
// - /sitemap.md, every page by section, and /llms-full.txt, all pages in one file.
// Only <main> is converted: nav and footer are the same on every page. The build fails when a page
// and the route table (src/lib/routes.ts) disagree, or llms.txt links a page that doesn't exist.
import fs from 'node:fs/promises'
import path from 'node:path'
import { fileURLToPath } from 'node:url'
import TurndownService from 'turndown'

const SITE_URL = 'https://skoleoverblikket.dk'
const SECTIONS = [
  'Produkt',
  'Priser og prøveperiode',
  'Jura og databehandling',
  'Kontakt',
  'Optional',
]

const turndown = new TurndownService({
  headingStyle: 'atx',
  bulletListMarker: '-',
  codeBlockStyle: 'fenced',
})
// Controls and decoration mean nothing in text. Yearly prices are left out: the monthly ones are
// what the HTML shows first, and showing both would read as "300 250 kr/md".
turndown.remove(['script', 'style', 'svg', 'button', 'form', 'noscript'])
turndown.remove((node) => node.getAttribute?.('data-only') === 'Yearly')
turndown.remove((node) => node.getAttribute?.('aria-hidden') === 'true')
// Messages shown after an action, such as the demo form's thank-you.
turndown.remove((node) => node.getAttribute?.('role') === 'status')
// "-   item" is valid but reads oddly; one space is what people write.
turndown.addRule('listItem', {
  filter: 'li',
  replacement: (content, node) => {
    const parent = node.parentNode
    const index = Array.prototype.indexOf.call(parent.children, node) + 1
    const prefix = parent.nodeName === 'OL' ? `${index}. ` : '- '
    const body = content.trim().replace(/\n/gm, `\n${' '.repeat(prefix.length)}`)
    return `${prefix}${body}${node.nextSibling ? '\n' : ''}`
  },
})

const markdownPath = (p) => (p === '/' ? '/index.md' : `${p}.md`)
const pagePath = (file, outDir) => {
  const rel = `/${path.relative(outDir, file).replaceAll('\\', '/')}`.replace(/\.html$/, '')
  return rel === '/index' ? '/' : rel
}
// &amp; last, so &amp;quot; stays the text &quot;.
const attr = (html, re) =>
  html.match(re)?.[1]?.replaceAll('&quot;', '"').replaceAll('&#39;', "'").replaceAll('&amp;', '&')
const yaml = (value) => JSON.stringify(value)

function toMarkdown(html) {
  const main = html.match(/<main\b[^>]*>([\s\S]*)<\/main>/)
  if (!main) return null
  return (
    turndown
      .turndown(main[1])
      // Buttons side by side become links with nothing between them.
      .replace(/\)\[/g, ') · [')
      .replace(/\n{3,}/g, '\n\n')
      .trim()
  )
}

/** @param {{ routes: import('../src/lib/routes').Route[] }} options */
export default function markdownVariants({ routes }) {
  return {
    name: 'markdown-variants',
    hooks: {
      'astro:build:done': async ({ dir, logger }) => {
        const outDir = fileURLToPath(dir)
        const entries = await fs.readdir(outDir, { withFileTypes: true, recursive: true })
        const htmlFiles = entries
          .filter((e) => e.isFile() && e.name.endsWith('.html') && e.name !== '404.html')
          .map((e) => path.join(e.parentPath, e.name))

        const byPath = new Map(routes.map((r) => [r.path, r]))
        const built = new Set()
        const pages = []

        const sitemapSection = [
          '## Sitemap',
          '',
          'See the full [sitemap](/sitemap.md) for all pages.',
          '',
          ...routes.map((r) => `- [${r.title}](${markdownPath(r.path)})`),
        ].join('\n')

        for (const file of htmlFiles) {
          const route = byPath.get(pagePath(file, outDir))
          if (!route) {
            throw new Error(`markdown-variants: ${file} is not in src/lib/routes.ts`)
          }
          const html = await fs.readFile(file, 'utf-8')
          const body = toMarkdown(html)
          if (!body) throw new Error(`markdown-variants: ${file} has no <main>`)
          const title = attr(html, /<title>([^<]*)<\/title>/) ?? route.title
          const description = attr(html, /<meta name="description" content="([^"]*)"/) ?? ''
          const url = `${SITE_URL}${route.path}`
          const frontmatter = [
            '---',
            `title: ${yaml(title)}`,
            `description: ${yaml(description)}`,
            `url: ${url}`,
            `lastmod: ${route.lastModified}`,
            // The name agent-readiness scanners look for; same date as lastmod.
            `last_updated: ${route.lastModified}`,
            'lang: da',
            '---',
          ].join('\n')
          await fs.writeFile(
            file.replace(/\.html$/, '.md'),
            `${frontmatter}\n\n${body}\n\n${sitemapSection}\n`
          )
          built.add(route.path)
          pages.push({ route, title, url, body })
        }

        const missing = routes.filter((r) => !built.has(r.path)).map((r) => r.path)
        if (missing.length) {
          throw new Error(
            `markdown-variants: no page for ${missing.join(', ')} in src/lib/routes.ts`
          )
        }

        const sitemapMd = ['# Sitemap', '']
        for (const name of SECTIONS) {
          const inSection = routes.filter((r) => r.section === name)
          if (!inSection.length) continue
          sitemapMd.push(`## ${name}`, '')
          for (const r of inSection) {
            sitemapMd.push(`- [${r.title}](${SITE_URL}${markdownPath(r.path)}): ${r.note}`)
          }
          sitemapMd.push('')
        }
        await fs.writeFile(path.join(outDir, 'sitemap.md'), sitemapMd.join('\n'))

        // Pages in route-table order, each under its own top-level heading with its URL.
        pages.sort((a, b) => routes.indexOf(a.route) - routes.indexOf(b.route))
        const full = pages
          .map((p) => `# ${p.title}\n\nURL: ${p.url}\n\n${p.body.replace(/^(#+) /gm, '#$1 ')}`)
          .join('\n\n---\n\n')
        await fs.writeFile(path.join(outDir, 'llms-full.txt'), `${full}\n`)

        const llms = await fs.readFile(path.join(outDir, 'llms.txt'), 'utf-8')
        for (const [, target] of llms.matchAll(/\]\((https:\/\/skoleoverblikket\.dk[^)]*)\)/g)) {
          const file = path.join(outDir, new URL(target).pathname)
          try {
            await fs.access(file)
          } catch {
            throw new Error(
              `markdown-variants: llms.txt links ${target}, which the build has no file for`
            )
          }
        }

        logger.info(`wrote Markdown for ${pages.length} pages, sitemap.md and llms-full.txt`)
      },
    },
  }
}
