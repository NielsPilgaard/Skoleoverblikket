---
title: 'ADR: Static Astro marketing site on the apex, app on app.skoleoverblikket.dk'
status: 'Accepted'
date: '2026-12-18'
authors: 'Niels Pilgaard Grøndahl'
tags: ['architecture', 'frontend', 'seo', 'hosting']
supersedes: ''
superseded_by: ''
description: >-
  The public pages are a static Astro site (site/) served by nginx on skoleoverblikket.dk, with a
  Markdown copy of every page for AI agents. The React app moves to app.skoleoverblikket.dk and is
  noindex. Content shared by both (features, prices, changelog, sub-processors) stays in web/src/content.
---

# ADR: Static Astro marketing site on the apex, app on app.skoleoverblikket.dk

## TL;DR

`skoleoverblikket.dk` is a static Astro site in `site/`, built to HTML and Markdown and served by nginx, which picks the Markdown copy for `Accept: text/markdown`. The React SPA in `web/` is only the app, on `app.skoleoverblikket.dk`, and sends `noindex`. Both read the same content modules in `web/src/content/`, so prices and features can't drift. The API answers on both hosts under `/api`.

## Status

**Accepted**

## Context

The landing page, legal pages and changelog were routes in the React SPA, prerendered at build time with `entry-server.tsx` and `prerender.mjs`. That worked for search engines, but every new SEO or agent-readiness need ([task 75](../../tasks/75-agent-readable-site.md)) meant more custom build code in the app: Markdown copies, a sitemap with dates, `llms.txt`, a 404 page, per-route headers. App routes and marketing routes shared one host, so every app URL was an indexable copy of the landing page title, and nginx had to tell the two kinds of route apart.

With no paying schools yet, moving the app to a subdomain cost nothing: no bookmarks, Keycloak sessions or customer links to break.

## Decision

- `site/`: Astro, static output (`build.format: 'file'`, no trailing slash), Tailwind with the same theme as `web/`. Pages are `.astro` files with no client framework; the small scripts (price toggle, demo form) are inline.
- At build, an integration converts each page's `<main>` to Markdown with turndown (frontmatter, closing `## Sitemap`) and writes `sitemap.md` and `llms-full.txt`. `llms.txt` and the XML sitemap are generated from one route table (`site/src/lib/routes.ts`). The build fails when the route table and the pages disagree.
- nginx (`site/nginx/`) uses njs to parse `Accept` with q-values and serves `/om.md` for `/om` when Markdown is strictly preferred, with `Vary: Accept` and `Link` headers. Ties and unknown types get HTML; it never answers 406.
- `web/` keeps only the app. Its shell sends `noindex`. Old marketing paths on the app host and old app paths on the apex return 301 to the other host.
- Shared content lives in `web/src/content/` (`features.ts` with icons as SVG strings, `pricing.ts`, `changelog.ts`, `dataProcessing.ts`) and is imported by both builds.
- Traefik routes `skoleoverblikket.dk` to the `site` container, except `/api`, which goes to the API on both hosts.

## Consequences

### Positive

- **POS-001**: Pages are plain HTML with no JavaScript bundle, so they load fast and every crawler and agent sees the full text.
- **POS-002**: Agents get clean Markdown from the same URL, plus `llms.txt`, without any code in the app.
- **POS-003**: The app no longer carries prerendering, `SeoMeta` or public routes, and none of its URLs can show up in search results.

### Negative

- **NEG-001**: A third build and container (`site`) in CI, deploy and the dev stack.
- **NEG-002**: Two hosts: Keycloak redirect URIs, `App__BaseUrl` and email links must name the app host, and links between the two must be absolute.
- **NEG-003**: Landing-page components are `.astro`, so they can't reuse React components from `web/`. Only content modules are shared.

## Alternatives Considered

### Keep prerendering in the SPA

- **ALT-001**: **Description**: Extend `prerender.mjs` with Markdown copies, `llms.txt` and route metadata.
- **ALT-002**: **Rejection Reason**: Rebuilds what a static site generator already does, and keeps marketing and app routes mixed on one host.

### Next.js or another server-rendered framework

- **ALT-003**: **Description**: A Node server rendering the public pages, with middleware for negotiation.
- **ALT-004**: **Rejection Reason**: A running Node process for pages that change weekly. Static files on nginx use 32 MB of memory and fit the infrastructure budget.

### Cloudflare "Markdown for Agents"

- **ALT-005**: **Description**: Let Cloudflare convert HTML to Markdown at the edge.
- **ALT-006**: **Rejection Reason**: Needs a paid plan and a US vendor in front of the site; the build already produces better Markdown.

## Implementation Notes

- **IMP-001**: Rollout needs a DNS record for `app.skoleoverblikket.dk` and the Keycloak client update in [DEPLOYMENT.md](../DEPLOYMENT.md) before the first deploy with the `site` service.
- **IMP-002**: A new public page is an `.astro` file plus an entry in `site/src/lib/routes.ts`; it then gets a Markdown copy, a sitemap entry and an `llms.txt` line. See [FEATURES.md](../FEATURES.md#agent-readable-site).

## Related Decisions

- [tech-stack](tech-stack.md) — React + Vite stays the app's frontend; this adds Astro for the public pages
- [monorepo-openapi](monorepo-openapi.md) — `site/` is a third project in the same monorepo
- [path-based-tenant-routing](path-based-tenant-routing.md) — tenant paths now live on `app.skoleoverblikket.dk`
