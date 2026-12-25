// The release channel that is production. The servers name it the same way (`ReleaseChannelNames.Production` in DbDataKit.Dialect.Abstractions); every
// screen that treats production differently (a warning, a disabled choice, the default channel) compares with this constant.

export const PRODUCTION = 'prod'

/** Whether a release channel is production. */
export const isProduction = (channel: string | null | undefined): boolean => channel === PRODUCTION
