/** An Ed25519 public key as the add call reads it: 32 bytes written in base64url (43 characters; trailing `=` is left off). */
export function validPublicKey(text: string): boolean {
  return /^[A-Za-z0-9_-]{43}$/.test(text.trim().replace(/=+$/, ''))
}

/** What the signature policy of a kind means, in words. */
export function policyText(kind: string, required: boolean, testGroup: boolean): string {
  if (required) return `Every version of ${kind} must carry a signature from a key listed here; an unsigned version, or one signed with an unknown or revoked key, is refused and the version that serves stays.`
  return testGroup
    ? `This group is marked a test group, so unsigned versions of ${kind} are accepted and recorded as unsigned. A signature that is there is still checked.`
    : `Unsigned versions of ${kind} are accepted and recorded as unsigned (an administrator turned the requirement off). A signature that is there is still checked.`
}
