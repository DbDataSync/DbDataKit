import { test } from '@playwright/test'
import { signInNewAdmin } from './people'
import { kerberosStory } from './runner-editors'

// The Kerberos accounts of a runner on its Packages page, with the runner's relay routes mocked in the page, so the story needs the signed-in console only and takes no port (the runner side is
// DbDataRunner.Tests' RunnerKerberosApiTests). It signs in a new administrator, so the file sorts after `identity-home` and `first-run`.
test('a runner\'s Kerberos account is made from its password on the Packages page: a wrong password is refused in the domain\'s words, the password never stays in the page, the account is checked, given a new password and deleted, and a refusal by role is shown', async ({ page, context, baseURL }) => {
  await signInNewAdmin(page, context, baseURL!, 'Kerberos Tester', `runner-kerberos-${Date.now()}@example.com`)
  await kerberosStory(page)
})
