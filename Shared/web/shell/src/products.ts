// The suite's servers by the product name each reports (its program's name: `GET /version`, a joined server's record). Every screen and test names
// a product through these, so a renamed program changes here only.

export const PRODUCT = {
  console: 'dbdatakit-console',
  gateway: 'dbdatakit-gateway',
  runner: 'dbdatakit-runner',
  workspace: 'dbdatakit-workspace',
  proxyX64: 'dbdatakit-proxy-x64',
  proxyX32: 'dbdatakit-proxy-x32',
} as const

export type Product = (typeof PRODUCT)[keyof typeof PRODUCT]

/** The servers a console manages that have screens of their own in it: the Gateway, the Runner and the Workspace. */
export const MANAGED_PRODUCTS = [PRODUCT.gateway, PRODUCT.runner, PRODUCT.workspace] as const

export type ManagedProduct = (typeof MANAGED_PRODUCTS)[number]

/** The word a screen uses for a managed server's product. */
export const PRODUCT_WORD: Record<ManagedProduct, string> = { [PRODUCT.gateway]: 'Gateway', [PRODUCT.runner]: 'Runner', [PRODUCT.workspace]: 'Workspace' }

/** Whether a product is one a console manages with screens of its own. */
export const isManagedProduct = (product: string | null | undefined): product is ManagedProduct => (MANAGED_PRODUCTS as readonly string[]).includes(product ?? '')
