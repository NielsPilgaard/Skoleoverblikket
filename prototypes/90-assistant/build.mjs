// Inlines the app's Tailwind v4 theme into one HTML file.
// node build.mjs <folder with node_modules, e.g. ../../../../../web>
import { readFileSync, writeFileSync, mkdirSync } from 'node:fs'
import { createRequire } from 'node:module'
import { resolve, join } from 'node:path'
import { pathToFileURL } from 'node:url'
const here = import.meta.dirname
const web = resolve(process.argv[2] ?? join(here, '../../web'))
const req = createRequire(join(web, 'package.json'))
const vite = createRequire(req.resolve('@tailwindcss/vite'))
const { compile } = await import(pathToFileURL(vite.resolve('@tailwindcss/node')).href.replace(/index\.js$/, 'index.mjs'))
const { Scanner } = vite('@tailwindcss/oxide')
const src = ['index.src.html', 'app.js'].map((f) => readFileSync(join(here, f), 'utf8'))
const css = await compile(readFileSync(join(here, '../../web/src/index.css'), 'utf8'), { base: web, onDependency() {} })
const classes = new Scanner({}).scanFiles(src.map((content) => ({ content, extension: 'html' })))
mkdirSync(join(here, 'dist'), { recursive: true })
writeFileSync(join(here, 'dist/index.html'), src[0].replace('/*TAILWIND*/', () => css.build(classes)).replace('/*APP*/', () => src[1]))
