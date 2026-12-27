import { test } from '@playwright/test'
import { signInNewAdmin } from './people'
import { trustStory } from './gateway-trust'

// The Gateway's Publishers screen (the publisher keys the suite's policy names per kind, the signature requirement, the test group), with the Gateway's
// relay mocked in the page (the Gateway side is State.Api.Tests' DefinitionsApiTests), so the story needs the signed-in console only and takes no port.
// It invites a console administrator (`user invite`) as `gateway-secrets.spec.ts` does.
test('the publisher keys the policy names are listed per kind, a replaced one says so, and signatures are required or optional per kind and for a test group', async ({ page, context, baseURL }) => {
  await signInNewAdmin(page, context, baseURL!, 'Trust Tester', `gateway-trust-${Date.now()}@example.com`)
  await trustStory(page)
})
