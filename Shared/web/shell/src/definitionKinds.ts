// The definition kinds the registry holds, as the services' APIs say them (`DefinitionKindNames` in DbDataKit.State spells the same words).
// Every screen that names a kind uses these.

export const DEFINITION_KIND = {
  /** A Runner's package. */
  integration: 'integration',
  agent: 'agent',
  skill: 'skill',
  agentPolicy: 'agent-policy',
  semanticModel: 'semantic-model',
  dataSource: 'data-source',
  entityModel: 'entity-model',
  /** A dashboard or a report: a page, whose own `kind` says which. */
  page: 'page',
  reportCatalog: 'report-catalog',
  app: 'app',
  appInstance: 'app-instance',
  appNavigation: 'app-nav',
  appApproval: 'app-approval',
  knowledgeProject: 'knowledge-project',
  buildMetadata: 'build-metadata',
  embeddingModel: 'embedding-model',
  /** An action: trusted code, approved version by version. */
  action: 'action',
} as const

export type DefinitionKind = (typeof DEFINITION_KIND)[keyof typeof DEFINITION_KIND]
