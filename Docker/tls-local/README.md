# Local automatic TLS setup

Every certificate path Switchboard 7.4.0 has, on one machine, with nothing public: ACME HTTP-01 and DNS-01 (with a
wildcard) against Pebble, Let's Encrypt's test server; on-demand TLS gated by an ask URL and an allow-list; and the
internal CA for `*.localtest.me` and `localhost`. The guide behind it is [docs/CERTIFICATES.md](../../docs/CERTIFICATES.md).

| Service | Host port | What it shows |
|---|---|---|
| `switchboard` | HTTPS `18443`, HTTP `18081`, management `19100` | HTTP-01 (`www.pebble.test` as the listener certificate, `shop.pebble.test` per name), on-demand TLS (`*.localtest.me` from the internal CA, `*.pebble.test` from Pebble), internal CA (`localhost`, `app.localtest.me`) |
| `switchboard-dns` | HTTPS `18444`, management `19101` | DNS-01 with a wildcard (`*.wild.pebble.test`) through the Webhook DNS provider |
| `dashboard` | `13100` | The dashboard (server URL `http://localhost:19100` or `http://localhost:19101`, token `sbadmin`) |
| `pebble` | `14100` (directory), `15100` (management) | The ACME server |
| `challtestsrv` | none | DNS for Pebble: every A query answers with `switchboard`; serves the DNS-01 TXT records |
| `helper` | none | The ask URL (`http://helper:8000/ask`, refuses names starting with `denied` and `blocked.localtest.me`) and the DNS-01 webhook (`http://helper:8001`, which writes to challtestsrv) |
| `origin` | none | The demo origin; answers with the request as JSON |

Settings: `sb.json` (`switchboard`) and `sb.dns.json` (`switchboard-dns`). Ports and the private network can be
changed with environment variables listed at the top of `compose.yaml`. The demo secret key and the `sbadmin`
token are for this setup only.

`*.localtest.me` resolves to `127.0.0.1` in public DNS; the `.pebble.test` names exist only inside the compose
network, so the commands below use `curl --resolve` and `openssl s_client -servername` to send each name to
`127.0.0.1`. Commands assume a POSIX shell, `curl`, `jq`, and `openssl`, from this folder.

## 1. Start

The images are built from this checkout (the first build takes a few minutes):

```sh
docker compose up -d --build
```

Wait until both instances have their configured certificates and see the origin as healthy (a few seconds after
they start):

```sh
until [ "$(curl -s -H 'Authorization: Bearer sbadmin' http://localhost:19100/_sb/v1.0/tls | jq '.PendingHostNames | length')" = 0 ] \
   && [ "$(curl -s -H 'Authorization: Bearer sbadmin' http://localhost:19101/_sb/v1.0/tls | jq '.PendingHostNames | length')" = 0 ] \
   && [ "$(curl -sk -o /dev/null -w '%{http_code}' https://localhost:18443/)" = 200 ] \
   && [ "$(curl -sk -o /dev/null -w '%{http_code}' https://localhost:18444/)" = 200 ]; do sleep 2; done
```

## 2. Get the roots

Pebble's root (a new one every time Pebble starts) and the internal CA's root:

```sh
curl -sk https://localhost:15100/roots/0 > pebble-root.pem
curl -s -H 'Authorization: Bearer sbadmin' -o internal-root.pem http://localhost:19100/_sb/v1.0/tls/root-ca
openssl x509 -in internal-root.pem -noout -subject -fingerprint -sha256
```

The fingerprint matches `InternalCa.RootSha256` in `GET /_sb/v1.0/tls`.

## 3. ACME with HTTP-01

