import { describe, expect, it } from 'vitest'
import { chosenBackupSet } from './BackupSetCard'

describe('the backup set card', () => {
  it('sends an empty folder as none and the numbers as typed', () => {
    expect(chosenBackupSet('  ', '24', '7')).toEqual({ directory: null, every_hours: 24, keep: 7 })
    expect(chosenBackupSet(' /srv/backups ', '0.5', '3')).toEqual({ directory: '/srv/backups', every_hours: 0.5, keep: 3 })
  })
})
