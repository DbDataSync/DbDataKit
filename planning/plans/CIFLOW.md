# CIFLOW

Code reaches `main` through the `next` branch and a daily full run; a pull request runs only what it touches and retries a failing test once;
planning lands on `main` straight away; flakes are fixed by pattern, not one by one; and a status page shows every plan's and subject's state and the
backlog's trend, never more than a few hours old.

1. CI-13: the `next` branch and the fixed branch names
2. CI-1: a pull request runs only what it touches
3. CI-14: one automatic retry, reported
4. CI-2: the promotion run moves `main`
5. CI-16: the status page
6. CI-15: the Windows loop job
7. CI-17: test hosts bind port 0
8. CI-18: SQLite in tests on Windows
9. CI-19: waits on events, not time
10. CI-3: the flake list and the docs
11. CI-23: the browser stories install Chromium's libraries from the package cache
