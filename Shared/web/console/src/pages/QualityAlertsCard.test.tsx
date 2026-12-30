import { renderToStaticMarkup } from 'react-dom/server'
import { describe, expect, it } from 'vitest'
import { alertsPausedLine } from '../quality'
import { QualityAlertsCard } from './QualityPage'

describe('the alerts section of the Quality page', () => {
  it('says that alerts of failed checks are paused', () => {
    expect(renderToStaticMarkup(<QualityAlertsCard />)).toContain(alertsPausedLine.replace(/'/g, '&#x27;'))
  })
})
