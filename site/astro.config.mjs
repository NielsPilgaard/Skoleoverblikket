// @ts-check
import sitemap from '@astrojs/sitemap'
import tailwindcss from '@tailwindcss/vite'
import { defineConfig } from 'astro/config'
import markdownVariants from './scripts/markdown-variants.mjs'
import { routes } from './src/lib/routes.ts'

const lastModified = new Map(routes.map((r) => [`https://skoleoverblikket.dk${r.path === '/' ? '/' : r.path}`, r]))

// Static marketing site for skoleoverblikket.dk. The app lives on app.skoleoverblikket.dk (web/).
// Pages are plain HTML with no framework JavaScript; see docs/adr for why this is not part of web/.
export default defineConfig({
  site: 'https://skoleoverblikket.dk',
  // /om, not /om/: om.html next to om.md, so nginx can pick either for the same URL.
  trailingSlash: 'never',
  build: { format: 'file' },
  integrations: [
    sitemap({
      filter: (page) => !page.endsWith('/404'),
      // lastmod, changefreq and priority from the route table.
      serialize: (item) => {
        const route = lastModified.get(item.url)
        if (!route) return item
        return {
          ...item,
          lastmod: route.lastModified,
          changefreq: /** @type {import('@astrojs/sitemap').SitemapItem['changefreq']} */ (route.changefreq),
          priority: route.priority,
        }
      },
    }),
    markdownVariants({ routes }),
  ],
  vite: {
    plugins: [tailwindcss()],
    server: {
      // The demo form posts to the API. In production Traefik routes /api on this host to the API.
      proxy: { '/api': { target: 'http://127.0.0.1:5000', changeOrigin: true } },
    },
  },
  server: { port: 4321 },
})
