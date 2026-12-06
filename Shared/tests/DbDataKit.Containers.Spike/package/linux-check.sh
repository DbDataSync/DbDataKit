#!/usr/bin/env bash
# The spike's container checks under Docker on Linux (S23: S19 to S21 in a container, and S11 for comparison with wslc), against a domain.
#
# Against the test domain, on a Linux machine with Docker that reaches it, from the unzipped spike package:
#
#   ./linux-check.sh --realm TEST.EXAMPLE.COM --domain test.example.com --account svc-dbdatakit [--spn-host linuxhost.test.example.com]
#                    [--sql sql.test.example.com] [--pg pg.test.example.com] [--pg-db postgres] [--http http://web.test.example.com/]
#
# It asks for the service account's password and runs the same Kerberos check as S19 and S20 inside the first service image. With --spn-host it
# starts the Negotiate endpoint of S21 on port 18492, signs in to it as the service account (S20's HTTP sign-in), and waits until Enter is pressed,
# so a domain user can open http://<spn-host>:18492/whoami from a Windows machine (HTTP/<spn-host> must be an SPN of the service account and
# resolve to this machine).
#
# Against testenv's Samba domain controller (CI does this; `testenv/testenv.sh up samba-ad`, then `eval "$(testenv/testenv.sh env)"`):
#
#   ./linux-check.sh --realm DBKIT.TEST --domain dbkit.test --account svc-dbdatakit --spn-host app.dbkit.test \
#                    --network dbkit-test_default --kdc dc1.dbkit.test --ldap-server dc1.dbkit.test \
#                    --password-file pw.txt --user ana --user-password-file pw.txt
#
#   --network NET              runs the container on that Docker network, named --spn-host there
#   --kdc HOST                 the KDC, when the domain's SRV records do not reach the container
#   --ldap-server HOST         the domain controller LDAP is read from (default: the domain's name)
#   --password-file F          the service account's password from a file, not asked
#   --user U --user-password-file F
#                              signs in as that person from inside the container and opens the Negotiate endpoint with their ticket (S21),
#                              instead of waiting for someone to open it from Windows
#   --no-domain                the container's profile only
#
# Its results go to linux-results.tar.gz beside this script, with a record per check (linux-results.py); copy it beside spike.ps1 before
# .\spike.ps1 collect, or send it back. It exits 1 when a check did not pass.
set -euo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
out="$here/linux-results"
rm -rf "$out" && mkdir -p "$out"
image=dbdatakit-spike-service-a:1
no_domain=false realm="" domain="" account="" spn_host="" network="" kdc="" ldap_server="" password_file="" user="" user_password_file=""
extra=()
while [ $# -gt 0 ]; do
  case "$1" in
    --no-domain) no_domain=true; shift ;;
    --realm) realm=$2; shift 2 ;;
    --domain) domain=$2; shift 2 ;;
    --account) account=$2; shift 2 ;;
    --spn-host) spn_host=$2; extra+=(--spn-host "$2"); shift 2 ;;
    --network) network=$2; shift 2 ;;
    --kdc) kdc=$2; extra+=(--kdc "$2"); shift 2 ;;
    --ldap-server) ldap_server=$2; shift 2 ;;
    --password-file) password_file=$2; shift 2 ;;
    --user) user=$2; shift 2 ;;
    --user-password-file) user_password_file=$2; shift 2 ;;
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
  ldap_server=${ldap_server:-$domain}
  if [ -n "$password_file" ]; then password="$(head -n 1 "$password_file")"; else read -r -s -p "The password of $account@$realm: " password; echo; fi
  run=(-d --name spike-linux --cap-drop ALL -p 18492:8090 --tmpfs /dev/shm:rw,nosuid,nodev,mode=1777)
  if [ -n "$network" ]; then run+=(--network "$network"); [ -n "$spn_host" ] && run+=(--network-alias "$spn_host"); fi
  docker rm -f spike-linux >/dev/null 2>&1 || true
  docker run "${run[@]}" "$image" sleep infinity >/dev/null
  trap 'docker rm -f spike-linux >/dev/null 2>&1 || true' EXIT
  printf '%s\n' "$password" | docker exec -i spike-linux spike-probe kerberos check --realm "$realm" --account "$account" --domain "$domain" \
    --ldap "$ldap_server" ${user:+--ldap-user "$user"} ${extra[@]+"${extra[@]}"} > "$out/S23.kerberos-check.json" || true
  unset password
  echo "S19 and S20 under Docker: $out/S23.kerberos-check.json"
  if [ -n "$spn_host" ]; then
    krb=(-e KRB5_CONFIG=/dev/shm/spike/krb5.conf -e KRB5_KTNAME=FILE:/dev/shm/spike/spike.keytab -e KRB5CCNAME=FILE:/dev/shm/spike/ccache -e LDAPSASL_NOCANON=on)
    docker exec -d "${krb[@]}" spike-linux sh -c \
      "spike-probe kerberos negotiate-serve --port 8090 --domain $domain --ldap-server $ldap_server > /dev/shm/spike/negotiate.log 2>&1"
    for _ in $(seq 1 30); do
      docker exec spike-linux spike-probe call --url http://127.0.0.1:8090/health --no-proxy >/dev/null 2>&1 && break
      sleep 1
    done
    # S20's HTTP sign-in: the service account's own ticket to the endpoint
    docker exec "${krb[@]}" spike-linux spike-probe kerberos http --url "http://$spn_host:8090/whoami" > "$out/S23.http-service-account.json" || true
    if [ -n "$user" ]; then
      user_password="$(head -n 1 "${user_password_file:?give --user-password-file with --user}")"
      printf '%s\n' "$user_password" | docker exec -i spike-linux spike-probe kerberos as-user --realm "$realm" --user "$user" --domain "$domain" \
        ${kdc:+--kdc "$kdc"} --url "http://$spn_host:8090/whoami" > "$out/S23.as-user.json" || true
      unset user_password
    else
      echo "S21 under Docker: from a Windows machine in the domain, open http://$spn_host:18492/whoami as a domain user (or run"
      echo "  .\\bin\\dbdatakit-spike.exe client negotiate --url http://$spn_host:18492/whoami there). Press Enter when done."
      read -r _
    fi
    docker exec spike-linux cat /dev/shm/spike/negotiate.log > "$out/S23.negotiate.log" 2>&1 || true
  fi
fi

status=0
python3 "$here/linux-results.py" "$out" || status=$?
tar -czf "$here/linux-results.tar.gz" -C "$out" .
echo "The results are in $here/linux-results.tar.gz"
exit "$status"
