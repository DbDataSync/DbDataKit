import { expect, test, type Route } from '@playwright/test'
import { PRODUCT } from '../../../../Shared/web/shell/src/products'
import { signInNewAdmin } from './people'

// The Servers page shows a Gateway group as one server with its instances: each instance's address, whether it answers, and which one the console calls
// the group at now; an instance that no longer runs at its address is forgotten on its own. The console's list is mocked in the page (the console side,
// the addresses and the calls that move to an instance that answers, is the servers suite's GroupJoinByTokenTests), so the story takes no port.
const json = (route: Route, body: unknown, status = 200) => route.fulfill({ status, contentType: 'application/json', body: JSON.stringify(body) })

test('a gateway group of two instances is one server listing both, and an instance is forgotten on its own', async ({ page, context, baseURL }) => {
  await signInNewAdmin(page, context, baseURL!, 'Group Tester', `servers-group-${Date.now()}@example.com`)
  const instances = [
    { url: 'https://gw-a.example.com:7822', reachable: false, problem: 'did not answer', called: false },
    { url: 'https://gw-b.example.com:7822', reachable: true, problem: null, called: true },
  ]
  const forgotten: string[] = []
  await page.route('**/api/instances', (route) => route.request().method() === 'GET'
    ? json(route, [{
        id: 'gw-sales', name: 'sales', url: 'https://gw-a.example.com:7822/', product: PRODUCT.gateway, version: '1', apiVersion: 1, reachable: true, ready: true, problem: null,
        joinedAt: null, instances,
      }])
    : route.fallback())
  await page.route('**/api/instances/gw-sales/instances?*', (route) => {
    forgotten.push(new URL(route.request().url()).searchParams.get('url') ?? '')
    instances.splice(1, 1)
    return route.fulfill({ status: 204 })
  })

  await page.goto('/instances')
  await expect(page.getByTestId('instances-page')).toBeVisible()
  // one row for the group: the console reached it, through the instance that answers
  await expect(page.getByTestId('instances-table').getByTestId(/^instance-row-/)).toHaveCount(1)
  const row = page.getByTestId('instance-row-sales')
  await expect(row.getByTestId('instance-status')).toHaveText('Ready')
  const listed = row.getByTestId('instance-group-instance')
  await expect(listed).toHaveCount(2)
  await expect(listed.nth(0)).toContainText('https://gw-a.example.com:7822')
  await expect(listed.nth(0)).toHaveAttribute('data-reachable', 'false')
  await expect(listed.nth(0)).toContainText('does not answer: did not answer')
  await expect(listed.nth(1)).toContainText('https://gw-b.example.com:7822')
  await expect(listed.nth(1)).toHaveAttribute('data-called', 'true')
  await expect(listed.nth(1)).toContainText('the console calls the group here')
  // the first instance's address is the group's own: only a further instance is forgotten on its own
  await expect(listed.nth(0).getByTestId('instance-group-forget-button')).toHaveCount(0)

  await listed.nth(1).getByTestId('instance-group-forget-button').click()
  await expect.poll(() => forgotten).toEqual(['https://gw-b.example.com:7822'])
  // one instance left: the row shows the group's address alone
  await expect(row.getByTestId('instance-group-instances')).toHaveCount(0)
  await expect(row).toContainText('https://gw-a.example.com:7822/')
})
