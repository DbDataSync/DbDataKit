#!/usr/bin/env bash
# Starts the test domain controller. On the first start it provisions the realm and makes the test accounts:
#   - SAMBA_AD_SERVICE_ACCOUNT (svc-dbdatakit): a service account with AES keys only (msDS-SupportedEncryptionTypes = 24, AES128 and AES256), whose
#     password never expires, with the SPN HTTP/<SAMBA_AD_SPN_HOST> registered on it, as a domain administrator does with setspn, in the group
#     dbkit-services (ASP.NET Core's Negotiate handler fails reading the groups of an account that is in no group but its primary one);
#   - SAMBA_AD_USER (ana): a person, in the group SAMBA_AD_GROUP (dbkit-readers);
#   - SAMBA_AD_LONE_USER (bo): a person in no group but their primary one (Domain Users).
# Every password is SAMBA_AD_PASSWORD. The DC's own name is dc1.<domain>. When the realm exists it only starts Samba, after making an account
# a later version of this script added.
set -euo pipefail
realm="${SAMBA_AD_REALM:-DBKIT.TEST}"
domain="${realm,,}"
netbios="${SAMBA_AD_NETBIOS:-${realm%%.*}}"
password="${SAMBA_AD_PASSWORD:?SAMBA_AD_PASSWORD is required}"
service="${SAMBA_AD_SERVICE_ACCOUNT:-svc-dbdatakit}"
spn_host="${SAMBA_AD_SPN_HOST:-app.$domain}"
user="${SAMBA_AD_USER:-ana}"
group="${SAMBA_AD_GROUP:-dbkit-readers}"
lone="${SAMBA_AD_LONE_USER:-bo}"
sam=/var/lib/samba/private/sam.ldb

if [ ! -f "$sam" ]; then
  # no extended attributes: a container's file system may refuse the security ones Samba stores its ACLs in, so they go to a database file instead
  samba-tool domain provision --realm="$realm" --domain="$netbios" --host-name=dc1 --server-role=dc --dns-backend=SAMBA_INTERNAL \
    --adminpass="$password" --use-rfc2307 --option="dns forwarder = 127.0.0.11" --option="posix:eadb = /var/lib/samba/private/eadb.tdb" \
    --option="vfs objects = dfs_samba4 acl_xattr xattr_tdb"
  samba-tool user create "$service" "$password" --description="the test service account"
  samba-tool user setexpiry "$service" --noexpiry
  samba-tool spn add "HTTP/$spn_host" "$service"
  dn="$(ldbsearch -H "$sam" "(sAMAccountName=$service)" dn | sed -n 's/^dn: //p')"
  printf 'dn: %s\nchangetype: modify\nreplace: msDS-SupportedEncryptionTypes\nmsDS-SupportedEncryptionTypes: 24\n' "$dn" | ldbmodify -H "$sam"
  samba-tool user create "$user" "$password" --description="a test person"
  samba-tool user setexpiry "$user" --noexpiry
  samba-tool group add "$group"
  samba-tool group addmembers "$group" "$user"
  samba-tool group add dbkit-services
  samba-tool group addmembers dbkit-services "$service"
  echo "samba-ad: provisioned $realm with $service (HTTP/$spn_host) and $user in $group"
fi
if ! ldbsearch -H "$sam" "(sAMAccountName=$lone)" dn | grep -q '^dn: '; then
  samba-tool user create "$lone" "$password" --description="a test person in no group but their primary one"
  samba-tool user setexpiry "$lone" --noexpiry
fi
# Clients in the container find the KDC by name: Docker's resolver, which the container uses, has none of the domain's SRV records.
printf '[libdefaults]\n    default_realm = %s\n    dns_lookup_kdc = false\n    rdns = false\n[realms]\n    %s = {\n        kdc = 127.0.0.1\n        admin_server = 127.0.0.1\n    }\n' \
  "$realm" "$realm" > /etc/krb5.conf
exec samba --foreground --no-process-group --debug-stdout