`www.pebble.test` is the `Acme` certificate (the listener's own); `shop.pebble.test` has its own certificate from
`Certificates.HostNames`. Pebble validated both over HTTP-01 on the `switchboard` container's port 8080.

```sh
curl -s --cacert pebble-root.pem --resolve www.pebble.test:18443:127.0.0.1 https://www.pebble.test:18443/hello | jq -c '{origin, host}'
curl -s --cacert pebble-root.pem --resolve shop.pebble.test:18443:127.0.0.1 https://shop.pebble.test:18443/hello | jq -c '{origin, host}'
```

## 4. ACME with DNS-01 and a wildcard

`switchboard-dns` published `_acme-challenge.wild.pebble.test` through the webhook; any one label under it is
covered:

```sh
curl -s --cacert pebble-root.pem --resolve api.wild.pebble.test:18444:127.0.0.1 https://api.wild.pebble.test:18444/hello | jq -c '{origin, host}'
curl -s --cacert pebble-root.pem --resolve billing.wild.pebble.test:18444:127.0.0.1 https://billing.wild.pebble.test:18444/hello | jq -c '{origin, host}'
docker compose logs helper | grep webhook
```

## 5. Internal CA

Configured names issued by the internal CA (`localhost` by an issuer rule, `app.localtest.me` by the `*.localtest.me`
rule):

```sh
curl -s --cacert internal-root.pem https://localhost:18443/hello | jq -c '{origin, host}'
curl -s --cacert internal-root.pem --resolve app.localtest.me:18443:127.0.0.1 https://app.localtest.me:18443/hello | jq -c '{origin, host}'
```

## 6. On-demand TLS

A new name under `*.localtest.me` is issued by the internal CA during the first handshake (the ask URL allows it):

```sh
curl -s --cacert internal-root.pem --resolve shop.localtest.me:18443:127.0.0.1 https://shop.localtest.me:18443/shop/x | jq -c '{origin, path, host}'
```

A new name under `*.pebble.test` is issued by Pebble over HTTP-01 while the handshake waits (a second or two):

```sh
curl -s --cacert pebble-root.pem --resolve new.pebble.test:18443:127.0.0.1 https://new.pebble.test:18443/hello | jq -c '{origin, host}'
```

Refused names get the listener's own certificate (`www.pebble.test`), so a client checking the name fails. The
ask URL refuses `denied.localtest.me`; `shop.example.com` is outside `AllowedNames`:

```sh
curl -s --cacert pebble-root.pem --resolve denied.localtest.me:18443:127.0.0.1 https://denied.localtest.me:18443/ ; echo "exit $?"
curl -s --cacert pebble-root.pem --resolve shop.example.com:18443:127.0.0.1 https://shop.example.com:18443/ ; echo "exit $?"
docker compose logs helper | grep -E "allow|refuse"
```

(`exit 60` is curl's "certificate does not match the name".)

## 7. Which certificate each name gets

```sh
for name in www.pebble.test shop.pebble.test new.pebble.test localhost app.localtest.me shop.localtest.me denied.localtest.me; do
  printf '%-22s ' "$name"
  openssl s_client -connect 127.0.0.1:18443 -servername "$name" </dev/null 2>/dev/null \
    | openssl x509 -noout -text | grep -E 'Issuer:|DNS:' | tr -s ' ' | tr '\n' ' '; echo
done
printf '%-22s ' api.wild.pebble.test
openssl s_client -connect 127.0.0.1:18444 -servername api.wild.pebble.test </dev/null 2>/dev/null \
  | openssl x509 -noout -text | grep -E 'Issuer:|DNS:' | tr -s ' ' | tr '\n' ' '; echo
```

## 8. Status and the certificate list

```sh
curl -s -H 'Authorization: Bearer sbadmin' "http://localhost:19100/_sb/v1.0/tls/certificates?ordering=NameAscending" \
  | jq -r '.Objects[] | [.Name, .Issuer, .Source, .NotAfterUtc] | @tsv'
curl -s -H 'Authorization: Bearer sbadmin' "http://localhost:19101/_sb/v1.0/tls/certificates" \
  | jq -r '.Objects[] | [.Name, .Issuer, .Source, .NotAfterUtc] | @tsv'
curl -s -H 'Authorization: Bearer sbadmin' http://localhost:19100/_sb/v1.0/tls \
  | jq -c '{Active, Certificates, ExactSelections, WildcardSelections, OnDemandSelections, DefaultSelections, OnDemand: (.OnDemand | {Issued, Refused, NegativeCacheHits})}'
curl -s -H 'Authorization: Bearer sbadmin' http://localhost:19100/_sb/v1.0/acme | jq -c '{HostNames, Issuer: .Certificate.Issuer, NotAfterUtc: .Certificate.NotAfterUtc, ChallengeType}'
```

Renew one now, or delete it (a configured name is issued again at the next check, every minute here):

```sh
curl -s -X POST -H 'Authorization: Bearer sbadmin' http://localhost:19100/_sb/v1.0/tls/certificates/shop.localtest.me/renew | jq -c '{Name, Thumbprint, NotAfterUtc}'
curl -s -o /dev/null -w '%{http_code}\n' -X DELETE -H 'Authorization: Bearer sbadmin' http://localhost:19100/_sb/v1.0/tls/certificates/shop.localtest.me
```

## 9. The dashboard

Open http://localhost:13100 and sign in with server URL `http://localhost:19100` and the token `sbadmin`.

- **Certificates**: the status (selections, on-demand counters, the internal CA's fingerprint), **Download root
  CA**, and the stored certificates with search, issuer and source filters, paging, **Renew**, and **Delete**.
- **Settings**: **Certificates** (host names, issuer rules, on-demand TLS, the internal CA), **Automatic TLS
  (ACME)**, and **Automatic TLS certificate** (the `Acme` certificate and its renewal window).

Sign in with `http://localhost:19101` to see the DNS-01 instance.

## 10. Reset

Stop and delete everything, including the stored certificates, the ACME accounts, and the internal CA (the next
start creates a new root, so download it again):

```sh
docker compose down -v
rm -f pebble-root.pem internal-root.pem
```

Pebble keeps nothing across restarts, so after `docker compose restart pebble` Switchboard's stored ACME
certificates chain to a root Pebble no longer serves; reset to start clean.
