const $ = (s, r = document) => r.querySelector(s)
const esc = (s) => String(s).replace(/[&<>"']/g, (c) => `&#${c.charCodeAt(0)};`)
const svg = (d, n = 18) => `<svg width="${n}" height="${n}" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">${d}</svg>`
const I = {
  grid: '<rect x="3" y="3" width="7" height="7"/><rect x="14" y="3" width="7" height="7"/><rect x="14" y="14" width="7" height="7"/><rect x="3" y="14" width="7" height="7"/>',
  people: '<path d="M17 21v-2a4 4 0 0 0-4-4H5a4 4 0 0 0-4 4v2"/><circle cx="9" cy="7" r="4"/><path d="M23 21v-2a4 4 0 0 0-3-3.87"/><path d="M16 3.13a4 4 0 0 1 0 7.75"/>',
  person: '<path d="M20 21v-2a4 4 0 0 0-4-4H8a4 4 0 0 0-4 4v2"/><circle cx="12" cy="7" r="4"/>',
  cal: '<rect x="3" y="4" width="18" height="18" rx="2"/><line x1="16" y1="2" x2="16" y2="6"/><line x1="8" y1="2" x2="8" y2="6"/><line x1="3" y1="10" x2="21" y2="10"/>',
  clock: '<circle cx="12" cy="12" r="10"/><polyline points="12 6 12 12 16 14"/>',
  roll: '<path d="M23 4v6h-6"/><path d="M1 20v-6h6"/><path d="M3.51 9a9 9 0 0 1 14.85-3.36L23 10M1 14l4.64 4.36A9 9 0 0 0 20.49 15"/>',
  sub: '<path d="M16 21v-2a4 4 0 0 0-4-4H6a4 4 0 0 0-4 4v2"/><circle cx="9" cy="7" r="4"/><polyline points="16 11 18 13 22 9"/>',
  book: '<path d="M2 3h6a4 4 0 0 1 4 4v14a3 3 0 0 0-3-3H2z"/><path d="M22 3h-6a4 4 0 0 0-4 4v14a3 3 0 0 1 3-3h7z"/>',
  home: '<path d="M3 9l9-7 9 7v11a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2z"/><polyline points="9 22 9 12 15 12 15 22"/>',
  mail: '<rect x="2" y="4" width="20" height="16" rx="2"/><path d="m22 6-10 7L2 6"/>',
  folder: '<path d="M22 19a2 2 0 0 1-2 2H4a2 2 0 0 1-2-2V5a2 2 0 0 1 2-2h5l2 3h9a2 2 0 0 1 2 2z"/>',
  up: '<path d="M21 15v4a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2v-4"/><polyline points="17 8 12 3 7 8"/><line x1="12" y1="3" x2="12" y2="15"/>',
  gear: '<circle cx="12" cy="12" r="3"/><path d="M12 2v3M12 19v3M2 12h3M19 12h3M4.9 4.9l2.1 2.1M17 17l2.1 2.1M4.9 19.1 7 17M17 7l2.1-2.1"/>',
  bell: '<path d="M18 8a6 6 0 0 0-12 0c0 7-3 9-3 9h18s-3-2-3-9"/><path d="M13.7 21a2 2 0 0 1-3.4 0"/>',
  search: '<circle cx="11" cy="11" r="8"/><line x1="21" y1="21" x2="16.65" y2="16.65"/>',
  x: '<line x1="18" y1="6" x2="6" y2="18"/><line x1="6" y1="6" x2="18" y2="18"/>',
  help: '<circle cx="12" cy="12" r="10"/><path d="M9.1 9a3 3 0 0 1 5.8 1c0 2-3 3-3 3"/><line x1="12" y1="17" x2="12.01" y2="17"/>',
  go: '<polyline points="9 10 4 15 9 20"/><path d="M20 4v7a4 4 0 0 1-4 4H4"/>',
  dots: '<circle cx="5" cy="12" r="1.5"/><circle cx="12" cy="12" r="1.5"/><circle cx="19" cy="12" r="1.5"/>',
}
const logo = (n, dark) => `<svg width="${n}" height="${n}" viewBox="0 0 32 32" fill="none" aria-hidden="true" class="shrink-0"><g stroke="${dark ? '#fff' : '#1f6321'}" stroke-width="2" stroke-linejoin="round" stroke-linecap="round"><polyline points="2,14 16,3 30,14"/><rect x="5" y="14" width="22" height="16" rx="1.5"/></g><g stroke="${dark ? '#ffffff66' : '#7db87d'}" stroke-width="1.2"><path d="M12 14v16M20 14v16M5 19h22M5 24h22"/></g></svg>`

/* ---------- invented school ---------- */
const SCHOOL = 'Eksempelskolen'
const ROLE = { l: 'Lærer', p: 'Pædagog', v: 'Vikar', a: 'Sekretær' }
const STAFF = [
  ['Anne Lise Holm', 'l'],
  ['Bo Lauritsen', 'l'],
  ['Frank Mortensen', 'l'],
  ['Hanne Thomsen', 'a'],
  ['Jonas Vinther', 'l'],
  ['Karen Bach', 'l'],
  ['Lone Dahl', 'v'],
  ['Mette Lund', 'l'],
  ['Mette Skov', 'l'],
  ['Sofie Krogh', 'p'],
  ['Viggo Friis', 'p'],
].map(([name, role]) => ({ name, role }))
const CLASSES = ['0.a', '1.a', '1.b', '2.a', '3.b', '4.a', '5.a', '6.b', '7.a', 'Bikuben']
const ROOMS = ['Lokale 4', 'Lokale 7', 'Lokale 9', 'Billedkunst', 'Gymnastiksalen', 'Musiklokalet']
// class, from, to, subject, teacher, room. Monday 14 December.
const MON = [
  ['1.a', '8.00', '9.30', 'Dansk', 'Anne Lise Holm', 'Lokale 4'],
  ['1.a', '10.00', '10.45', 'Dansk', 'Anne Lise Holm', 'Lokale 4'],
  ['1.a', '10.45', '11.30', 'Matematik', 'Karen Bach', 'Lokale 4'],
  ['1.a', '12.15', '13.00', 'Musik', 'Bo Lauritsen', 'Musiklokalet'],
  ['1.a', '13.00', '13.45', 'Billedkunst', 'Mette Lund', 'Billedkunst'],
  ['3.b', '8.00', '9.30', 'Matematik', 'Jonas Vinther', 'Lokale 7'],
  ['3.b', '10.00', '10.45', 'Engelsk', 'Frank Mortensen', 'Lokale 7'],
  ['3.b', '10.45', '11.30', 'Dansk', 'Mette Skov', 'Lokale 7'],
  ['3.b', '12.15', '13.00', 'Natur/teknologi', 'Karen Bach', 'Lokale 7'],
  ['5.a', '8.00', '9.30', 'Dansk', 'Mette Skov', 'Lokale 9'],
  ['5.a', '10.00', '10.45', 'Musik', 'Bo Lauritsen', 'Musiklokalet'],
  ['5.a', '10.45', '11.30', 'Engelsk', 'Frank Mortensen', 'Lokale 9'],
  ['5.a', '12.15', '13.00', 'Matematik', 'Jonas Vinther', 'Lokale 9'],
].map(([cls, from, to, sub, who, room], id) => ({ id, cls, from, to, sub, who, room }))
const THU = { '1.a': ['Dansk 8.00–9.30', 'Idræt 10.00–11.30', 'Kristendom 12.15–13.00'] }
const DAYS = ['mandag', 'tirsdag', 'onsdag', 'torsdag', 'fredag']
const dayLabel = (n) => new Date(2026, 11, 14 + n).toLocaleDateString('da-DK', { weekday: 'long', day: 'numeric', month: 'long' })
const cap = (s) => s[0].toUpperCase() + s.slice(1)
const first = (n) => n.split(' ').slice(0, -1).join(' ')
const NOW = 620
const min = (t) => {
  const [h, m] = t.split('.')
  return h * 60 + +m
}
const isNow = (l) => min(l.from) <= NOW && NOW < min(l.to)

const PAGES = [
  ['dashboard', 'Oversigt', 'grid', '', 'forside start'],
  ['klasser', 'Klasser', 'people', 'Planlægning', 'skema skemaer lektioner'],
  ['kalender', 'Kalender', 'cal', 'Planlægning', 'ferie lukkedage events'],
  ['sfo', 'SFO', 'clock', 'Planlægning', 'fritidsordning vagter'],
  ['ferie', 'Ferietilmelding', 'cal', 'Planlægning', 'ferieindmelding feriepasning'],
  ['aarsrul', 'Årsrul', 'roll', 'Planlægning', 'nyt skoleår afslut'],
  ['medarbejdere', 'Medarbejdere', 'person', 'Stamdata', 'lærere pædagoger personale ansatte'],
  ['cover', 'Vikardækning', 'sub', 'Stamdata', 'sygemelding syg fravær vikarer'],
  ['fag', 'Fag', 'book', 'Stamdata', ''],
  ['lokaler', 'Lokaler', 'home', 'Stamdata', 'rum'],
  ['elever', 'Elever', 'person', 'Stamdata', 'børn'],
  ['foraeldre', 'Forældre', 'person', 'Stamdata', ''],
  ['import', 'Importer data', 'up', 'Stamdata', 'excel'],
  ['fravaer', 'Fravær', 'clock', 'Kontakt', 'fremmøde elevfravær'],
  ['kontaktbog', 'Kontaktbog', 'book', 'Kontakt', ''],
  ['beskeder', 'Beskeder', 'mail', 'Kontakt', 'skriv sms gruppebesked'],
  ['filer', 'Filer', 'folder', 'Filer & Eksport', 'dokumenter'],
  ['indstillinger', 'Indstillinger', 'gear', 'foot', 'logo skolens navn ringetider'],
  ['konto', 'Min konto', 'person', 'foot', 'adgangskode login'],
].map(([id, label, icon, group, words]) => ({ id, label, icon, group, words }))
const page = (id) => PAGES.find((p) => p.id === id)

const ARTICLES = [
  {
    title: 'Tilføj en ny medarbejder',
    re: /(tilføj|opret|ny|invit|add).*(lærer|pædagog|medarbejder|ansat|teacher)/,
    to: 'medarbejdere',
    steps: [
      'Gå til Medarbejdere, og tryk på Opret medarbejder.',
      'Skriv navn og e-mail, og vælg rollen Lærer.',
      'Gem, og send invitationen fra medarbejderens linje.',
      'Læreren får en e-mail med et link og vælger selv sin adgangskode.',
    ],
  },
  {
    title: 'Afslut skoleåret',
    re: /(skoleår|school year|årsrul|nyt år)/,
    to: 'aarsrul',
    steps: [
      'Tjek, at sommerferien står i Kalender.',
      'Gå til Årsrul, og tryk på Start årsrul.',
      'Ret klassernes nye navne, og sæt kryds ved de klasser, der skal arkiveres.',
      'Tryk på Udfør årsrul.',
      'Opret skemaer til de nye klasser under Klasser.',
      'Fjern adgangen for medarbejdere, der stopper.',
    ],
  },
  {
    title: 'Sæt skolens logo ind',
    re: /logo/,
    to: 'indstillinger',
    lead: 'Ja, det kan du.',
    steps: [
      'Gå til Indstillinger, og find Skolelogo.',
      'Vælg billedet på din computer. Det bliver gemt med det samme.',
      'Logoet står nu øverst i menuen hos alle på skolen.',
    ],
  },
  {
    title: 'Meld en fejl til os',
    re: /(fejl|bug|virker ikke|support)/,
    steps: [
      'Skriv til kontakt@skoleoverblikket.dk.',
      'Fortæl, hvad du prøvede, og hvad der skete.',
      'Vedhæft gerne et skærmbillede uden elevers navne.',
    ],
  },
  {
    title: 'Find en vikar til en lektion',
    re: /(finder|hvordan).*vikar/,
    to: 'cover',
    steps: ['Gå til Vikardækning, og vælg den, der er fraværende.', 'Vælg en ledig vikar ud for lektionen.'],
  },
]

/* ---------- state ---------- */
const CTL = {
  place: ['Where the box sits', { A: 'A. In the menu', B: 'B. Top bar', C: 'C. Oversigt' }],
  perm: ['Asking permission', { 1: '1. Quiet line', 2: '2. Right away', 3: '3. Wait' }],
  auto: ['Full auto', { no: 'Off', yes: 'On' }],
  dev: ['Screen', { laptop: 'Laptop', phone: 'Phone' }],
  ai: ['AI', { on: 'Working', slow: 'Too slow', off: 'Off' }],
}
const S = { place: 'A', perm: '1', auto: 'no', dev: innerWidth < 700 ? 'phone' : 'laptop', ai: 'on' }
const fresh = () =>
  Object.assign(S, {
    page: 'dashboard', arg: null, consent: null, sent: 0, kept: [], open: false, more: false,
    q: '', res: null, busy: false, form: null, note: null, modal: null, hot: null, ask: 'shut', sentMsg: null, log: [], sure: null,
    abs: [
      { id: 1, name: 'Karen Bach', from: 0, to: 0, subs: {} },
      { id: 2, name: 'Viggo Friis', from: 2, to: 3, subs: {} },
    ],
  })
fresh()

const K = new Map()
let kn = 0
const on = (f) => {
  K.set(String(++kn), f)
  return `data-k="${kn}"`
}
const lessonsOf = (a) => (a.from === 0 ? MON.filter((l) => l.who === a.name) : [])
const missing = () => S.abs.flatMap((a) => lessonsOf(a).filter((l) => !a.subs[l.id]).map((l) => ({ a, l })))
const range = (a) => cap(dayLabel(a.from)) + (a.to > a.from ? ` til ${dayLabel(a.to)}` : '')

/* ---------- pretend understanding ---------- */
const nameRe = (n, g = '') => new RegExp(`(?<![\\wæøå])${n}(s)?(?![\\wæøå])`, `i${g}`)
// Each mention resolves on its own: "Frank Mortensen og Mette" is Frank plus both Mettes.
function people(q) {
  const full = STAFF.filter((s) => nameRe(s.name).test(q))
  const rest = full.reduce((t, s) => t.replace(nameRe(s.name, 'g'), ' '), q)
  return [...full, ...STAFF.filter((s) => !full.includes(s) && nameRe(first(s.name)).test(rest))]
}
function redact(q) {
  let n = 0
  let out = q
  for (const s of people(q)) {
    const forms = [s.name, first(s.name)].filter((f) => nameRe(f).test(out))
    if (!forms.length) continue
    const tag = `[person ${++n}]`
    for (const f of forms) out = out.replace(nameRe(f, 'g'), tag)
  }
  return out
}
function cls(q) {
  const m = q.match(/(\d)\s?\.?\s?([abc])(?![a-zæøå])/i)
  const c = m && `${m[1]}.${m[2].toLowerCase()}`
  return CLASSES.includes(c) ? c : null
}
function dates(q) {
  const ds = DAYS.map((d, i) => [q.search(d), i]).filter((x) => x[0] >= 0).sort((a, b) => a[0] - b[0]).map((x) => x[1])
  if (/resten af ugen/.test(q)) return [0, 4]
  if (/i morgen/.test(q)) return [1, 1]
  if (ds.length > 1) return [ds[0], Math.max(ds[0], ds[1])]
  if (ds.length) return /til /.test(q) ? [0, ds[0]] : [ds[0], ds[0]]
  return [0, 0]
}
const link = (label, id, arg) => ({ label, go: () => go(id, arg) })
function near(q) {
  const ws = q.toLowerCase().split(/[^\wæøå.]+/).filter((w) => w.length > 2 && !/^(hvor|hvad|hvem|kan|til|alle|det|den|har|havde|sidst|hvornår)$/.test(w))
  const hit = (t) => ws.some((w) => t.toLowerCase().includes(w.slice(0, 5)))
  return [
    ...ARTICLES.filter((a) => hit(a.title)).map((a) => ({ label: a.title, sub: 'Hjælp', icon: 'help', run: () => show({ t: 'art', a }) })),
    ...PAGES.filter((p) => hit(`${p.label} ${p.words}`)).map((p) => ({ label: p.label, sub: 'Side', icon: p.icon, run: () => go(p.id) })),
  ].slice(0, 3)
}
/** Returns a function (open something) or an answer to show. */
function think(raw) {
  const q = raw.toLowerCase().trim()
  const who = people(raw)
  const c = cls(q)
  const d = dates(q)
  const sick = /(syg|væk|fravær|sick)/.test(q)
  const openAbsence = (s) =>
    go('cover', null, {
      form: { name: s?.name ?? '', from: d[0], to: d[1] },
      note: { q: raw, text: s ? null : 'Vi fandt ingen medarbejder med det navn. Vælg selv på listen.' },
    })
  const coverLink = link('Åbn Vikardækning', 'cover')

  if (who.length && sick && /(ikke|alligevel|rask)/.test(q)) {
    const a = S.abs.find((x) => x.name === who[0].name)
    if (!a) return { t: 'ans', text: `${who[0].name} er ikke meldt fraværende.`, link: coverLink }
    return () => go('detail', a.id, { note: { q: raw, text: 'Her er fraværet. Du kan slette det nederst på siden.' } })
  }
  const how = /(hvordan|kan jeg|kan vi|hvad gør|how|can i|what do|logo)/.test(q) && !/^(meld|skriv)/.test(q)
  const art = how && ARTICLES.find((a) => a.re.test(q))
  if (art) return { t: 'art', a: art }

  if (/^(hvem|er|is|who)\s.*(syg|fraværende|sick)/.test(q)) {
    const today = S.abs.filter((a) => a.from === 0).map((a) => a.name)
    const text = who.length
      ? `${who[0].name} er ${today.includes(who[0].name) ? '' : 'ikke '}meldt fraværende i dag.`
      : today.length
        ? `${today.join(' og ')} er meldt fraværende i dag.`
        : 'Ingen er meldt fraværende i dag.'
    return { t: 'ans', text, link: coverLink }
  }
  if (/mangler.*vikar/.test(q) && !c) {
    const m = missing()
    const text = m.length
      ? `Ja, ${m.length} ${m.length > 1 ? 'lektioner' : 'lektion'} i dag: ${m.map(({ l }) => `${l.cls} ${l.sub.toLowerCase()} kl. ${l.from}`).join(', ')}.`
      : 'Nej, alle lektioner er dækket i dag.'
    return { t: 'ans', text, link: coverLink }
  }
  if (c && /^(hvem|hvad|hvor).*(har|er|laver)/.test(q)) {
    const l7 = link(`Åbn skemaet for ${c}`, 'skema', c)
    if (d[0] === 3 && THU[c]) return { t: 'ans', text: `På torsdag har ${c}: ${THU[c].join(', ')}.`, link: l7 }
    if (d[0] === 0) {
      const ls = MON.filter((l) => l.cls === c)
      const l = ls.find(isNow)
      const n = ls.find((x) => min(x.from) > NOW)
      const text = l
        ? `${c} har ${l.sub.toLowerCase()} med ${first(l.who)} i ${l.room} til kl. ${l.to}.`
        : n
          ? `${c} har ikke time nu. Næste er ${n.sub.toLowerCase()} kl. ${n.from}.`
          : `${c} har ingen lektioner lige nu.`
      return { t: 'ans', text, link: l7 }
    }
  }
  if (who.length && /^hvor er/.test(q)) {
    const l = MON.find((x) => x.who === who[0].name && isNow(x))
    const text = l ? `${first(l.who)} har ${l.cls} til ${l.sub.toLowerCase()} i ${l.room} til kl. ${l.to}.` : `${first(who[0].name)} har ingen lektion lige nu.`
    return { t: 'ans', text, link: link('Åbn Medarbejdere', 'medarbejdere', who[0].name) }
  }
  if (/ledig/.test(q) && /(lokale|musik|gym|billed)/.test(q)) {
    const busy = (r) => MON.find((l) => l.room === r && isNow(l))
    const r = ROOMS.find((x) => q.includes(/^lok/i.test(x) ? x.toLowerCase() : x.toLowerCase().slice(0, 5)))
    const b = r && busy(r)
    const text = !r
      ? `Ledige lige nu: ${ROOMS.filter((x) => !busy(x)).join(', ')}.`
      : b
        ? `Nej, ${r} er optaget af ${b.cls} til kl. ${b.to}.`
        : `Ja, ${r} er ledigt lige nu.`
    return { t: 'ans', text, link: link('Åbn Lokaler', 'lokaler') }
  }
  if (/vikar/.test(q) && c) {
    const m = missing().filter(({ l }) => l.cls === c)
    if (!m.length) return { t: 'ans', text: `${c} mangler ikke vikar i dag.`, link: coverLink }
    const open = ({ a, l }) => go('detail', a.id, { hot: l.id, note: { q: raw, text: `${c} mangler vikar til ${l.sub.toLowerCase()} kl. ${l.from}. Vælg en ledig vikar ud for lektionen.` } })
    if (m.length === 1) return () => open(m[0])
    return { t: 'pick', text: `${c} mangler vikar til ${m.length} lektioner. Hvilken?`, opts: m.map((x) => ({ label: `${x.l.sub} kl. ${x.l.from}`, sub: `${x.a.name} er fraværende`, run: () => open(x) })) }
  }
  if (/^(skriv|send|besked)/.test(q)) {
    const parents = /foræld/.test(q)
    const aud =
      parents && c ? [`Forældre i ${c}`, 38]
      : parents && /sfo/.test(q) ? ['SFO-forældre', 96]
      : parents ? ['Alle forældre', 412]
      : /sfo/.test(q) ? ['SFO-personale', 4]
      : /(personale|medarbejder|lærere|alle)/.test(q) && !c ? ['Alt personale', 25]
      : null
    if (aud) {
      const i = raw.indexOf(':')
      const body = i > 0 ? raw.slice(i + 1).trim() : ''
      if (S.auto === 'yes' && body && !parents) return { t: 'auto', aud, body }
      const text = S.auto === 'yes' && parents ? 'Beskeder til forældre sender vi aldrig af sig selv. Tjek, at det passer.' : null
      return () => go('beskeder', null, { modal: { aud: aud[0], n: aud[1], body, step: 'compose' }, note: { q: raw, text } })
    }
  }
  if (sick && (/^(meld|registr)/.test(q) || who.length || /jeg er syg/.test(q))) {
    const list = /jeg er syg/.test(q) ? STAFF.filter((s) => s.role === 'a') : who
    if (list.length > 1) return { t: 'pick', text: `Hvem er ${/syg/.test(q) ? 'syg' : 'væk'}?`, opts: list.map((s) => ({ label: s.name, sub: ROLE[s.role], run: () => openAbsence(s) })) }
    if (S.auto === 'yes' && list.length && /^(meld|registr|jeg er syg)/.test(q)) {
      const name = list[0].name
      if (S.abs.some((a) => a.name === name && a.from <= d[1] && a.to >= d[0])) return { t: 'ans', text: `${name} er allerede meldt fraværende.`, link: coverLink }
      return { t: 'auto', name, d }
    }
    return () => openAbsence(list[0])
  }
  return { t: 'miss' }
}

/* ---------- moves ---------- */
let timer
let typing
function go(id, arg = null, more = {}) {
  Object.assign(S, { page: id, arg, form: null, note: null, modal: null, hot: null, open: false, more: false, q: '', res: null, busy: false, ask: 'shut' }, more)
  render()
}
function show(r) {
  Object.assign(S, { res: r, busy: false, open: true })
  paint()
}
function miss(q, wrong) {
  S.ask = S.perm === '2' ? 'open' : 'shut'
  if (S.consent === 'always') {
    S.sent++
    S.ask = 'auto'
  } else if (S.perm === '3' && S.consent !== 'never' && !S.kept.includes(q)) S.kept.push(q)
  show({ t: 'miss', q, wrong, near: near(q) })
}
/* Full auto: do it, keep it in the log, offer undo. A message waits 60 seconds, because e-mails can't be called back. */
function act(r) {
  const id = Date.now()
  if (r.name) {
    S.abs.unshift({ id, name: r.name, from: r.d[0], to: r.d[1], subs: {} })
    const when = r.d[1] ? `fra ${dayLabel(r.d[0])} til ${dayLabel(r.d[1])}` : 'i dag'
    S.log.unshift({ id, text: `${r.name} er meldt fraværende ${r.d[0] && r.d[0] === r.d[1] ? dayLabel(r.d[0]) : when}.`, state: 'done', link: link('Åbn fraværet', 'detail', id) })
  } else S.log.unshift({ id, text: `Gruppebesked til ${r.aud[0]} (${r.aud[1]})`, body: r.body, state: 'wait', left: 60, link: link('Åbn Beskeder', 'beskeder') })
  const { open, q } = S
  render()
  Object.assign(S, { open, q })
  show({ t: 'did', id })
}
const subsOf = (e) => Object.values(S.abs.find((a) => a.id === e.id)?.subs ?? {})
const redraw = () => (S.page === 'konto' ? render() : paint())
function undo(e) {
  if (subsOf(e).length && S.sure !== e.id) {
    S.sure = e.id
    return redraw()
  }
  S.abs = S.abs.filter((a) => a.id !== e.id)
  Object.assign(e, { state: 'undone' })
  S.sure = null
  S.page === 'cover' || S.page === 'dashboard' || S.page === 'detail' ? render() : redraw()
}
const STATE = { done: 'Udført', wait: 'Venter', sent: 'Sendt', undone: 'Fortrudt' }
const status = (e) => (e.state === 'wait' ? `Sendes om <span data-left="${e.id}">${e.left}</span> sekunder` : STATE[e.state])
const undoBtn = (e, look) => {
  if (e.state !== 'done' && e.state !== 'wait') return ''
  const b = (t, f) => `<button type="button" ${on(f)} class="${look}">${t}</button>`
  if (S.sure !== e.id) return b('Fortryd', () => undo(e))
  const no = () => {
    S.sure = null
    redraw()
  }
  return `<span class="w-full text-sm text-gray-900">${subsOf(e).join(' og ')} er sat på som vikar og bliver taget af igen.</span>${b('Fortryd alligevel', () => undo(e))}${b('Behold fraværet', no)}`
}
setInterval(() => {
  for (const e of S.log.filter((x) => x.state === 'wait')) {
    e.left--
    if (e.left <= 0) {
      e.state = 'sent'
      redraw()
    } else for (const n of document.querySelectorAll(`[data-left="${e.id}"]`)) n.textContent = e.left
  }
}, 1000)
function ask() {
  const q = S.q.trim()
  if (!q) return
  clearTimeout(timer)
  S.open = true
  if (S.ai === 'off') {
    const a = ARTICLES.find((x) => x.re.test(q.toLowerCase()))
    return show(a ? { t: 'art', a, q } : { t: 'find', q })
  }
  S.busy = true
  S.res = null
  paint()
  timer = setTimeout(() => {
    S.busy = false
    if (S.ai === 'slow') return show({ t: 'find', q, slow: 1 })
    const r = think(q)
    if (typeof r === 'function') r()
    else if (r.t === 'miss') miss(q)
    else if (r.t === 'auto') act(r)
    else show({ ...r, q })
  }, S.ai === 'slow' ? 3000 : 600)
}
function hits(q) {
  const s = q.toLowerCase().trim()
  const f = (t) => t.toLowerCase().includes(s)
  return [
    ...PAGES.filter((p) => f(p.label) || (s.length > 2 && f(p.words))).map((p) => ({ label: p.label, sub: 'Side', icon: p.icon, run: () => go(p.id) })),
    ...CLASSES.filter(f).map((c) => ({ label: c, sub: 'Klasse', icon: 'people', run: () => go('skema', c) })),
    ...STAFF.filter((p) => f(p.name)).map((p) => ({ label: p.name, sub: ROLE[p.role], icon: 'person', run: () => go('medarbejdere', p.name) })),
    ...ROOMS.filter(f).map((r) => ({ label: r, sub: 'Lokale', icon: 'home', run: () => go('lokaler', r) })),
    ...ARTICLES.filter((a) => f(a.title)).map((a) => ({ label: a.title, sub: 'Hjælp', icon: 'help', run: () => show({ t: 'art', a, q }) })),
  ].slice(0, 6)
}
const isSentence = (q) => q.trim().split(/\s+/).length > 2 || /^(meld|skriv|find|hvem|hvad|hvor|hvordan|kan|er)\s/i.test(q)

/* ---------- the assistant's panel ---------- */
const btn = 'inline-flex items-center justify-center min-h-11 px-4 rounded-lg text-sm font-medium'
const prim = `${btn} bg-brand-600 text-white hover:bg-brand-700`
const sec = `${btn} bg-white border border-gray-300 text-gray-800 hover:bg-gray-50`
const txt = 'text-sm text-brand-700 underline underline-offset-2 hover:text-brand-900 min-h-11 text-left'
const row = (h) =>
  `<button type="button" ${on(h.run)} class="flex items-center gap-3 w-full min-h-11 px-3 py-1.5 rounded-lg text-left text-gray-800 hover:bg-brand-50 focus:bg-brand-50 focus:outline-hidden">${h.icon ? `<span class="shrink-0 text-gray-500">${svg(I[h.icon])}</span>` : ''}<span class="min-w-0 flex-1"><span class="block text-[15px]">${esc(h.label)}</span>${h.sub ? `<span class="block text-xs text-gray-500">${esc(h.sub)}</span>` : ''}</span></button>`
const askRow = (q) =>
  `<button type="button" ${on(ask)} class="flex items-center gap-3 w-full min-h-12 px-3 py-1.5 rounded-lg text-left bg-brand-50 text-brand-900 hover:bg-brand-100 focus:bg-brand-100 focus:outline-hidden"><span class="shrink-0 text-brand-600">${svg(I.go)}</span><span class="text-[15px] min-w-0"><b class="font-bold">${esc(q.trim())}</b><span class="block text-xs text-brand-800">${S.dev === 'phone' ? 'Tryk her' : 'Tryk på Enter'}</span></span></button>`
const EX = ['meld Frank syg', 'find vikar til 1.a', 'hvem har 1.a nu?', 'hvordan tilføjer jeg en ny lærer?']
const examples = () =>
  `<p class="px-3 pt-1 pb-1.5 text-sm text-gray-600">Skriv med dine egne ord. For eksempel:</p>${EX.map((e) =>
    row({
      label: e,
      icon: 'go',
      run: () => {
        S.q = e
        $('#q').value = e
        ask()
      },
    })
  ).join('')}`

const sentBox = (q) =>
  `<p class="mt-1 rounded-lg bg-gray-50 border border-gray-200 px-3 py-2 text-[15px] text-gray-900">${esc(redact(q)).replace(/\[person \d\]/g, '<span class="rounded-sm bg-brand-100 px-1">$&</span>')}</p>`
const say = (c, n) => () => {
  S.consent = c
  if (c !== 'never') S.sent += n
  S.kept = []
  S.ask = c === 'never' ? 'no' : 'thanks'
  S.perm === '3' ? render() : paint()
}
const choices = (n) =>
  `<div class="flex flex-wrap gap-2 mt-3"><button type="button" ${on(say(null, n))} class="${sec}">${n > 1 ? 'Send disse' : 'Send denne'}</button><button type="button" ${on(say('always', n))} class="${sec}">Send altid</button><button type="button" ${on(say('never', n))} class="${sec}">Nej tak</button></div>`
const smallPrint = '<p class="mt-1.5 text-sm text-gray-600">Navne, vi kender, er skiftet ud. Vi sletter teksten efter 90 dage.</p>'
function permission(q) {
  const wrap = (h) => `<div class="mt-3 pt-2 border-t border-gray-100" data-perm>${h}</div>`
  const line = (t) => wrap(`<p class="py-2 text-sm text-gray-700">${t}</p>`)
  const undo = () => {
    S.sent--
    S.ask = 'undone'
    paint()
  }
  if (S.ask === 'auto') return line(`Spørgsmålet er sendt til os, så vi kan lære det. <button type="button" ${on(undo)} class="${txt}">Fortryd</button>`)
  if (S.ask === 'undone') return line('Spørgsmålet er slettet igen.')
  if (S.ask === 'thanks') return line(S.consent ? 'Tak. Fremover får vi også de andre spørgsmål, vi ikke kan svare på.' : 'Tak. Vi har fået spørgsmålet.')
  if (S.ask === 'no') return line('Det er i orden. Vi spørger ikke igen.')
  if (S.consent === 'never' || S.perm === '3') return ''
  if (S.ask === 'shut') {
    const open = () => {
      S.ask = 'open'
      paint()
      $('[data-perm]').scrollIntoView({ block: 'nearest' })
    }
    return wrap(`<button type="button" ${on(open)} class="${txt}">Vil du hjælpe os med at lære det?</button>`)
  }
  return wrap(`<p class="pt-1 text-sm font-bold text-gray-900">Må vi gemme spørgsmålet, så vi kan lære det?</p><p class="mt-2 text-sm text-gray-600">Det her får vi:</p>${sentBox(q)}${smallPrint}${choices(1)}<p class="mt-2 text-sm text-gray-600">Du kan altid ændre det under Min konto.</p>`)
}
const wrongBtn = (q) => `<button type="button" ${on(() => miss(q, true))} class="${txt}">Det var ikke det, jeg mente</button>`
function panel() {
  const r = S.res
  if (S.busy) return '<p class="flex items-center gap-3 px-3 py-4 text-[15px] text-gray-700" role="status"><span class="size-4 rounded-full border-2 border-brand-200 border-t-brand-600 animate-spin"></span>Et øjeblik …</p>'
  if (!r) {
    if (!S.q.trim()) return examples()
    const h = hits(S.q)
    const list = h.map(row).join('')
    if (S.ai === 'off') return h.length ? list : '<p class="px-3 py-4 text-[15px] text-gray-600">Tryk på Enter for at søge i hjælpen.</p>'
    return isSentence(S.q) || !h.length ? askRow(S.q) + list : list
  }
  const big = (t) => `<p class="text-[17px] leading-snug text-gray-900">${esc(t)}</p>`
  const box = (h) => `<div class="px-3 py-3" role="status">${h}</div>`
  if (r.t === 'ans') return box(`${big(r.text)}<div class="mt-3 flex flex-wrap items-center gap-x-5 gap-y-1"><button type="button" ${on(r.link.go)} class="${prim}">${esc(r.link.label)}</button>${wrongBtn(r.q)}</div>`)
  if (r.t === 'did') {
    const e = S.log.find((x) => x.id === r.id)
    const t = e.state === 'undone' ? (e.left ? 'Fortrudt. Beskeden bliver ikke sendt.' : 'Fortrudt. Fraværet er slettet igen.') : e.body ? `${e.text}: “${e.body}”` : e.text
    return box(`${big(t)}${e.state === 'undone' || e.state === 'done' ? '' : `<p class="mt-1 text-sm text-gray-600">${status(e)}</p>`}<div class="mt-3 flex flex-wrap items-center gap-x-5 gap-y-2">${undoBtn(e, sec)}${e.state === 'undone' ? '' : `<button type="button" ${on(e.link.go)} class="${txt}">${e.link.label}</button>`}</div>`)
  }
  if (r.t === 'pick') return box(big(r.text)) + r.opts.map((o) => row({ ...o, icon: 'person' })).join('') + `<div class="px-3">${wrongBtn(r.q)}</div>`
  if (r.t === 'art') {
    const steps = r.a.steps.map((s, i) => `<li class="flex gap-3 text-[15px] text-gray-800"><span class="flex items-center justify-center size-6 shrink-0 rounded-full bg-brand-100 text-brand-800 text-sm font-bold">${i + 1}</span><span class="min-w-0">${esc(s)}</span></li>`).join('')
    const to = r.a.to ? `<button type="button" ${on(() => go(r.a.to))} class="${prim}">Gå til ${page(r.a.to).label}</button>` : ''
    return box(`${r.a.lead ? big(r.a.lead) : ''}<h3 class="font-display text-lg font-semibold text-gray-900">${esc(r.a.title)}</h3><ol class="mt-2 space-y-2">${steps}</ol><div class="mt-4 flex flex-wrap items-center gap-x-5 gap-y-1">${to}${wrongBtn(r.q ?? r.a.title)}</div>`)
  }
  if (r.t === 'find') {
    const h = near(r.q)
    const title = r.slow ? (h.length ? 'Det tager for lang tid lige nu. Måske er det en af de her?' : 'Det tager for lang tid lige nu.') : h.length ? 'Måske er det en af de her?' : 'Det fandt vi ikke.'
    return box(big(title)) + h.map(row).join('') + (r.slow ? `<div class="px-3"><button type="button" ${on(ask)} class="${txt}">Prøv igen</button></div>` : '')
  }
  const tips = r.near.length ? `<p class="mt-2 text-sm text-gray-600">Måske er det en af de her?</p><div class="-mx-3">${r.near.map(row).join('')}</div>` : ''
  return box(`${big(r.wrong ? 'Det var ærgerligt. Prøv at skrive det på en anden måde.' : 'Det kan jeg ikke hjælpe med endnu.')}${tips}<p class="mt-2 text-sm text-gray-600">Du kan også skrive til kontakt@skoleoverblikket.dk.</p>${permission(r.q)}`)
}
function field(ph) {
  const clear = () => {
    clearTimeout(timer)
    Object.assign(S, { q: '', res: null, busy: false })
    $('#q').value = ''
    paint()
    $('#q').focus()
  }
  return `<div id="field" class="relative"><span class="pointer-events-none absolute inset-y-0 left-3 flex items-center text-gray-500">${svg(I.search, 17)}</span><input id="q" autocomplete="off" aria-label="Hvad vil du?" value="${esc(S.q)}" placeholder="${ph}" class="w-full h-11 pl-9 pr-9 rounded-lg border border-gray-300 bg-white text-base text-gray-900 placeholder:text-gray-500 focus:border-brand-500 focus:outline-hidden focus:ring-2 focus:ring-brand-500/40"><button type="button" id="clear" aria-label="Ryd" ${on(clear)} class="absolute right-0 inset-y-0 w-9 flex items-center justify-center text-gray-500 hover:text-gray-800">${svg(I.x, 15)}</button></div>`
}
const pop = (c) => `<div id="panel" class="absolute z-50 bg-white border border-gray-200 rounded-xl shadow-xl p-2 overflow-y-auto text-gray-900 ${c}"></div>`

/* ---------- pages ---------- */
const h1 = (t, s) => `<div><h1 class="font-display text-2xl font-semibold text-gray-900">${esc(t)}</h1>${s ? `<p class="mt-1 text-sm text-gray-500">${esc(s)}</p>` : ''}</div>`
const card = 'bg-white border border-gray-200 rounded-xl'
const inp = 'w-full px-3 h-11 border border-gray-300 rounded-lg text-sm bg-white text-gray-900'
const lab = 'block text-sm font-medium text-gray-700 mb-1'
const daySel = (id, v) => `<select id="${id}" class="${inp}">${DAYS.map((_, i) => `<option value="${i}" ${i === v ? 'selected' : ''}>${dayLabel(i)}</option>`).join('')}</select>`
const wrapPage = (h) => `<div class="max-w-3xl mx-auto px-4 ${S.dev === 'phone' ? 'py-5' : 'py-8'} space-y-5">${h}</div>`

function noteBox() {
  if (!S.note) return ''
  const wrong = () => {
    const q = S.note.q
    Object.assign(S, { note: null, form: null, modal: null, hot: null, q, open: true, more: S.dev === 'phone' && S.place === 'A' })
    if (S.place === 'C') S.page = 'dashboard'
    render()
    miss(q, true)
  }
  return `<div class="rounded-lg bg-brand-100 text-brand-900 px-4 pt-2.5 text-sm" data-note><p>${esc(S.note.text ?? 'Det er udfyldt for dig. Tjek, at det passer.')}</p><button type="button" ${on(wrong)} class="${txt}">Det var ikke det, jeg mente</button></div>`
}

function dashboard() {
  const ph = S.dev === 'phone'
  const m = missing().length
  const tile = (l, d, id) => `<button type="button" ${on(() => go(id))} class="text-left bg-amber-50 border border-amber-200 rounded-xl px-5 py-4 hover:border-amber-300"><span class="block text-sm font-medium text-amber-900">${l}</span><span class="block text-sm text-amber-800">${d}</span></button>`
  const stat = (l, v) => `<div class="${card} px-6 py-5"><p class="text-sm text-gray-500 font-medium">${l}</p><p class="mt-1 text-3xl font-semibold tabular-nums">${v}</p></div>`
  const quick = [['klasser', 'Opret skema'], ['medarbejdere', 'Tilføj og rediger'], ['kalender', 'Ferier og events'], ['import', 'Elever og forældre']]
    .map(([id, hint]) => `<button type="button" ${on(() => go(id))} class="flex flex-col gap-2 text-left ${card} px-5 py-4 hover:border-brand-300"><span class="flex items-center justify-center size-9 rounded-lg bg-brand-50 text-brand-600">${svg(I[page(id).icon], 20)}</span><span class="text-sm font-medium">${page(id).label}</span><span class="text-sm text-gray-500">${hint}</span></button>`)
    .join('')
  const hero = S.place === 'C' ? `<section class="${card} ${ph ? 'p-3' : 'p-5'}"><h2 class="font-display text-xl font-semibold mb-3">Hvad vil du?</h2><div id="boxwrap">${field('Fx: meld Frank syg')}<div id="panel" data-inline class="mt-2"></div></div></section>` : ''
  const n = S.kept.length
  const later = S.perm !== '3' ? ''
    : n && S.consent !== 'never' ? `<section class="${card} p-5" data-perm><h2 class="text-base font-bold">${n > 1 ? `Vi kunne ikke svare på ${n} spørgsmål` : 'Vi kunne ikke svare på et spørgsmål'}</h2><p class="mt-1 text-sm text-gray-600">Må vi gemme ${n > 1 ? 'dem' : 'det'}, så vi kan lære det? Det her får vi:</p>${S.kept.map(sentBox).join('')}${smallPrint}${choices(n)}</section>`
    : S.ask === 'thanks' ? `<p class="${card} px-5 py-4 text-sm">Tak. Vi har fået det.</p>` : ''
  return `<div class="${ph ? 'p-4 space-y-5' : 'p-8 space-y-7'}">${h1('Oversigt', 'Status og nøgletal for din skole')}${hero}${later}<div class="grid ${ph ? '' : 'grid-cols-3'} gap-3">${m ? tile('Vikar mangler i dag', `${m} ${m > 1 ? 'lektioner' : 'lektion'}`, 'cover') : ''}${tile('Ulæste beskeder', '3 beskeder', 'beskeder')}</div><div><h2 class="text-sm font-semibold text-gray-700 mb-3">Genveje</h2><div class="grid ${ph ? 'grid-cols-2' : 'grid-cols-4'} gap-4">${quick}</div></div><div class="grid ${ph ? 'grid-cols-2' : 'grid-cols-3'} gap-4">${stat('Klasser', CLASSES.length)}${stat('Medarbejdere', 25)}${stat('Lokaler', ROOMS.length)}</div></div>`
}
function cover() {
  const f = S.form
  const form = f
    ? `<form id="absform" class="${card} p-5 space-y-4">${noteBox()}<div><label for="f-who" class="${lab}">Medarbejder</label><select id="f-who" required class="${inp}"><option value="">Vælg medarbejder</option>${STAFF.map((s) => `<option value="${s.name}" ${s.name === f.name ? 'selected' : ''}>${s.name}</option>`).join('')}</select></div><div class="flex gap-3"><div class="flex-1 min-w-0"><label for="f-from" class="${lab}">Fra dato</label>${daySel('f-from', f.from)}</div><div class="flex-1 min-w-0"><label for="f-to" class="${lab}">Til dato</label>${daySel('f-to', f.to)}</div></div><div><label for="f-note" class="${lab}">Note (valgfrit)</label><input id="f-note" class="${inp}"><p class="text-xs text-gray-500 mt-1">Skriv ikke diagnoser.</p></div><div class="flex gap-3"><button class="${prim}">Meld fravær</button><button type="button" ${on(() => go('cover'))} class="${btn} text-gray-600">Annuller</button></div></form>`
    : ''
  const badge = (a) => {
    if (a.from) return ''
    const ls = lessonsOf(a)
    const m = ls.filter((l) => !a.subs[l.id]).length
    if (!ls.length) return '<span class="text-xs text-gray-500">Ingen lektioner</span>'
    return m ? `<span class="px-2 py-0.5 rounded-sm text-xs font-medium bg-amber-100 text-amber-900">● ${m} ${m > 1 ? 'lektioner' : 'lektion'} mangler vikar</span>` : '<span class="px-2 py-0.5 rounded-sm text-xs font-medium bg-green-100 text-green-800">✓ Alle lektioner dækket</span>'
  }
  const list = S.abs.map((a) => `<li><button type="button" ${on(() => go('detail', a.id))} class="w-full text-left flex flex-wrap items-center justify-between gap-2 ${card} px-4 py-3 hover:border-brand-300"><span><span class="block text-sm font-medium">${a.name}</span><span class="block text-sm text-gray-600">${range(a)}</span></span>${badge(a)}</button></li>`).join('')
  const add = f ? '' : `<button type="button" ${on(() => go('cover', null, { form: { name: '', from: 0, to: 0 } }))} class="${prim}">Meld fravær for en medarbejder</button>`
  return wrapPage(`<div class="flex flex-wrap items-center justify-between gap-3">${h1('Vikardækning')}${add}</div>${form}<section><h2 class="text-sm font-semibold mb-2">Nu og kommende</h2><ul class="space-y-2">${list}</ul></section>`)
}
function detail() {
  const a = S.abs.find((x) => x.id === S.arg)
  if (!a) return cover()
  const ls = lessonsOf(a)
  const free = (l) => STAFF.filter((s) => s.role !== 'a' && s.name !== a.name && !S.abs.some((x) => x.from === 0 && x.name === s.name) && !MON.some((m) => m.who === s.name && m.from === l.from))
  const pick = (l) =>
    a.subs[l.id]
      ? `<span class="text-sm text-green-800">✓ ${a.subs[l.id]}</span><button type="button" ${on(() => {
          delete a.subs[l.id]
          render()
        })} class="text-xs text-gray-500 min-h-11">Fjern</button>`
      : `<div class="w-52"><select data-sub="${l.id}" aria-label="Vælg vikar" class="${inp}"><option value="">Vælg vikar</option>${free(l).map((s) => `<option value="${s.name}">${s.name}${s.role === 'v' ? ' (vikar)' : ''}</option>`).join('')}</select></div>`
  const lessons = ls.map((l) => `<li class="bg-white border rounded-xl px-4 py-3 flex flex-wrap items-center gap-3 ${a.subs[l.id] ? 'border-gray-200' : 'border-amber-300'} ${S.hot === l.id ? 'ring-2 ring-brand-500' : ''}"><div class="flex-1 min-w-48"><p class="text-sm font-medium">${l.from}–${l.to} · ${l.cls} · ${l.sub}</p><p class="text-xs text-gray-500">Som lærer</p></div>${pick(l)}</li>`).join('')
  const del = () => {
    S.abs = S.abs.filter((x) => x !== a)
    go('cover')
  }
  return wrapPage(`<div><button type="button" ${on(() => go('cover'))} class="text-sm text-gray-500 hover:text-gray-800">← Vikardækning</button>${h1(a.name)}<p class="text-sm text-gray-600">${range(a)}</p></div>${noteBox()}${ls.length ? `<section><h2 class="text-sm font-semibold mb-2">${cap(dayLabel(0))}</h2><ul class="space-y-2">${lessons}</ul></section>` : '<p class="text-sm text-gray-500">Lektionerne er ikke med i prototypen.</p>'}<div class="pt-4 border-t border-gray-200"><button type="button" ${on(del)} class="text-sm text-red-600 min-h-11">Slet fravær</button></div>`)
}
function skema() {
  const ls = MON.filter((l) => l.cls === S.arg)
  const rows = ls.map((l) => `<li class="border rounded-xl px-4 py-3 flex items-center gap-4 ${isNow(l) ? 'border-brand-400 bg-brand-100' : 'bg-white border-gray-200'}"><span class="text-sm tabular-nums text-gray-600 w-24 shrink-0">${l.from}–${l.to}</span><span class="text-sm flex-1"><b class="font-bold">${l.sub}</b> · ${l.who} · ${l.room}</span>${isNow(l) ? '<span class="text-sm font-bold text-brand-700">Nu</span>' : ''}</li>`).join('')
  return wrapPage(`${h1(S.arg, cap(dayLabel(0)))}<ul class="space-y-2">${rows || '<li class="text-sm text-gray-500">Skemaet er ikke med i prototypen.</li>'}</ul>`)
}
const medarbejdere = () => wrapPage(`<div class="flex flex-wrap items-center justify-between gap-3">${h1('Medarbejdere', 'Lærere, pædagoger og vikarer')}<span class="${prim}">Opret medarbejder</span></div><ul class="${card} divide-y divide-gray-100">${STAFF.map((s) => `<li class="px-4 py-3 text-sm flex justify-between gap-3 ${S.arg === s.name ? 'bg-brand-100 font-bold' : ''}"><span>${s.name}</span><span class="text-gray-500 font-normal">${ROLE[s.role]}</span></li>`).join('')}</ul>`)
function beskeder() {
  const open = () => {
    S.modal = { aud: 'Alt personale', n: 25, body: '', step: 'compose' }
    render()
  }
  const old = [['Jonas Vinther', 'Bytte af gårdvagt på tirsdag'], ['Mette Skov', 'Tur til biblioteket'], ['Sofie Krogh', 'Juleklip i SFO’en']]
  return wrapPage(`<div class="flex flex-wrap items-center justify-between gap-3">${h1('Beskeder')}<button type="button" ${on(open)} class="${sec}">Gruppebesked</button></div>${S.sentMsg ? `<p class="rounded-lg bg-green-100 text-green-900 px-4 py-3 text-sm">Gruppebesked sendt til ${esc(S.sentMsg)}.</p>` : ''}<ul class="${card} divide-y divide-gray-100">${old.map(([a, b]) => `<li class="px-4 py-3"><p class="text-sm font-bold">${a}</p><p class="text-sm text-gray-600">${b}</p></li>`).join('')}</ul>`)
}
function konto() {
  const del = () => {
    S.sent = 0
    S.consent = 'never'
    render()
  }
  return wrapPage(`${h1('Min konto', 'Hanne Thomsen')}<section class="${card} p-5"><h2 class="text-base font-bold">Spørgsmål, vi ikke kunne svare på</h2><label class="mt-2 flex gap-3 items-start text-sm text-gray-800 min-h-11"><input type="checkbox" id="optin" ${S.consent === 'always' ? 'checked' : ''} class="mt-0.5 size-5 shrink-0 accent-brand-600"><span>Send dem til os, så vi kan lære at svare. Navne, vi kender, bliver skiftet ud, og teksten slettes efter 90 dage.</span></label><p class="mt-2 text-sm text-gray-600">${S.sent ? `Du har sendt ${S.sent} spørgsmål.` : 'Du har ikke sendt nogen spørgsmål.'}</p>${S.sent ? `<button type="button" ${on(del)} class="${sec} mt-2">Slå fra, og slet det, jeg har sendt</button>` : ''}</section><section class="${card} p-5"><h2 class="text-base font-bold">Udfør uden at spørge</h2><label class="mt-2 flex gap-3 items-start text-sm text-gray-800 min-h-11"><input type="checkbox" id="auto" ${S.auto === 'yes' ? 'checked' : ''} class="mt-0.5 size-5 shrink-0 accent-brand-600"><span>Når du skriver “meld Frank syg”, bliver det gjort med det samme. Er vi i tvivl, spørger vi. Du kan fortryde, og en besked venter et minut, før den bliver sendt.</span></label><h3 class="mt-4 text-sm font-bold">Udført af assistenten</h3>${S.log.length ? `<ul class="divide-y divide-gray-100">${S.log.map((e) => `<li class="py-3 flex flex-wrap items-center gap-x-4 gap-y-2"><span class="flex-1 min-w-52 text-sm"><span class="block text-gray-900">${esc(e.text)}</span><span class="block text-gray-600">I dag kl. 10.20 · ${status(e)}</span></span>${undoBtn(e, sec)}</li>`).join('')}</ul>` : '<p class="mt-1 text-sm text-gray-600">Ingenting endnu.</p>'}</section>`)
}
const other = () => wrapPage(`${h1(page(S.page).label)}<div class="${card} p-6 text-sm text-gray-600">${S.arg ? `<p class="text-base text-gray-900 mb-1">${esc(S.arg)}</p>` : ''}Siden er ikke med i prototypen.${S.place === 'C' ? ' Læg mærke til, at boksen kun er på Oversigt.' : ' Boksen virker også herfra.'}</div>`)
const VIEW = { dashboard, cover, detail, skema, medarbejdere, beskeder, konto }

function modal() {
  const m = S.modal
  if (!m) return ''
  const shut = () => {
    S.modal = S.note = null
    render()
  }
  const back = () => {
    m.step = 'compose'
    render()
  }
  const conf = m.step === 'confirm'
  const auds = [['Alle forældre', 412], ['Forældre i 1.a', 41], ['Forældre i 3.b', 38], ['SFO-forældre', 96], ['Alt personale', 25], ['SFO-personale', 4]]
  if (!auds.some(([a]) => a === m.aud)) auds.push([m.aud, m.n])
  const body = conf
    ? `<div class="bg-gray-50 rounded-lg p-4 space-y-2 text-sm"><p><b>Modtagere:</b> ${m.aud}</p><p><b>Antal:</b> ${m.n}</p><p><b>Emne:</b> ${esc(m.subj)}</p><p><b>Besked:</b> ${esc(m.body)}</p></div>`
    : `${noteBox()}<div><label for="m-aud" class="${lab}">Modtagere</label><select id="m-aud" class="${inp}">${auds.map(([a, n]) => `<option value="${a}|${n}" ${a === m.aud ? 'selected' : ''}>${a} (${n})</option>`).join('')}</select></div><div><label for="m-subj" class="${lab}">Emne</label><input id="m-subj" required value="${esc(m.subj ?? '')}" class="${inp}"></div><div><label for="m-body" class="${lab}">Besked</label><textarea id="m-body" required rows="4" class="w-full px-3 py-2 border border-gray-300 rounded-lg text-sm resize-none">${esc(m.body)}</textarea></div>`
  return `<div class="absolute inset-0 z-50 flex items-center justify-center p-4 bg-black/40"><form id="msgform" role="dialog" aria-modal="true" aria-label="Gruppebesked" class="bg-white rounded-xl p-5 shadow-xl w-full max-w-lg max-h-full overflow-y-auto space-y-4"><div class="flex justify-between items-center"><h2 class="text-base font-semibold">Gruppebesked</h2><button type="button" aria-label="Luk" ${on(shut)} class="size-11 -m-2 flex items-center justify-center text-gray-500">${svg(I.x)}</button></div>${body}<div class="flex justify-end gap-3">${conf ? `<button type="button" ${on(back)} class="${sec}">Tilbage</button>` : ''}<button class="${prim}">${conf ? `Send til ${m.n}` : 'Fortsæt'}</button></div></form></div>`
}

/* ---------- shells ---------- */
const HINT = 'Hvad vil du? Fx: meld Frank syg'
const bell = (c) => `<span class="size-11 flex items-center justify-center ${c}">${svg(I.bell, 20)}</span>`
const view = () => (VIEW[S.page] ?? other)()
function navBtn(p, dark) {
  const act = p.id === S.page || (S.page === 'detail' && p.id === 'cover') || (S.page === 'skema' && p.id === 'klasser')
  const look = dark ? `px-3 py-2 rounded-md text-sm font-medium ${act ? 'bg-brand-600 text-white' : 'text-brand-200 hover:bg-brand-800 hover:text-white'}` : 'min-h-11 px-3 rounded-lg text-[15px] text-gray-800 hover:bg-gray-50'
  return `<button type="button" ${on(() => go(p.id))} class="flex items-center gap-3 w-full ${look}"><span class="${dark ? '' : 'text-gray-500'}">${svg(I[p.icon])}</span>${p.label}</button>`
}
function menu(dark, filter = '') {
  let g = ''
  return PAGES.filter((p) => p.label.toLowerCase().includes(filter.toLowerCase()))
    .map((p) => {
      let h = ''
      if (p.group !== g) {
        if (p.group === 'foot') h = `<div class="my-2 border-t ${dark ? 'border-brand-700' : 'border-gray-100'}"></div>`
        else if (p.group) h = `<p class="${dark ? 'mt-2 px-3 py-1.5 text-sm font-bold text-white' : 'px-3 pt-3 pb-1 text-xs font-semibold text-gray-500'}">${p.group}</p>`
      }
      g = p.group
      return h + navBtn(p, dark)
    })
    .join('')
}
function laptop() {
  const boxA = S.place === 'A' ? `<div id="boxwrap" class="relative z-50 px-3 pt-3 pb-3 border-b border-brand-700"><p class="mb-1.5 text-sm font-bold">Hvad vil du?</p>${field('Fx: meld Frank syg')}${pop('left-3 top-full -mt-1.5 w-[30rem] max-h-[35rem]')}</div>` : ''
  const boxB = S.place === 'B' ? `<div class="shrink-0 h-16 px-8 flex items-center bg-white border-b border-gray-200"><div id="boxwrap" class="relative w-full max-w-2xl">${field(HINT)}${pop('inset-x-0 top-full mt-1.5 max-h-[37rem]')}</div></div>` : ''
  return `<div class="flex h-full"><aside class="w-60 shrink-0 h-full flex flex-col bg-brand-900 text-white"><div class="flex items-center gap-2.5 pl-5 pr-2 py-3 border-b border-brand-700">${logo(28, 1)}<span class="min-w-0 flex-1"><span class="block font-display text-sm font-semibold">${SCHOOL}</span><span class="block text-xs text-brand-300">Skoleoverblikket</span></span>${bell('text-brand-200')}</div>${boxA}<nav class="flex-1 px-3 py-3 overflow-y-auto [scrollbar-width:thin] [scrollbar-color:var(--color-brand-700)_transparent]" aria-label="Hovedmenu">${menu(1)}</nav></aside><div class="flex-1 flex flex-col min-w-0">${boxB}<main id="main" tabindex="-1" class="flex-1 overflow-y-auto focus:outline-hidden">${view()}</main></div></div>${modal()}`
}
function phone() {
  const toggle = () => {
    Object.assign(S, { more: !S.more, open: false, q: '', res: null })
    render()
  }
  const shut = () => {
    S.more = S.open = false
    render()
  }
  const tab = (act, icon, label, f) => `<button type="button" ${on(f)} class="flex flex-col items-center justify-center gap-1 text-[11px] ${act ? 'text-brand-700 font-bold' : 'text-gray-500'}">${svg(I[icon], 22)}${label}</button>`
  const tabs = [['dashboard', 'Oversigt'], ['cover', 'Vikar'], ['kalender', 'Kalender'], ['beskeder', 'Beskeder']].map(([id, l]) => tab(S.page === id && !S.more, page(id).icon, l, () => go(id))).join('') + tab(S.more, 'dots', 'Mere', toggle)
  const foot = S.place === 'A' ? `<div id="boxwrap" class="shrink-0 border-t border-gray-100 px-3 py-2.5">${field(HINT)}</div>` : S.place === 'C' ? `<div class="shrink-0 border-t border-gray-100 px-3 py-2.5"><input id="mq" aria-label="Søg" placeholder="Søg efter en side" class="${inp} text-base"></div>` : ''
  const sheet = S.more ? `<button type="button" aria-label="Luk Mere" ${on(shut)} class="absolute inset-x-0 top-0 bottom-16 z-40 bg-black/30"></button><div role="dialog" aria-label="Mere" class="absolute inset-x-0 bottom-16 z-40 flex flex-col max-h-[85%] bg-white rounded-t-2xl shadow-xl"><div class="flex-1 min-h-0 overflow-y-auto px-3 pt-3 pb-2">${S.place === 'A' ? '<div id="panel" data-sheet></div>' : ''}<div id="menu">${menu(0)}</div></div>${foot}</div>` : ''
  const boxB = S.place === 'B' ? `<div id="boxwrap" class="relative z-30 shrink-0 px-3 py-2 bg-white border-b border-gray-200">${field(HINT)}${pop('inset-x-2 top-full mt-1 max-h-[33rem]')}</div>` : ''
  return `<div class="flex flex-col h-full"><header class="shrink-0 flex items-center gap-2.5 pl-4 pr-2 bg-white border-b border-gray-200">${logo(24)}<span class="flex-1 font-display text-lg font-semibold text-brand-800">${SCHOOL}</span>${bell('text-gray-600')}</header>${boxB}<main id="main" tabindex="-1" class="flex-1 min-h-0 overflow-y-auto focus:outline-hidden">${view()}</main><nav class="shrink-0 grid grid-cols-5 h-16 bg-white border-t border-gray-200" aria-label="Hovedmenu">${tabs}</nav></div>${sheet}${modal()}`
}

/* ---------- drawing ---------- */
const frame = $('#frame')
function paint() {
  const p = $('#panel')
  const full = S.busy || S.res || S.q.trim()
  if (p) {
    const sheet = 'sheet' in p.dataset
    p.hidden = sheet ? !full : !(S.open || 'inline' in p.dataset)
    if (!p.hidden) p.innerHTML = panel()
    if (sheet) $('#menu').hidden = !!full
    p.scrollTop = 0
  }
  if ($('#clear')) $('#clear').hidden = !S.q
  // The menu is too narrow for a sentence, so the field grows while it is in use.
  if (S.place === 'A' && S.dev === 'laptop') $('#field').classList.toggle('w-[30rem]', S.open)
}
function fit() {
  frame.style.zoom = S.dev === 'laptop' ? Math.min(1, $('#say').clientWidth / 1240) : 1
}
function controls() {
  $('#ctl').innerHTML = `${Object.entries(CTL).map(([k, [l, o]]) => `<fieldset><legend>${l}</legend><div class="seg">${Object.entries(o).map(([v, t]) => `<button type="button" data-set="${k}:${v}" aria-pressed="${S[k] === v}">${t}</button>`).join('')}</div></fieldset>`).join('')}<button type="button" id="reset">Start over</button>`
}
function render() {
  const hadModal = !!$('#msgform')
  K.clear()
  frame.className = S.dev
  frame.innerHTML = S.dev === 'phone' ? phone() : laptop()
  paint()
  fit()
  // The dialog is rebuilt on every render, so focus moves into it each time and back to the page when it closes.
  const f = $('#msgform')
  if (f) $('select, button:not([type])', f)?.focus()
  else if (hadModal) $('#main')?.focus({ preventScroll: true })
}
const SAY = [
  ['Opens a form', ['meld Frank syg', 'meld mette syg til onsdag', 'find vikar til 1.a', "skriv til alle i SFO'en: vi mødes kl. 16", 'skriv til forældrene i 3.b: husk madpakke']],
  ['Answers about the school', ['hvem har 1.a nu?', 'er musiklokalet ledigt?', 'hvem er syg i dag?', 'mangler vi vikar i dag?']],
  ['Shows how', ['hvordan tilføjer jeg en ny lærer?', 'hvad gør vi, når skoleåret slutter?', 'kan jeg lægge et logo ind?', 'how do I report a bug']],
  ["Can't help, or must be careful", ['book en bus til 3.b på fredag', 'hvornår havde Frank sidst ferie?', 'Karen er ikke syg alligevel', 'meld Karl syg']],
]
$('#say').innerHTML = SAY.map(([h, l]) => `<div><h3>${h}</h3><div>${l.map((s) => `<button type="button" data-say="${esc(s)}">${esc(s)}</button>`).join('')}</div></div>`).join('')

function type(s) {
  Object.assign(S, { q: '', res: null, busy: false, open: true, modal: null, form: null, note: null, more: S.dev === 'phone' && S.place === 'A' })
  if (S.place === 'C') S.page = 'dashboard'
  render()
  frame.scrollIntoView({ block: 'nearest' })
  const set = (n) => {
    S.q = s.slice(0, n)
    $('#q').value = S.q
    paint()
  }
  if (matchMedia('(prefers-reduced-motion:reduce)').matches) {
    set(s.length)
    return ask()
  }
  let n = 0
  typing = setInterval(() => {
    set(++n)
    if (n < s.length) return
    clearInterval(typing)
    timer = setTimeout(ask, 500)
  }, 28)
}
const stop = () => {
  clearInterval(typing)
  clearTimeout(timer)
}

document.addEventListener('click', (e) => {
  const b = e.target.closest('[data-k],[data-set],[data-say],#reset')
  if (b) {
    stop()
    if (b.dataset.k) return K.get(b.dataset.k)?.()
    if (b.dataset.say) return type(b.dataset.say)
    if (b.dataset.set) {
      const [k, v] = b.dataset.set.split(':')
      S[k] = v
      Object.assign(S, { open: false, res: null, busy: false, q: '', more: false, ask: 'shut' })
      if (k === 'perm') Object.assign(S, { consent: null, kept: [], sent: 0 })
    } else fresh()
    controls()
    $(b.id ? '#reset' : `[data-set="${b.dataset.set}"]`).focus()
    return render()
  }
  if (S.open && frame.contains(e.target) && !e.target.closest('#boxwrap,#panel')) {
    S.open = false
    paint()
  }
})
document.addEventListener('focusin', (e) => {
  if (e.target.id === 'q' && !S.open) {
    S.open = true
    paint()
  }
})
document.addEventListener('input', (e) => {
  if (e.target.id === 'q') {
    stop()
    Object.assign(S, { q: e.target.value, res: null, busy: false, open: true })
    paint()
  }
  if (e.target.id === 'mq') $('#menu').innerHTML = menu(0, e.target.value)
})
document.addEventListener('change', (e) => {
  const t = e.target
  if (t.dataset.sub && t.value) {
    S.abs.find((a) => a.id === S.arg).subs[t.dataset.sub] = t.value
    S.note = S.hot = null
    render()
  }
  if (t.id === 'optin') {
    S.consent = t.checked ? 'always' : 'never'
    if (!t.checked) S.sent = 0
    render()
  }
  if (t.id === 'auto') {
    S.auto = t.checked ? 'yes' : 'no'
    controls()
    render()
  }
  if (t.id === 'f-from' && +$('#f-to').value < +t.value) $('#f-to').value = t.value
  if (t.id === 'm-aud') {
    const [a, n] = t.value.split('|')
    Object.assign(S.modal, { aud: a, n: +n })
  }
})
document.addEventListener('submit', (e) => {
  e.preventDefault()
  if (e.target.id === 'absform') {
    const from = +$('#f-from').value
    S.abs.unshift({ id: Date.now(), name: $('#f-who').value, from, to: Math.max(from, +$('#f-to').value), subs: {} })
    return go('cover')
  }
  const m = S.modal
  if (m.step === 'compose') {
    Object.assign(m, { subj: $('#m-subj').value, body: $('#m-body').value, step: 'confirm' })
    S.note = null
    return render()
  }
  S.sentMsg = `${m.aud} (${m.n})`
  go('beskeder')
})
document.addEventListener('keydown', (e) => {
  const inBox = e.target.id === 'q'
  const p = $('#panel')
  if (inBox && e.key === 'Enter') {
    e.preventDefault()
    if (S.res || S.busy) return
    stop()
    const h = hits(S.q)
    if (S.q.trim() && !isSentence(S.q) && h.length) h[0].run()
    else ask()
  }
  const f = $('#msgform')
  if (f && e.key === 'Tab') {
    const fs = [...f.querySelectorAll('button, select, input, textarea')]
    const i = fs.indexOf(e.target)
    if (i < 0 || (e.shiftKey ? i === 0 : i === fs.length - 1)) {
      e.preventDefault()
      fs.at(e.shiftKey ? -1 : 0).focus()
    }
  }
  if (e.key === 'Escape') {
    if (S.modal) {
      S.modal = S.note = null
      render()
    } else if (S.open) {
      S.open = false
      paint()
    }
  }
  if (p && !p.hidden && /^Arrow(Down|Up)$/.test(e.key) && (inBox || p.contains(e.target))) {
    e.preventDefault()
    const bs = [...p.querySelectorAll('button')]
    const i = bs.indexOf(e.target) + (e.key === 'ArrowDown' ? 1 : -1)
    if (i < 0) $('#q').focus()
    else bs[Math.min(i, bs.length - 1)]?.focus()
  }
})
const ro = new ResizeObserver(fit)
ro.observe($('#say'))
controls()
render()
