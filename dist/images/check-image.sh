#!/usr/bin/env bash
# Checks an image of the suite from the inside: no file has its setuid or setgid bit, every installed package of the distribution has its copyright
# file, and, given the list of native parts (native-parts.txt), every native file under /opt/dbdatakit/ is one the list names, with its licence
# file present and, where the list records one, of that SHA-256. A part with several licence files has a line per file, each with the same pattern.
# Run as root in a container of the image, with this folder mounted:
#   docker run --rm --user 0 --entrypoint /bin/bash -v "$PWD/dist/images:/check:ro" dbdatakit-base:dev /check/check-image.sh /check/native-parts.txt
# Prints one line per problem and exits 1 when there is one.
set -euo pipefail
parts=${1:-}
licences=/usr/share/licenses/dbdatakit
problems=0
problem() { echo "check-image: $*"; problems=$((problems + 1)); }

# Setuid and setgid files: a container where no-new-privileges cannot be set (wslc) must have nothing to gain privileges through.
while IFS= read -r file; do
  problem "$file has its setuid or setgid bit"
done < <(find / -xdev -type f -perm /6000 2>/dev/null)

# The distribution's packages bring their licences as /usr/share/doc/<package>/copyright.
while IFS= read -r package; do
  [ -e "/usr/share/doc/$package/copyright" ] || problem "the package $package has no /usr/share/doc/$package/copyright"
done < <(dpkg-query -W -f '${db:Status-Abbrev} ${Package}\n' | awk '$1 == "ii" { sub(/:.*/, "", $2); print $2 }')

if [ -n "$parts" ]; then
  patterns=() files=() sums=()
  while read -r pattern file sum _; do
    case "$pattern" in ''|'#'*) continue ;; esac
    patterns+=("$pattern") files+=("$file") sums+=("$sum")
  done < "$parts"
  [ ${#patterns[@]} -gt 0 ] || problem "$parts lists no native part"
  matched=()
  for i in "${!patterns[@]}"; do matched[i]=0; done
  # every ELF file under /opt/dbdatakit/: a library, a program of our own or of a part
  while IFS= read -r -d '' file; do
    [ "$(head -c 4 "$file" | od -An -tx1 | tr -d ' \n')" = 7f454c46 ] || continue
    found=
    for i in "${!patterns[@]}"; do
      # shellcheck disable=SC2254  # the pattern is a shell pattern on purpose
      case "$file" in ${patterns[i]}) found=$i; matched[i]=1 ;; esac
    done
    [ -n "$found" ] || problem "$file is a native file that $parts does not list, so its licence is not known"
  done < <(find /opt/dbdatakit/ -type f -print0)
  for i in "${!patterns[@]}"; do
    [ "${matched[i]}" = 1 ] || problem "no file of the image is ${patterns[i]}, which $parts lists"
    licence="$licences/${files[i]}"
    if [ ! -f "$licence" ]; then
      problem "the licence of ${patterns[i]}, $licence, is not in the image"
    elif [ "${sums[i]}" != - ] && [ "$(sha256sum "$licence" | cut -d' ' -f1)" != "${sums[i]}" ]; then
      problem "$licence is not the licence text $parts records (its SHA-256 is not ${sums[i]})"
    fi
  done
fi

if [ "$problems" -gt 0 ]; then echo "check-image: $problems problem(s)"; exit 1; fi
echo "check-image: no setuid or setgid file, every package has its copyright file${parts:+, every native file has its licence}"
