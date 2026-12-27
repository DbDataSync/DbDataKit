// A Store model's shape and the helpers around it, for the Workspace's model editor (plan 33 SC21d).
import type { SchemaNode } from '@dbdatakit/shell'

/** The name the form knows the model schema by. */
export const MODEL_SCHEMA = 'store-model.schema.json'

/**
 * The shape of a `model/1` file, for the form (`DbDataKit.DataModel`'s loader is the authority and its diagnostics are what the screen shows as problems: this schema only says which settings exist, so the form can offer them,
 * and which values a setting takes). It keeps no rule the loader does not have, and leaves the sections of `model/2` `cache` and `checks` to the YAML tab; `access` has an editor of its own (`accessEditor`).
 */
export const modelSchema: SchemaNode = {
  $id: MODEL_SCHEMA,
  type: 'object',
  description: 'A DbDataStore model: entities, keys, attributes, references and rules.',
  required: ['schemaVersion', 'name', 'entities'],
  properties: {
    schemaVersion: { description: 'The format version of the file.', enum: [1, 2] },
    name: { description: 'The model name; the same as the file name.', type: 'string' },
    title: { description: 'A name for people.', type: 'string' },
    storage: {
      type: 'object',
      description: 'Where the tables live: a connection of the server (connections/<name>.yaml) and, optionally, how instances are kept apart.',
      properties: {
        connection: { description: 'The name of a connection file of the server.', type: 'string' },
        instances: { description: 'How copies (instances) of the model are kept apart.', enum: ['schema', 'connection', 'column'] },
      },
    },
    approval: {
      type: 'object',
      description: 'Which writes wait for a person to approve them.',
      properties: {
        changes: { description: 'Whose changes wait: none, a steward (an author approves) or the owner (an administrator approves).', enum: ['none', 'steward', 'owner'] },
        agents: { description: 'An agent\'s write waits as a request (the default) or goes through directly.', enum: ['request', 'direct'] },
      },
    },
    access: { type: 'object', description: 'Who sees which rows and columns (model/2).' },
    entities: {
      type: 'object',
      description: 'The entities (tables) of the model, by name.',
      additionalProperties: {
        type: 'object',
        required: ['key', 'attributes'],
        properties: {
          title: { type: 'string' },
          key: { description: 'The attributes that identify a row.', type: 'array', items: { type: 'string' } },
          history: { description: 'What is kept of earlier versions of a row.', enum: ['none', 'audit', 'effective_dated'] },
          role: { description: 'What the entity is for in the semantic layer.', enum: ['table', 'dimension', 'mapping', 'calendar'] },
          attributes: {
            type: 'object',
            description: 'The attributes (columns) of the entity, by name.',
            additionalProperties: {
              type: 'object',
              required: ['type'],
              properties: {
                type: { description: 'A SQL type or the canonical text of the dialect, such as VARCHAR(10) or DECIMAL(10,2).', type: 'string' },
                title: { type: 'string' },
                required: { description: 'A value must be given.', type: 'boolean' },
                unique: { description: 'No two rows hold the same value.', type: 'boolean' },
                default: { description: 'The value used when none is given.' },
                min: { type: 'number' },
                max: { type: 'number' },
                pattern: { description: 'A regular expression the whole value must match.', type: 'string' },
                allowed: { description: 'The only values the attribute may hold.', type: 'array', items: { type: 'string' } },
                references: {
                  type: 'object',
                  description: 'The attribute holds the key of a row of another entity.',
                  required: ['entity'],
                  properties: {
                    model: { description: 'Another model; leave out for an entity of this one.', type: 'string' },
                    entity: { type: 'string' },
                    attribute: { type: 'string' },
                  },
                },
              },
            },
          },
          rules: {
            type: 'array',
            description: 'Rules across rows.',
            items: {
              type: 'object',
              required: ['kind'],
              properties: {
                kind: { enum: ['sum_equals', 'no_overlap', 'no_cycle'] },
                attribute: { type: 'string' },
                group_by: { type: 'array', items: { type: 'string' } },
                value: { type: 'number' },
                tolerance: { type: 'number' },
              },
            },
          },
        },
      },
    },
  },
}

/** Where a model's name must fit: what the Workspace's store kind accepts. The check decides; this only keeps a button off for a name it will refuse. */
export const modelNamePattern = /^[a-z0-9][a-z0-9_-]{0,63}$/
export const isModelName = (name: string) => modelNamePattern.test(name)

/** The text a new model starts from: valid as it stands, with one entity to change. */
export function newModelText(name: string): string {
  return [
    'schemaVersion: 1',
    `name: ${name || 'my_model'}`,
    'title: ',
    'storage: {connection: mdm_sql}',
    'entities:',
    '  item:',
    '    key: [code]',
    '    attributes:',
    '      code: {type: VARCHAR(20), required: true}',
    '      name: {type: VARCHAR(100), required: true}',
    '',
  ].join('\n').replace('title: \n', 'title: New model\n')
}

export function summaryOf(entities: Record<string, { attributes?: Record<string, unknown> }> | undefined): string {
  const names = Object.keys(entities ?? {})
  if (names.length === 0) return 'No entities yet.'
  const attributes = names.reduce((n, e) => n + Object.keys(entities![e]?.attributes ?? {}).length, 0)
  return `${names.length} ${names.length === 1 ? 'entity' : 'entities'}, ${attributes} ${attributes === 1 ? 'attribute' : 'attributes'}`
}
