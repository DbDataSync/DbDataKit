import { PRODUCT } from '@dbdatakit/shell'
/**
 * Which servers the console can link to a gateway, and what linking them means. A Runner group is linked only to tell the gateway's result cache that
 * data it wrote has changed and to read its lineage: the link writes the Gateway's address into the Runner group's settings and a trust policy rule
 * that lets the Runner group call the Gateway group (no row data travels).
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
  return "Lets the Runner group tell the gateway group when a task wrote a dataset, so the gateway empties the cached answers that read it. The console adds the gateway's address to the Runner group's settings and a rule to the trust policy."
}

/** What the screen says after a link. */
export function linkDone(from: string, to: string, rule: string | null): string {
  return `${from} now tells ${to} when it writes data${rule ? `; the trust policy has the rule ${rule}` : '; the trust policy already let it'}.`
}
