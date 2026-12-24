import { test } from '@playwright/test'
import { signInNewAdmin } from './people'
import { gatewayOutboundStory } from './gateway-outbound'

// The Gateway's outbound list and its data sources, with the Gateway's relay mocked in the page, so the story needs the signed-in console only and takes no port (the Gateway side is
// DbDataGateway.Tests' ManagementTests). It signs in a new administrator, so the file sorts after `first-run`.
test('the Gateway\'s outbound list is edited on its Settings screen, a list that cuts off a data source is confirmed first, and a host off the list is added from the data source screen', async ({ page, context, baseURL }) => {
  await signInNewAdmin(page, context, baseURL!, 'Gateway Outbound Tester', `gateway-outbound-${Date.now()}@example.com`)
  await gatewayOutboundStory(page)
})
