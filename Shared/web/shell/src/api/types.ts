/** Who the caller is, and how they could sign in. The one endpoint the app can always call — the
 * answer to "am I signed in" cannot itself require being signed in. */
export interface AuthStatus {
  authenticated: boolean
  userId: string | null
  displayName: string | null
  /** `Admin` or `Viewer`. Null when nobody is signed in, and on a deployment that has deliberately
   * turned authentication off — where everything is permitted and nobody has a name. */
  role: string | null
  /** Sign-in methods this deployment offers, so the sign-in screen shows the ones that exist. */
  methods: string[]
  /** The server runs with the development flag: every request without a session is the development administrator, and every page shows a banner.
   * Absent from a server that does not say. */
  development?: boolean
}

/**
 * One notification from the global feed — see phase 77.
 *
 * `kind` is an open set: the server may write a kind this build has never heard of, which is why
 * nothing keys rendering off it. `message` is what the server said at the time, stored rather than
 * recomposed, so an old row still reads correctly after the run it describes has been pruned.
 */
export interface NotificationRecord {
  id: number
  kind: string
  createdAtUtc: string
  taskName: string | null
  mappingName: string | null
  runId: string | null
  message: string
}

/**
 * `personalized` is false where the deployment does not authenticate: there is no user to key a read
 * cursor to, so everything reads as unread permanently. The bell says so rather than offering a
 * dismissal that would not stick.
 */
export interface NotificationFeed {
  notifications: NotificationRecord[]
  lastSeenNotificationId: number | null
  unreadCount: number
  personalized: boolean
}

/** What every signed-in user may know about the running instance. A product's own `/api/about` may say more. */
export interface AboutInfo {
  /** This build's informational version. */
  version: string | null
}

/** One way a person can sign in, as the users list shows it. */
export interface UserCredentialSummary {
  id: string
  method: string
  label: string | null
  createdAtUtc: string
  lastUsedAtUtc: string | null
}

export interface UserSummary {
  id: string
  displayName: string
  email: string | null
  /** Whether the address is one other ways of signing in are matched on (an administrator entered it, the domain or the identity home vouched for it); false with an address means the person typed it and nobody checked. */
  emailVerified: boolean
  role: string
  enabled: boolean
  credentials: UserCredentialSummary[]
}

/** An invitation as it is made: the link is shown once and never recoverable (the code is hashed the moment it is made). */
export interface CreatedInvite {
  url: string
  expiresAtUtc: string
  role: string
}
