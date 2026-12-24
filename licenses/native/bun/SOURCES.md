# The source of Bun and of the LGPL libraries in it

The Workspace carries Bun 1.3.14 unmodified, as the program `bun`: the release
<https://github.com/oven-sh/bun/releases/tag/bun-v1.3.14>. Bun is under the MIT licence (`LICENSE.md`). It links two libraries statically that
are under the GNU licences beside this file:

| Library | Licence | Its source, at the commit Bun 1.3.14 was built from |
| --- | --- | --- |
| JavaScriptCore and WebCore (WebKit) | LGPL-2.0, `LGPL-2.0-JavaScriptCore.txt` | <https://github.com/oven-sh/WebKit/tree/5488984d20e0dbfe4be2c3ba8fb18eb81a5e0e8b> |
| tinycc | LGPL-2.1, `LGPL-2.1-tinycc.txt` | <https://github.com/oven-sh/tinycc/tree/12882eee073cfe5c7621bcfadf679e1372d4537b> |

Bun's own source, with the object files that use these libraries, is <https://github.com/oven-sh/bun/tree/bun-v1.3.14>.

To change one of these libraries and link Bun again, build Bun from that source with your changed library, as `LICENSE.md` describes. The
Workspace runs the `bun` in its `bun` folder only when the program has the hash recorded in `bun.pin` in the same folder, so put the new
program's SHA-256 in `bun.pin` (`BIN_SHA256_<platform>`) beside it.
