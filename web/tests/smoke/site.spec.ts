import { expect, test } from '@playwright/test'

// The marketing site's nginx (site/nginx/): Markdown negotiation on /om and real 404s for files
// that don't exist, on both hosts. HTTP only, no browser. Cases from task 75.
const site = process.env.SMOKE_SITE_URL ?? 'https://skoleoverblikket.dk'
const chrome =
  'text/html,application/xhtml+xml,application/xml;q=0.9,image/avif,image/webp,image/apng,*/*;q=0.8'

const cases: [accept: string | undefined, expected: 'html' | 'markdown'][] = [
  [undefined, 'html'],
  [chrome, 'html'],
  ['text/markdown', 'markdown'],
  ['text/markdown, text/html;q=0.8', 'markdown'],
  ['text/html, text/markdown;q=0.5', 'html'],
  ['text/markdown;q=0, */*', 'html'],
  ['text/plain', 'html'],
  ['application/pdf', 'html'],
]

for (const [accept, expected] of cases) {
  test(`/om with Accept "${accept ?? '(none)'}" gets ${expected}`, async ({ request }) => {
    const res = await request.get(`${site}/om`, {
      headers: accept ? { Accept: accept } : {},
      maxRedirects: 0,
    })
    expect(res.status()).toBe(200)
    expect(res.headers().vary).toMatch(/Accept/)
    if (expected === 'markdown') {
      expect(res.headers()['content-type']).toBe('text/markdown; charset=utf-8')
      expect(res.headers().link).toContain('rel="canonical"')
    } else {
      expect(res.headers()['content-type']).toMatch(/^text\/html/)
      expect(res.headers().link).toBe('</om.md>; rel="alternate"; type="text/markdown"')
    }
  })
}

test('the site serves llms.txt and Markdown copies', async ({ request }) => {
  for (const path of ['/llms.txt', '/llms-full.txt', '/sitemap.md', '/index.md', '/om.md']) {
    const res = await request.get(`${site}${path}`)
    expect(res.status(), path).toBe(200)
    expect(res.headers()['content-type'], path).toMatch(/charset=utf-8/)
  }
})

test('a trailing slash redirects to the page', async ({ request }) => {
  const res = await request.get(`${site}/om/?a=1`, { maxRedirects: 0 })
  expect(res.status()).toBe(301)
  expect(res.headers().location).toBe('/om?a=1')
})

test('files that do not exist are 404 on both hosts, not a page', async ({ request, baseURL }) => {
  for (const host of [site, baseURL]) {
    for (const path of ['/.well-known/mcp.json', '/openapi.json', '/nope.txt']) {
      const res = await request.get(`${host}${path}`, { maxRedirects: 0 })
      expect(res.status(), `${host}${path}`).toBe(404)
    }
  }
})

test('the app shell still loads and is noindex', async ({ request, baseURL }) => {
  const res = await request.get(`${baseURL}/login`)
  expect(res.status()).toBe(200)
  expect(await res.text()).toContain('<meta name="robots" content="noindex"')
})
