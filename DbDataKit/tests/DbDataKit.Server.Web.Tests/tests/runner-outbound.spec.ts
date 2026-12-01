import { test } from '@playwright/test'
import { signInNewAdmin } from './people'
import { outboundStory } from './runner-editors'

// The outbound list of a runner edited on its Packages page, with the runner's relay routes mocked in the page, so the story needs the signed-in console only and takes no port (the runner side is
// DbDataRunner.Tests' RunnerOutboundTests). It signs in a new administrator, so the file sorts after `identity-home` and `first-run`.
test('the group\'s outbound list of a runner is edited on its Packages page: a wrong entry is named before it is sent, a list that cuts off a connection is confirmed first, the list is removed, and a refusal by role is shown', async ({ page, context, baseURL }) => {
  await signInNewAdmin(page, context, baseURL!, 'Outbound Tester', `runner-outbound-${Date.now()}@example.com`)
  await outboundStory(page)
})
