// The release channels the suite knows. The servers name them the same way (`ReleaseChannelNames.Production` and `.Dev` in
// DbDataKit.Dialect.Abstractions); every screen that treats production differently (a warning, a disabled choice, the default channel) compares with
// PRODUCTION, and a screen that picks a channel when there is none to choose from picks DEV.

export const PRODUCTION = 'prod'

/** The release channel for trying work before production. */
export const DEV = 'dev'

/** Whether a release channel is production. */
export const isProduction = (channel: string | null | undefined): boolean => channel === PRODUCTION
