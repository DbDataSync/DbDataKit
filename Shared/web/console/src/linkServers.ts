import { PRODUCT } from '@dbdatakit/shell'
/**
 * Which servers the console can link to a gateway, and what linking them means. The console links a new Gateway group with a Runner group itself; an
 * administrator moves or removes a link here. The link writes each group's address into the other's settings and a trust policy rule for each
 * direction: the Runner group tells the Gateway group of changed data and reads its lineage, and the Gateway group asks the Runner group to run a task.
 */
export const linkableProducts = [PRODUCT.runner] as const

export type LinkableProduct = (typeof linkableProducts)[number]

export interface LinkCandidate { id: string; name: string; product: string | null }

/** The servers that can be the first end of a link, in the order they are listed. */
export function linkableServers<T extends LinkCandidate>(instances: readonly T[]): T[] {
  return instances.filter((i) => (linkableProducts as readonly string[]).includes(i.product ?? ''))
}

export function isLinkable(product: string | null | undefined): product is LinkableProduct {
  return (linkableProducts as readonly string[]).includes(product ?? '')
}

/** One sentence of what the link lets the server do on the gateway. */
export function linkPurpose(): string {
  return "Lets the Runner group tell the gateway group when a task wrote a dataset, so the gateway empties the cached answers that read it, and lets the gateway group ask the Runner group to run a task. The console links a new gateway group with a Runner group itself; a gateway group is linked with one Runner group, so linking it here moves it. The console adds each group's address to the other's settings and a rule for each direction to the trust policy."
}

/** What the screen says after a link. */
export function linkDone(from: string, to: string, rules: readonly string[], replaced: string | null): string {
  const moved = replaced ? ` ${to} was linked with Runner group ${replaced}; that link is removed.` : ''
  return `${from} and ${to} are linked${rules.length > 0 ? `; the trust policy has the rules ${rules.join(' and ')}` : '; the trust policy already let them'}.${moved}`
}

/** What the screen says after an unlink. */
export function unlinkDone(from: string, to: string, rules: readonly string[]): string {
  return `${from} and ${to} are no longer linked${rules.length > 0 ? `; the trust policy no longer has ${rules.join(' and ')}` : ''}.`
}
