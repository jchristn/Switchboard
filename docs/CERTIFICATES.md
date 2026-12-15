# Certificates and Automatic TLS

How to get Switchboard to serve trusted HTTPS, path by path: a public certificate from Let's Encrypt, a wildcard
through DNS, certificates issued while the client connects (on-demand TLS), certificates from Switchboard's own
internal CA for development and internal names, and your own certificate file. Every snippet below is a part of
`sb.json` or a management API request; the full reference is in the README
([Automatic TLS](../README.md#automatic-tls-acme--lets-encrypt)) and [REST_API.md](REST_API.md).

## Contents

- [Which path to use](#which-path-to-use)
- [How a certificate is chosen](#how-a-certificate-is-chosen)
- [Let's Encrypt with HTTP-01](#lets-encrypt-with-http-01)
- [Wildcards with DNS-01](#wildcards-with-dns-01)
- [Many names: one certificate per name](#many-names-one-certificate-per-name)
- [On-demand TLS](#on-demand-tls)
- [Internal CA](#internal-ca)
- [Bring your own certificate](#bring-your-own-certificate)
- [Renewal and ARI](#renewal-and-ari)
- [Several instances](#several-instances)
- [Dashboard](#dashboard)
- [Management API](#management-api)
- [Metrics](#metrics)
- [Troubleshooting](#troubleshooting)
- [Local testing](#local-testing)

## Which path to use

| You have | Use |
|---|---|
| A few public names that resolve to this server, port 80 reachable | [Let's Encrypt with HTTP-01](#lets-encrypt-with-http-01) (`Acme`) |
| A wildcard (`*.example.com`), or port 80 is closed, and API access to your DNS | [DNS-01](#wildcards-with-dns-01) (`Acme` with `ChallengeType` `Dns01`) |
| Hundreds or thousands of names, each wanting its own certificate | [Certificates.HostNames](#many-names-one-certificate-per-name) |
| Customer domains you do not know in advance (SaaS custom domains) | [On-demand TLS](#on-demand-tls) |
| `localhost`, internal names (`*.internal`, `*.corp`), IP addresses, development | [Internal CA](#internal-ca) |
| A certificate from your own CA or vendor | [A PFX file per listener](#bring-your-own-certificate) |

The paths combine: one server can serve a Let's Encrypt certificate for its public names, internal-CA
certificates for `localhost` and internal names, and on-demand certificates for customer domains, all on the same
listener. New in 7.4.0: everything under `Certificates` (per-name certificates, SNI selection, on-demand TLS, and
the internal CA). Everything is off by default.

## How a certificate is chosen

A TLS listener is an entry of `Listeners.Http` with `"Ssl": { "Enable": true }`. Without the `Certificates`
section (or with nothing in it turned on), each listener serves one certificate: its `PfxCertificateFile`, or
the `Acme` certificate.

With `Certificates` in use, Switchboard picks the certificate during each handshake from the name the client
sends (SNI), in this order:

1. A certificate stored for the exact name (`shop.example.com`).
2. A wildcard for the name's parent (`*.example.com` for `shop.example.com`; one label only, as in browsers).
3. With on-demand TLS, a new certificate issued now, if the name passes the gate. Skipped for names the listener's own
   certificate covers.
4. The listener's own certificate: its `PfxCertificateFile`, the `Acme` certificate, or, when it has neither, an
   internal-CA certificate for `localhost`, `127.0.0.1`, `::1`, and the listener's host name (or a temporary
   self-signed one when the internal CA is off).

A client that sends no name (an IP address in the URL) gets a certificate stored for the listener's local
address, if any, else the listener's own. Certificates are kept in the database with their keys encrypted
(`Management.SecretEncryptionKey`), so every instance on the database serves them.

## Let's Encrypt with HTTP-01

Prerequisites:

- Each name resolves (A/AAAA records) to the public address of this server.
- **Port 80** from the internet reaches Switchboard (the ACME service fetches
  `http://{name}/.well-known/acme-challenge/{token}`), and port 443 reaches the TLS listener.
- The server's clock is correct (within a minute or so).

Start with Let's Encrypt's **staging** service, which has generous limits and issues untrusted certificates:

```json
{
  "Listeners": {
    "Http": [
      { "Id": "https", "Hostname": "*", "Port": 443, "Ssl": { "Enable": true } }
    ]
  },
  "Acme": {
    "Enable": true,
    "DirectoryUrl": "https://acme-staging-v02.api.letsencrypt.org/directory",
    "AcceptTermsOfService": true,
    "Email": "ops@example.com",
    "HostNames": [ "example.com", "www.example.com" ]
  }
}
```

Leave port 80 out of `Listeners`: Switchboard opens a small plain-HTTP listener on `Acme.HttpChallengePort`
(default 80) that answers challenges and redirects everything else to HTTPS. Add a plain listener on port 80 only to
serve plain HTTP yourself. It answers the challenges too, but `RedirectHttpToHttps` does not apply to it: other
requests go to the endpoints that serve that listener, and get `400` when none matches.

In Docker, publish port 80 too: `-p 80:8080 -p 443:8443` with the `https` listener on 8443,
`"HttpChallengePort": 8080`, and `"HttpsRedirectPort": 443`.

**Keep the encryption key and the database.** Certificates and the ACME account are stored encrypted with
`Management.SecretEncryptionKey`. When it is not set, Switchboard generates one at the first start and saves it in
`sb.json`. If `sb.json` is read-only (a `:ro` mount, a Kubernetes ConfigMap) or is replaced at each deployment, set the
key yourself (32 random bytes in base64: `openssl rand -base64 32`). Otherwise every restart generates a new key, cannot
read the stored certificate, and orders another one, which soon meets Let's Encrypt's limits. Keep the database on a
volume for the same reason.

Check issuance:

```sh
curl -s -H "Authorization: Bearer $TOKEN" http://localhost:9000/_sb/v1.0/acme | jq '.Certificate, .LastError'
openssl s_client -connect example.com:443 -servername example.com </dev/null 2>/dev/null | openssl x509 -noout -issuer -dates
```

The issuer reads `(STAGING)` with staging. When it works, remove `DirectoryUrl` (production is the default) and
restart. The staging certificate is not reused for another directory, so a production one is obtained at startup. The dashboard shows the same
status on the **Settings** page under **Automatic TLS certificate**.

`Acme` puts all its names on one certificate, at most 100 in total: `Acme.HostNames` first, then endpoints' host names
with `IncludeEndpointHosts`. Names past 100 are left out, with a warning. For many names, or names that come and go, use
[Certificates.HostNames](#many-names-one-certificate-per-name).

## Wildcards with DNS-01

DNS-01 proves control by publishing a TXT record at `_acme-challenge.{name}`. Port 80 need not be reachable, and
wildcards can be certified. Switchboard writes the record through a DNS provider:

```json
{
  "Acme": {
    "Enable": true,
    "AcceptTermsOfService": true,
    "Email": "ops@example.com",
    "ChallengeType": "Dns01",
    "HostNames": [ "example.com", "*.example.com" ],
    "Dns": {
      "Provider": "Cloudflare",
      "Cloudflare": { "ApiToken": "<token with Zone.DNS edit>" }
    }
  }
}
```

The providers and the settings each uses:

| `Provider` | Settings | Keeping the secret out of `sb.json` |
|---|---|---|
| `Cloudflare` | `Cloudflare.ApiToken` (Zone DNS Edit, plus Zone Read unless `ZoneId` is set), optional `ZoneId`, `ApiUrl` | Set it with `PUT /settings` (stored masked, never returned), and protect the file |
| `Route53` | `Route53.AccessKeyId`, `SecretAccessKey`, optional `SessionToken`, `HostedZoneId`, `Region` | Leave the keys out: the `AWS_ACCESS_KEY_ID`, `AWS_SECRET_ACCESS_KEY`, and `AWS_SESSION_TOKEN` environment variables are used |
| `Rfc2136` | `Rfc2136.Server` (`host:port`), optional `Zone`, `TsigKeyName`, `TsigSecret` (base64), `TsigAlgorithm` (`hmac-sha256`, `hmac-sha512`) | Restrict the TSIG key to `_acme-challenge` TXT updates in the server's policy |
| `Webhook` | `Webhook.Url`, optional `BearerToken`; POSTs `{"fqdn":"_acme-challenge.example.com.","value":"..."}` to `{Url}/present` and `{Url}/cleanup` | Run the webhook next to your DNS credentials, so Switchboard never holds them |

Route 53 without keys in the file:

```json
{
  "Acme": {
    "Enable": true,
    "AcceptTermsOfService": true,
    "ChallengeType": "Dns01",
    "HostNames": [ "*.example.com" ],
    "Dns": {
      "Provider": "Route53",
      "Route53": { "HostedZoneId": "Z0123456789ABCDEFGHIJ", "Region": "us-east-1" }
    }
  }
}
```

RFC 2136 (BIND, Knot, PowerDNS):

```json
{
  "Acme": {
    "Enable": true,
    "AcceptTermsOfService": true,
    "ChallengeType": "Dns01",
    "HostNames": [ "*.example.com" ],
    "Dns": {
      "Provider": "Rfc2136",
      "Rfc2136": {
        "Server": "ns1.example.com:53",
        "Zone": "example.com",
        "TsigKeyName": "acme-update",
        "TsigSecret": "c2VjcmV0LXNoYXJlZC13aXRoLXRoZS1uYW1lLXNlcnZlcg==",
        "TsigAlgorithm": "hmac-sha256"
      }
    }
  }
}
```

Delegating validation: make `_acme-challenge.example.com` a CNAME to a name in a zone the credentials are limited
to (`example.com.acme.example.net`); `FollowCname` (on by default) publishes the record at the target.

Switchboard waits for the record to be visible on the zone's authoritative name servers (or on `Dns.Resolvers`)
for up to `PropagationTimeoutSeconds` (120) before asking for validation. Secrets set through the management API
or the dashboard are masked in `GET /settings` and kept when the masked value is sent back.

## Many names: one certificate per name

`Certificates.HostNames` keeps a certificate of its own for each name (up to 1,000), issued at startup when
missing and renewed on its own schedule. A failure for one name does not hold up the others, and adding a name
does not reissue the rest.

```json
{
  "Acme": {
    "Enable": true,
    "AcceptTermsOfService": true,
    "Email": "ops@example.com",
    "HostNames": [ "example.com" ]
  },
  "Certificates": {
    "HostNames": [ "shop.example.com", "blog.example.com", "docs.example.com" ],
    "Issuer": "Acme"
  }
}
```

Names here are issued by `Certificates.Issuer` (`Acme`, the default, or `Internal`) unless a rule in
`IssuerRules` says otherwise; the first matching rule wins. A pattern is an exact name, `*.suffix` (any depth
below the suffix, not the suffix itself), `IP` (any IP address), one IP address, or a CIDR block. With `Acme`
enabled as above:

```json
{
  "Certificates": {
    "HostNames": [ "shop.example.com", "grafana.internal", "localhost", "10.0.0.5" ],
    "Issuer": "Acme",
    "IssuerRules": [
      { "Pattern": "*.internal", "Issuer": "Internal" },
      { "Pattern": "localhost", "Issuer": "Internal" },
      { "Pattern": "IP", "Issuer": "Internal" }
    ],
    "InternalCa": { "Enable": true }
  }
}
```

ACME-issued names use the challenge type in `Acme` (`Http01` cannot issue wildcards; no ACME service issues for IP
addresses or single labels such as `localhost`; the validator warns about these, and `POST /config/validate` and
`switchboard validate` report them). `Acme.Enable` must be on for `Acme` names; the internal CA must be on for
`Internal` names.

| `Certificates` setting | Default | Notes |
|---|---|---|
| `HostNames` | `[]` | At most 1,000: names, wildcards, IP addresses |
| `Issuer` | `Acme` | `Acme` or `Internal`, for names no rule matches |
| `IssuerRules` | `[]` | `{ "Pattern", "Issuer" }`, first match wins |
| `MaxCertificates` | `0` | Most certificates stored (0 is no limit); the least recently used on-demand certificate is evicted first |
| `CheckIntervalSeconds` | `300` | 10 to 86400; renewal check and reload of certificates other instances stored |
| `OnDemand` | off | [On-demand TLS](#on-demand-tls) |
| `InternalCa` | off | [Internal CA](#internal-ca) |

Changes to `Certificates` take effect after a restart.

## On-demand TLS

On-demand TLS issues a certificate during the first handshake for a name, while the client waits (up to
`HandshakeTimeoutMs`, 10 seconds by default). It is how a SaaS serves customer domains: the customer points a
CNAME at you, and the first visit gets a certificate.

Never turn it on without a gate: anyone can send any name, and each would cost an issuance. Switchboard refuses
to issue publicly without one: with no `AllowedNames`, no `AskUrl`, and no host hook, only names an issuer rule
sends to the internal CA are issued, and the validator warns (`OnDemandTlsWithoutGate`).

```json
{
  "Acme": {
    "Enable": true,
    "AcceptTermsOfService": true,
    "Email": "ops@example.com",
    "HostNames": [ "app.example.com" ]
  },
  "Certificates": {
    "Issuer": "Acme",
    "MaxCertificates": 10000,
    "OnDemand": {
      "Enable": true,
      "AskUrl": "http://tenants.internal:8080/tls/allowed",
      "AskTimeoutMs": 2000,
      "MaxIssuancesPerMinute": 10,
      "MaxConcurrentIssuances": 2
    }
  }
}
```

**The ask URL contract.** Before issuing, Switchboard sends `GET {AskUrl}?domain={name}` (`&domain=` when the URL
already has a query). A `200` allows the name; any other status, a timeout (`AskTimeoutMs`), or an error refuses
it. Answer from your customer table: is this domain registered and verified? Keep it fast and close.

**Gates combine.** `AllowedNames` (patterns, as in `IssuerRules`), the `AskUrl`, and the host hook
(`SwitchboardHostOptions.OnDemandTlsAllowed`, for embedding) must all allow a name. A name that already has a
stored certificate (issued by any instance) is served without asking.

**Limits.**

| `OnDemand` setting | Default | Notes |
|---|---|---|
| `Enable` | `false` | |
| `AskUrl` | none | `http` or `https` |
| `AskTimeoutMs` | `5000` | 100 to 60000 |
| `AllowedNames` | `[]` | Patterns; empty allows any name the other gates allow |
| `HandshakeTimeoutMs` | `10000` | 500 to 25000; past it the handshake gets the listener's own certificate and the issuance finishes in the background |
| `MaxIssuancesPerMinute` | `10` | 1 to 1000, per instance; over it the name waits for the next minute |
| `MaxConcurrentIssuances` | `2` | 1 to 64 |
| `RefusedCacheSeconds` | `300` | A refused name is not asked about again for this long |
| `FailureCacheSeconds` | `600` | A failed issuance is not retried for this long |

Concurrent handshakes for one new name share one issuance. Renewal of on-demand certificates follows the same
schedule as configured ones. With `MaxCertificates` set, the least recently used on-demand certificate is deleted
to make room; when only configured names are left, new names are refused.

**SaaS custom domains via CNAME.**

1. Your customer creates `shop.customer.com CNAME edge.yourapp.com` (with `edge.yourapp.com` resolving to your
   Switchboard instances).
2. You record `shop.customer.com` as verified in your database; your ask URL answers `200` for it.
3. The first HTTPS visit to `shop.customer.com` gets a certificate through HTTP-01 (port 80 must reach
   Switchboard through the CNAME). Route the requests with an endpoint whose `Hosts` match, or a catch-all endpoint.

With ACME, issuance takes a few seconds; the first handshake may time out on slow validations, and the next
succeeds. With the internal CA it takes milliseconds.

## Internal CA

The internal CA issues certificates for names no public CA will: `localhost`, internal names, IP addresses. Its
root is created once (P-384, 10 years by default) and stored in the database, encrypted; it signs an
intermediate (P-256, a year, renewed automatically), which signs short-lived server certificates (30 days, renewed
with a third left). Every instance on the database uses the same root, so clients trust it once.

Local development:

```json
{
  "Listeners": {
    "Http": [ { "Id": "https", "Hostname": "*", "Port": 8443, "Ssl": { "Enable": true } } ]
  },
  "Certificates": {
    "Issuer": "Internal",
    "HostNames": [ "localhost", "app.localtest.me", "*.localtest.me" ],
    "InternalCa": { "Enable": true }
  }
}
```

`*.localtest.me` resolves to `127.0.0.1` in public DNS, which makes it handy for testing many names locally. With
`OnDemand.Enable` and an issuer rule sending `*.localtest.me` to `Internal`, any new name under it gets a
certificate on its first handshake.

Internal names on a network, limited with name constraints:

```json
{
  "Certificates": {
    "Issuer": "Internal",
    "HostNames": [ "grafana.corp.internal", "10.20.0.15" ],
    "InternalCa": {
      "Enable": true,
      "Name": "Example Corp Internal CA",
      "PermittedNames": [ "corp.internal", "10.20.0.0/16" ]
    }
  }
}
```

`PermittedNames` become critical name constraints on the intermediate: clients refuse any certificate from it
for a name outside them, so a leak of the intermediate key cannot be used for `bank.example`. DNS entries cover
the name and everything below it; IP entries are addresses or CIDR blocks. When only DNS entries are listed, IP
addresses are unconstrained, and the other way round.

| `InternalCa` setting | Default | Notes |
|---|---|---|
| `Enable` | `false` | |
| `Name` | `Switchboard Internal CA` | Common name prefix, at most 60 characters |
| `RootValidityDays` | `3650` | 365 to 36500; used when the root is created |
| `IntermediateValidityDays` | `365` | 7 to 3650 |
| `LeafValidityDays` | `30` | 1 to 397 |
| `PermittedNames` | `[]` | Name constraints; empty for none |

### Download the root

```sh
curl -fsS -H "Authorization: Bearer $TOKEN" -o switchboard-root-ca.pem http://localhost:9000/_sb/v1.0/tls/root-ca
openssl x509 -in switchboard-root-ca.pem -noout -subject -fingerprint -sha256
```

Compare the fingerprint with `InternalCa.RootSha256` in `GET /_sb/v1.0/tls`. The dashboard's **Certificates** page
has a **Download root CA** button. The file has no key.

### Trust the root

Only trust a root on machines that should trust everything it issues.

- **macOS** (system keychain, used by Safari, Chrome, curl, and .NET):

  ```sh
  sudo security add-trusted-cert -d -r trustRoot -k /Library/Keychains/System.keychain switchboard-root-ca.pem
  ```

  Remove it with `sudo security delete-certificate -c "Switchboard Internal CA" /Library/Keychains/System.keychain`.
- **Windows** (Edge, Chrome, .NET), in an elevated prompt:

  ```bat
  certutil -addstore -f Root switchboard-root-ca.pem
  ```

  For the current user only: `certutil -user -addstore Root switchboard-root-ca.pem`.
- **Linux**, Debian and Ubuntu:

  ```sh
  sudo cp switchboard-root-ca.pem /usr/local/share/ca-certificates/switchboard-root-ca.crt
  sudo update-ca-certificates
  ```

  Fedora, RHEL, and Amazon Linux: copy to `/etc/pki/ca-trust/source/anchors/` and run `sudo update-ca-trust`.
- **Firefox** keeps its own store: Settings, Privacy & Security, Certificates, **View Certificates**,
  **Authorities**, **Import**, and tick "Trust this CA to identify websites". On Windows and macOS, setting
  `security.enterprise_roots.enabled` to `true` in `about:config` makes it use the system store.
- **curl**: `curl --cacert switchboard-root-ca.pem https://localhost:8443/`, or `CURL_CA_BUNDLE`.
- **Node.js**: `NODE_EXTRA_CA_CERTS=/path/to/switchboard-root-ca.pem node app.js` (read at startup).
- **.NET**: trusts the system store (after the steps above). To trust only this root in one client:

  ```csharp
  X509Certificate2 root = X509Certificate2.CreateFromPem(File.ReadAllText("switchboard-root-ca.pem"));
  SocketsHttpHandler handler = new SocketsHttpHandler();
  handler.SslOptions.CertificateChainPolicy = new X509ChainPolicy
  {
      TrustMode = X509ChainTrustMode.CustomRootTrust,
      CustomTrustStore = { root },
      RevocationMode = X509RevocationMode.NoCheck
  };
  HttpClient client = new HttpClient(handler);
  ```
- **Docker containers**: mount the file and run the distribution's step above in the image, or set the
  variable your runtime reads (`NODE_EXTRA_CA_CERTS`, `SSL_CERT_FILE`, `REQUESTS_CA_BUNDLE` for Python requests).

The root never changes unless the database is reset (its record is `internal-ca:root` in `acme_records`);
`RootValidityDays` applies only when it is created.

## Bring your own certificate

A listener with its own PKCS#12 file serves it, as before:

```json
{
  "Listeners": {
    "Http": [
      {
        "Id": "https",
        "Hostname": "*",
        "Port": 443,
        "Ssl": {
          "Enable": true,
          "PfxCertificateFile": "./certs/www.example.com.pfx",
          "PfxCertificatePassword": "change-me"
        }
      }
    ]
  }
}
```

Include the intermediates in the file (a full chain) so clients that trust only the root can validate it.
The password is masked in `GET /settings`. With `Certificates` in use, the file becomes the listener's fallback:
names with their own stored certificate get those, and everything else gets the file. `Acme` leaves listeners
with a `PfxCertificateFile` alone. Replacing the file needs a restart.

## Renewal and ARI

- **Internal CA** certificates are renewed when a third of their lifetime is left (10 days for 30-day
  certificates); the intermediate likewise.
- **ACME** certificates are renewed `Acme.RenewBeforeDays` (30) before expiry, or with a third of their lifetime
  left if that is sooner. With `"UseRenewalInfo": true` the ACME service's suggested window is used (ACME Renewal
  Information, RFC 9773): Switchboard renews at a random time in the window and names the certificate it replaces.
  A window in the past means "replace now" (for example a revocation), and renewal starts at once.
- The check runs every `Certificates.CheckIntervalSeconds` (5 minutes) for per-name certificates and every
  `Acme.CheckIntervalSeconds` (12 hours) for the `Acme` certificate. A failed renewal is retried after
  `Acme.RetryAfterFailureSeconds` (at least a minute) and the current certificate keeps being served until it
  expires; `LastError` on the record says why.
- New certificates are used by new connections at once, without a restart.
- Renew one now from the dashboard or with `POST /_sb/v1.0/tls/certificates/{name}/renew`; renew the `Acme`
  certificate with `POST /_sb/v1.0/acme/renew`.

## Several instances

Instances that share one database share certificates. A certificate one instance issues (configured or on
demand) is served by the others: they look in the database before issuing, and reload what changed every
`CheckIntervalSeconds`. The internal CA root is created by the first instance and used by all. Give every instance
the same `Management.SecretEncryptionKey`, or they cannot read each other's keys.

Rate limits (`MaxIssuancesPerMinute`, `MaxConcurrentIssuances`) are per instance. Two instances can both issue a
certificate for a brand-new name at the same moment; the later one is stored and both are valid.

## Dashboard

- **Certificates** page: status (selections, on-demand counters, the internal CA's root fingerprint and expiry,
  names still pending), **Download root CA**, and the stored certificates with search, issuer and source
  filters, and paging (thousands of names are fine). Administrators can **Renew** or **Delete** a certificate.
- **Settings** page: **Certificates** (host names, issuer and rules, limits, on-demand TLS, internal CA; restart
  required) next to **Automatic TLS (ACME)** and **Automatic TLS certificate**.

## Management API

| Route | Purpose |
|---|---|
| `GET /_sb/v1.0/tls` | Status: selections, pending names, on-demand counters, internal CA |
| `GET /_sb/v1.0/tls/root-ca` | Internal root CA (PEM) |
| `GET /_sb/v1.0/tls/certificates`, `POST .../enumerate` | Stored certificates, paged; `search`, `issuer`, `source` |
| `GET /_sb/v1.0/tls/certificates/{name}` | One certificate (URL-encode wildcards: `%2A.example.com`) |
| `POST /_sb/v1.0/tls/certificates/{name}/renew` | Renew now (write access) |
| `DELETE /_sb/v1.0/tls/certificates/{name}` | Delete (write access) |
| `GET /_sb/v1.0/acme`, `POST /_sb/v1.0/acme/renew` | The `Acme` certificate |

Turning on the internal CA and on-demand TLS through the API (saved for the next start; then restart):

<!-- body: PUT /_sb/v1.0/settings -->
```json
{
  "Certificates": {
    "HostNames": [ "localhost", "app.localtest.me" ],
    "Issuer": "Internal",
    "IssuerRules": [ { "Pattern": "*.localtest.me", "Issuer": "Internal" } ],
    "OnDemand": { "Enable": true, "AllowedNames": [ "*.localtest.me" ] },
    "InternalCa": { "Enable": true, "PermittedNames": [ "localtest.me", "localhost" ] }
  }
}
```

Find on-demand certificates under a domain:

<!-- body: POST /_sb/v1.0/tls/certificates/enumerate -->
```json
{ "MaxResults": 100, "Ordering": "NameAscending", "Search": "customer.com", "Source": "OnDemand" }
```

Details and response bodies: [REST_API.md, Per-Name Certificates](REST_API.md#per-name-certificates-tls).

## Metrics

| Metric | Labels |
|---|---|
| `switchboard_tls_certificate_selections_total` | `result`: `exact`, `wildcard`, `on_demand`, `default` |
| `switchboard_tls_on_demand_total` | `result`: `issued`, `refused`, `negative_cache`, `rate_limited`, `failed`, `timeout`, `limit_reached` |
| `switchboard_tls_certificate_issuances_total` | `issuer` (`acme`, `internal`), `result` (`success`, `failure`) |
| `switchboard_acme_renewals_total`, `switchboard_acme_certificate_expiry_seconds` | The `Acme` certificate |

A rising `default` count on a listener that should serve per-name certificates means clients send names you do
not have certificates for.

## Troubleshooting

| Symptom | Likely cause and fix |
|---|---|
| `LastError` mentions `connection refused` or `timeout` for HTTP-01 | Port 80 does not reach Switchboard: check the firewall, the cloud security group, the container port mapping, and that the name resolves to this server (`dig +short name`). A CDN or proxy in front must pass `/.well-known/acme-challenge/` through |
| `unauthorized` / `Invalid response` for HTTP-01 | Another server answers on port 80 for the name (an old A record, IPv6 AAAA pointing elsewhere). Remove stale records |
| DNS-01 `NXDOMAIN` or `incorrect TXT record` | The provider wrote to the wrong zone (set `ZoneId`/`HostedZoneId`/`Zone`), the record had not propagated (raise `PropagationTimeoutSeconds`), or `_acme-challenge` is a CNAME you did not mean to follow |
| `rateLimited` from Let's Encrypt | Production limits (at the time of writing): 50 certificates per registered domain per week, 5 identical certificates per week, 300 new orders per account per 3 hours, 5 failed validations per name per hour. Use staging while testing; on-demand TLS needs a gate and `MaxIssuancesPerMinute` |
| `caa` error | A CAA record on the domain does not list the CA (`0 issue "letsencrypt.org"`). Add it, or remove the CAA record |
| Clients say the certificate is not yet valid, or ACME reports `badNonce`/`JWS` time errors | Clock skew. Enable NTP (`timedatectl set-ntp true`); internal-CA certificates are backdated five minutes, but not more |
| Clients get the wrong certificate | They do not send SNI (IP address in the URL), or no certificate matches: check `GET /tls` (`DefaultSelections`) and `openssl s_client -servername name` |
| On-demand names never issue | No gate allows them (`Refused` in `GET /tls`), the ask URL answers something other than `200`, or the name is in the refused cache (`RefusedCacheSeconds`) |
| `Address already in use` at startup | Another process holds the port (`lsof -i :443`, `ss -ltnp`). On Linux, ports below 1024 need root or `setcap cap_net_bind_service`; in Docker map 80/443 to unprivileged ports |
| Second instance cannot read certificates | Different `Management.SecretEncryptionKey` |
| `the stored certificate cannot be read` in the log, and a new certificate at every restart | `Management.SecretEncryptionKey` changed or could not be saved (read-only or replaced `sb.json`). Set it in the settings; see [Let's Encrypt with HTTP-01](#lets-encrypt-with-http-01) |
| Plain HTTP answers `400` instead of redirecting | A listener in `Listeners.Http` holds port 80, so the redirecting challenge listener is not started. Remove it, or give it an endpoint |
| HTTP-01 times out with Docker Desktop for Mac, although `http://127.0.0.1` works | Test the Mac's LAN address (`curl http://192.168.x.x/`). If ports 80 and 443 reset there, publish high ports and forward the router to them, or run Switchboard outside Docker |
| Browser trusts curl but not Firefox | Firefox's own store; see [Trust the root](#trust-the-root) |

Logs: certificate events are logged under `[CertificateManager]` and `[AcmeCertificateService]`; set
`Logging.MinimumSeverity` to `0` for each selection and gate decision.

## Local testing

`Docker/tls-local/` runs every path on one machine with nothing public: Pebble (Let's Encrypt's test server) for
HTTP-01 and DNS-01 with a wildcard, `pebble-challtestsrv` for DNS, a small ask-URL service for on-demand TLS, and
the internal CA for `*.localtest.me` and `localhost`. Its [README](../Docker/tls-local/README.md) has the commands.
