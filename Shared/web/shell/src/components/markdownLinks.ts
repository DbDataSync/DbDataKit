/**
 * What a link in rendered Markdown is allowed to be — one policy, shared by every renderer, so there is exactly one
 * place that decides which destinations a stored document can point a reader at.
 *
 * An **allowlist**, not a blocklist: the only things that ever become an `href` are a URL with a scheme this file
 * names, an in-document `#anchor`, or a relative link to a page that ships with the app. Everything else — every other
 * scheme, `//host` (which a browser resolves against the page's own scheme), a link with whitespace or control
 * characters in front of it, a relative path that is not one of our pages — becomes text. A form nobody thought of
 * therefore fails safe: it is not in the list.
 */
export function isSafeExternalUrl(href: string): boolean {
  return /^(https?:|mailto:)/i.test(href)
}

/** Images are fetched the instant they render, so only a network address qualifies — `mailto:` is a link, not a picture. */
export function isSafeImageUrl(src: string): boolean {
  return /^https?:/i.test(src)
}

/** A picture in the shipped docs is written `../screenshots/<folder>/<file>.png` — a path that works on GitHub — and the build
 *  puts the same files at `/screenshots/<folder>/<file>`, so the docs are read without rewriting a word of them. Raster
 *  formats only, one folder deep, and no path separators in the name: nothing here can point outside that folder. */
const DOC_IMAGE = /^\.\.\/screenshots\/([a-z0-9-]+)\/([A-Za-z0-9._-]+\.(?:png|jpe?g|gif|webp))$/i

/** Where the app serves a docs page's own picture, or null for anything that is not one. `assetBase` is where the module's assets are (`/docs/<module>/assets`), so each module's pictures are its own. */
export function resolveDocImage(src: string, assetBase = ''): string | null {
  const match = DOC_IMAGE.exec(src)
  return match ? `${assetBase.replace(/\/+$/, '')}/screenshots/${match[1]}/${match[2]}` : null
}

export type LinkTarget =
  /** An address outside the app: opens in a new tab. */
  | { kind: 'external'; href: string }
  /** A page of the embedded docs, as an app route (`/docs/install#section`). */
  | { kind: 'doc'; to: string }
  /** A heading in the page being read. */
  | { kind: 'anchor'; href: string }
  /** A relative link that goes nowhere we can take a reader — shown as its label. */
  | { kind: 'unavailable' }
  /** A scheme that is not on the allowlist — shown as the source text it was written as. */
  | { kind: 'blocked' }

/** Every page opens with a nav line whose first link is `[DbDataSync](../README.md)` — the repository's front page.
 *  In the app the same place is the docs index. */
const README_LINK = /^readme\.md$/i

/** A relative link to a Markdown file: path segments of plain characters (no scheme, no `//`, no spaces), `.md`, and an optional `#section`. */
const DOC_LINK = /^((?:[A-Za-z0-9_.-]+\/)*[A-Za-z0-9_-]+\.md)(#[A-Za-z0-9_-]*)?$/i

/**
 * Where a relative link written in the page `fromPage` points, as a path below the docs folder (`reference/diagnostics.md`), or `../x` when it leaves the folder by one level, or null when it leaves
 * it by more. A page in a subfolder (`reference/diagnostics`) writes `../concepts.md` for a page at the top, as it would on disk.
 */
function resolveRelative(file: string, fromPage: string): string | null {
  const parts = fromPage.split('/').slice(0, -1)
  let above = 0
  for (const segment of file.split('/')) {
    if (segment === '.' || segment === '') continue
    if (segment === '..') {
      if (parts.length > 0) parts.pop()
      else above++
    } else parts.push(segment)
  }
  if (above > 1) return null
  return (above === 1 ? '../' : '') + parts.join('/')
}

/**
 * @param docSlugs the pages that ship. Present only for a renderer that is showing the docs: a note, which is not one
 * of the app's own pages, gets no relative resolution at all, so `[install](install.md)` in a note is not a link.
 * @param docBase the route the docs being read are shown at (`/docs` for a module's own, `/docs/<module>` when the console lists every module's): a link to a page is `<docBase>/<slug>`.
 * @param docPage the slug of the page being read, so a link in a page of a subfolder resolves from that folder: `reference/diagnostics` writes `../concepts.md` for `concepts`.
 */
export function resolveLink(href: string | undefined, docSlugs?: readonly string[], docBase = '/docs', docPage = ''): LinkTarget {
  if (!href) return { kind: 'unavailable' }
  if (isSafeExternalUrl(href)) return { kind: 'external', href }
  // Any other scheme, or a protocol-relative URL, is a destination the reader did not agree to be sent to.
  if (/^[a-z][a-z0-9+.-]*:/i.test(href) || href.startsWith('//')) return { kind: 'blocked' }

  if (docSlugs) {
    if (/^#[A-Za-z0-9_-]+$/.test(href)) return { kind: 'anchor', href }
    const match = DOC_LINK.exec(href)
    const resolved = match ? resolveRelative(match[1], docPage) : null
    if (resolved !== null) {
      if (resolved.startsWith('../')) return README_LINK.test(resolved.slice(3)) ? { kind: 'doc', to: docBase } : { kind: 'unavailable' }
      const slug = resolved.slice(0, -3).toLowerCase()
      if (docSlugs.includes(slug)) return { kind: 'doc', to: `${docBase}/${slug}${match![2] ?? ''}` }
    }
  }

  return { kind: 'unavailable' }
}
