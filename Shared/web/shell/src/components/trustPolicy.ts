/** What the signature policy of a kind means, in words. */
export function policyText(kind: string, required: boolean, testGroup: boolean): string {
  if (required) return `Every version of ${kind} must carry a signature from a publisher key listed here; an unsigned version, or one signed with a key the policy does not name or one the signer replaced, is refused and the version that serves stays.`
  return testGroup
    ? `This group is marked a test group, so unsigned versions of ${kind} are accepted and recorded as unsigned. A signature that is there is still checked.`
    : `Unsigned versions of ${kind} are accepted and recorded as unsigned (an administrator turned the requirement off). A signature that is there is still checked.`
}
