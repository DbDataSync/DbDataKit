import type { StagedVersionData } from './StagedVersion'

/** What the card says about the state of the version: staged versions wait for every runner of the group to have them ready. */
export function stagedText(data: Pick<StagedVersionData, 'package' | 'channel' | 'mode' | 'version' | 'changed' | 'promotedFrom'>): string {
  if (data.promotedFrom) return `Version ${data.version} of ${data.package} is served on ${data.channel} (promoted from ${data.promotedFrom}).`
  const base = data.mode === 'stage'
    ? `Version ${data.version} of ${data.package} is staged on ${data.channel}: the runners prepare it and it activates once every runner of the group has it ready (the Runner screens show it).`
    : `Version ${data.version} of ${data.package} is served on ${data.channel}.`
  return data.changed ? base : `${base} It is the same content as before; nothing changed.`
}
