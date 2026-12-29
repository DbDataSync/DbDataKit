// The kinds of project a Workspace knows, as its API says them (`ProjectKindNames` in DbDataKit.State spells the same words). Every screen that
// asks what kind a project is uses these.

export const PROJECT_KIND = { app: 'app', build: 'build', store: 'store', sync: 'sync', integration: 'integration', agent: 'agent' } as const

export type ProjectKind = (typeof PROJECT_KIND)[keyof typeof PROJECT_KIND]
