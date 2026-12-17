# Documents that need review and cleanup

One document was written before the products became one repository and has not been brought up to date. Review and cleanup is **low priority**.

| Document | What it is |
| --- | --- |
| `DbDataSync/architecture/review.md` | Sync's review (code and security) |

It is excluded from the audit and from the automated checks: `scripts/check_docs_commands.py` skips every file named `review.md` (a test says so, `test_the_four_pre_monorepo_reviews_are_not_read`), and `scripts/check_plans.py` reads only `planning/` (and links to it). Its file and command names may be stale; do not copy from it without checking the code. When it is reviewed, bring it up to date or delete it, and remove its name from this file and from the skip list.
