#!/usr/bin/env bash
# The licence files of one native part, as dist/images/native-parts.txt lists them: every line whose file pattern is the one given, its licence
# file under licenses/native/ and the SHA-256 recorded for it. The images carry these under /usr/share/licenses/dbdatakit; a release zip that
# ships the part carries them beside it.
#   dist/images/part-licences.sh copy  <pattern> <folder>   copies each licence file into <folder> (by its file name), each checked first
#   dist/images/part-licences.sh check <pattern> <folder>   fails unless <folder> holds each licence file with its recorded SHA-256
# Example: dist/images/part-licences.sh copy /opt/dbdatakit/workspace/bun/bun "$STAGE/bun"
set -euo pipefail
mode="${1:?usage: part-licences.sh copy|check <pattern> <folder>}"
part="${2:?usage: part-licences.sh copy|check <pattern> <folder>}"
folder="${3:?usage: part-licences.sh copy|check <pattern> <folder>}"
here="$(cd "$(dirname "$0")" && pwd)"
root="$(cd "$here/../.." && pwd)"
parts="$here/native-parts.txt"
sha256() { if command -v sha256sum >/dev/null 2>&1; then sha256sum "$1" | cut -d' ' -f1; else shasum -a 256 "$1" | cut -d' ' -f1; fi; }

count=0
while read -r pattern file sum _; do
  [ "$pattern" = "$part" ] || continue
  count=$((count + 1))
  name="$(basename "$file")"
  case "$mode" in
    copy)
      from="$root/licenses/native/$file"
      [ "$sum" = - ] || [ "$(sha256 "$from")" = "$sum" ] || { echo "part-licences: licenses/native/$file is not the text $parts records (SHA-256 $sum)" >&2; exit 1; }
      mkdir -p "$folder"
      cp "$from" "$folder/$name" ;;
    check)
      [ -f "$folder/$name" ] || { echo "part-licences: $folder has no $name, a licence of $part" >&2; exit 1; }
      [ "$sum" = - ] || [ "$(sha256 "$folder/$name")" = "$sum" ] || { echo "part-licences: $folder/$name is not the text $parts records (SHA-256 $sum)" >&2; exit 1; } ;;
    *) echo "part-licences: the mode is copy or check, not '$mode'" >&2; exit 2 ;;
  esac
done < "$parts"
[ "$count" -gt 0 ] || { echo "part-licences: $parts lists no part $part" >&2; exit 1; }
echo "part-licences: $mode: $count licence file(s) of $part in $folder"
