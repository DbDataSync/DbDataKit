#!/usr/bin/env bash
# The spike's container checks under Docker on Linux (S23, and S11 for comparison with wslc), on a Linux machine with Docker that reaches the test
# domain. From the unzipped spike package:
#
#   ./linux-check.sh --realm TEST.EXAMPLE.COM --domain test.example.com --account svc-dbdatakit [--spn-host linuxhost.test.example.com]
#                    [--sql sql.test.example.com] [--pg pg.test.example.com] [--pg-db postgres] [--http http://web.test.example.com/]
#   ./linux-check.sh --no-domain          the container's profile only
#
# It asks for the service account's password, runs the same Kerberos check as S19 and S20 inside the first service image, and, with --spn-host,
# leaves the Negotiate endpoint of S21 listening on port 18492 until Enter is pressed, so a domain user can open
# http://<spn-host>:18492/whoami from a Windows machine (HTTP/<spn-host> must be an SPN of the service account and resolve to this machine).
# Its results go to linux-results.tar.gz beside this script; copy it beside spike.ps1 before .\spike.ps1 collect, or send it back.
set -euo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
out="$here/linux-results"
rm -rf "$out" && mkdir -p "$out"
image=dbdatakit-spike-service-a:1
no_domain=false realm="" domain="" account="" spn_host="" extra=()
while [ $# -gt 0 ]; do
  case "$1" in
    --no-domain) no_domain=true; shift ;;
    --realm) realm=$2; shift 2 ;;
    --domain) domain=$2; shift 2 ;;
    --account) account=$2; shift 2 ;;
    --spn-host) spn_host=$2; extra+=(--spn-host "$2"); shift 2 ;;
    --sql|--pg|--pg-db|--pg-user|--http|--kvno|--salt) extra+=("$1" "$2"); shift 2 ;;
    *) echo "linux-check.sh: unknown option $1" >&2; exit 2 ;;
  esac
done

if ! docker image inspect "$image" >/dev/null 2>&1; then docker load -i "$here/images/spike-images.tar"; fi
{ uname -a; docker version --format 'docker {{.Server.Version}}'; cat /etc/os-release; } > "$out/linux-machine.txt" 2>&1

# The container's profile under Docker's defaults, and with every capability dropped as a service container is started.
docker run --rm "$image" spike-probe inspect --setuid > "$out/S11.docker-defaults.json"
docker run --rm --cap-drop ALL --security-opt no-new-privileges --read-only "$image" spike-probe inspect > "$out/S11.docker-service-options.json"
echo "S11 under Docker: $out/S11.docker-*.json"

if [ "$no_domain" = false ]; then
  if [ -z "$realm" ] || [ -z "$account" ]; then echo "linux-check.sh: give --realm and --account, or --no-domain" >&2; exit 2; fi
  domain=${domain:-$(echo "$realm" | tr '[:upper:]' '[:lower:]')}
  read -r -s -p "The password of $account@$realm: " password; echo
  docker rm -f spike-linux >/dev/null 2>&1 || true
  docker run -d --name spike-linux --cap-drop ALL -p 18492:8090 --tmpfs /dev/shm:rw,nosuid,nodev,mode=1777 "$image" sleep infinity >/dev/null
  printf '%s\n' "$password" | docker exec -i spike-linux spike-probe kerberos check --realm "$realm" --account "$account" --domain "$domain" \
    --ldap "$domain" ${extra[@]+"${extra[@]}"} > "$out/S23.kerberos-check.json" || true
  unset password
  echo "S19 and S20 under Docker: $out/S23.kerberos-check.json"
  if [ -n "$spn_host" ]; then
    docker exec -d -e KRB5_CONFIG=/dev/shm/spike/krb5.conf -e KRB5_KTNAME=FILE:/dev/shm/spike/spike.keytab -e KRB5CCNAME=FILE:/dev/shm/spike/ccache \
      spike-linux sh -c "spike-probe kerberos negotiate-serve --port 8090 --domain $domain > /dev/shm/spike/negotiate.log 2>&1"
    echo "S21 under Docker: from a Windows machine in the domain, open http://$spn_host:18492/whoami as a domain user (or run"
    echo "  .\\bin\\dbdatakit-spike.exe client negotiate --url http://$spn_host:18492/whoami there). Press Enter when done."
    read -r _
    docker exec spike-linux cat /dev/shm/spike/negotiate.log > "$out/S23.negotiate.log" 2>&1 || true
  fi
  docker rm -f spike-linux >/dev/null
fi

tar -czf "$here/linux-results.tar.gz" -C "$out" .
echo "The results are in $here/linux-results.tar.gz"
