// Content negotiation for the marketing site, loaded by nginx (njs). Pages exist as HTML and as
// Markdown (scripts/markdown-variants.mjs); this picks one per request and the Link header to send.
// Rules from https://acceptmarkdown.com/guides/accept-parsing: an entry's q-value counts, an exact
// type beats text/*, which beats */*, and q=0 means never. Markdown wins only when it scores
// strictly higher, so a missing header, */*, a tie or anything unknown gets HTML. Never 406.

const SITE = 'https://skoleoverblikket.dk'

function parse(header) {
  return header
    .split(',')
    .map((part) => {
      const pieces = part.trim().toLowerCase().split(';')
      let q = 1
      for (let i = 1; i < pieces.length; i++) {
        const pair = pieces[i].trim().split('=')
        if (pair[0] === 'q') {
          const n = Number.parseFloat(pair[1])
          q = Number.isNaN(n) ? 1 : Math.min(Math.max(n, 0), 1)
        }
      }
      return { type: pieces[0].trim(), q: q }
    })
    .filter((entry) => entry.type)
}

function score(entries, type) {
  const range = `${type.split('/')[0]}/*`
  let best = null
  // Plain for loops: njs's own engine has no for...of and no destructuring.
  for (let i = 0; i < entries.length; i++) {
    const entry = entries[i]
    const specificity = entry.type === type ? 3 : entry.type === range ? 2 : entry.type === '*/*' ? 1 : 0
    if (specificity && (!best || specificity > best.specificity)) best = { specificity, q: entry.q }
  }
  return best ? best.q : 0
}

function variant(r) {
  const accept = r.headersIn.Accept
  if (!accept) return 'html'
  const entries = parse(accept)
  return score(entries, 'text/markdown') > score(entries, 'text/html') ? 'md' : 'html'
}

// Pages advertise their Markdown copy; the Markdown points back at the page. Files get nothing.
function link(r) {
  // The path as requested: try_files has already changed r.uri to the file it found (/om.html).
  const uri = r.variables.request_uri.split('?')[0]
  if (uri.endsWith('.md')) {
    const page = uri === '/index.md' ? '/' : uri.slice(0, -3)
    return `<${SITE}${page}>; rel="canonical"`
  }
  if (uri.slice(uri.lastIndexOf('/') + 1).includes('.')) return ''
  if (variant(r) === 'md') return `<${SITE}${uri}>; rel="canonical"`
  const markdown = uri === '/' ? '/index.md' : `${uri}.md`
  return `<${markdown}>; rel="alternate"; type="text/markdown"`
}

export default { variant, link }
