import { describe, expect, it } from 'vitest'
import { PRODUCT } from '@dbdatakit/shell'
import type { InstanceSummary } from '../api'
import { groupInstances, instanceLine } from './InstancesPage'

const server: InstanceSummary = {
  id: 'gw-sales', name: 'sales', url: 'https://gw-a.example.com:7822/', product: PRODUCT.gateway, version: '1', apiVersion: 1,
  reachable: true, ready: true, problem: null, joinedAt: null,
}

describe('a group and its instances on the Servers page', () => {
  it('lists a server that reported no instances as one instance at its own address', () => {
    expect(groupInstances(server)).toEqual([{ url: 'https://gw-a.example.com:7822/', reachable: true, problem: null, called: true }])
    expect(groupInstances({ ...server, reachable: false, problem: 'refused', instances: [] })).toEqual([{ url: server.url, reachable: false, problem: 'refused', called: true }])
  })

  it('lists each instance of a group the console reported, in its order', () => {
    const instances = [
      { url: 'https://gw-a.example.com:7822', reachable: false, problem: 'did not answer', called: false },
      { url: 'https://gw-b.example.com:7822', reachable: true, problem: null, called: true },
    ]
    expect(groupInstances({ ...server, instances })).toEqual(instances)
  })

  it('says whether an instance answers and whether the console calls the group there', () => {
    expect(instanceLine({ url: 'https://a', reachable: false, problem: 'did not answer', called: false })).toBe('does not answer: did not answer')
    expect(instanceLine({ url: 'https://a', reachable: false, problem: null, called: false })).toBe('does not answer: no answer')
    expect(instanceLine({ url: 'https://b', reachable: true, problem: null, called: true })).toBe('answers; the console calls the group here')
    expect(instanceLine({ url: 'https://c', reachable: true, problem: null, called: false })).toBe('answers')
  })
})
