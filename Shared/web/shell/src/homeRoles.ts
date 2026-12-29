// The roles of the identity home that the screens ask for and give, as `OperationRoles` in DbDataKit.Operations spells them.

export const HOME_ROLE = { viewer: 'viewer', admin: 'admin' } as const

export type HomeRole = (typeof HOME_ROLE)[keyof typeof HOME_ROLE]
