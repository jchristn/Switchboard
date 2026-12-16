# Running Switchboard with high availability

One Switchboard process is a single point of failure for everything behind it. Restart it to apply a setting,
patch its host, or lose the VM, and every origin it fronts goes dark at once. This guide covers running two or
more Switchboard instances so that clients keep working when one of them goes away.

Several instances need to agree about configuration, and Switchboard mostly handles that for you when they
share a database. Clients also need one address that keeps working when an instance disappears, and that part
is outside Switchboard: you put a floating IP managed by keepalived, a Kubernetes Service, or a cloud load
balancer in front of it.

This guide describes v7.6.0. The parts that v6 did not have are the shared state store (`SharedState`), the
management listener on its own port, readiness and graceful shutdown, instance and origin draining, origins
expanded from DNS, and the refresh of settings-file resources at every start. The upgrade guide,
[V6_TO_V7_MIGRATION.md](V6_TO_V7_MIGRATION.md), covers moving an existing deployment.

## Several instances on one database

Point every instance at the same PostgreSQL database. SQLite is a file on one machine, so it can serve several
processes on that machine at most, and it offers no protection against losing the machine. For more than one
host, use PostgreSQL:

```json
"Database": {
  "Type": "Postgres",
  "Hostname": "db.internal",
  "Port": 5432,
  "DatabaseName": "switchboard",
  "Username": "switchboard",
  "Password": "use-a-real-password",
  "Ssl": true
}
```

The database becomes the component that has to stay up, so run it with its own failover: a managed service
(RDS, Cloud SQL, Azure Database for PostgreSQL) or something like Patroni. Switchboard keeps serving with the
configuration it last loaded when the database goes away. Each failed reload logs a warning, and the next
successful one picks up whatever changed in the meantime. Credential checks, request history writes, and the
management API read or write the database, so they fail until it returns.

### How configuration moves between instances

Every instance runs the same startup sequence. It creates the schema if needed, then synchronizes the origins,
endpoints (with their routes, mappings, and rewrites), TCP endpoints, and blocked headers from its settings file
into the database. It adds what is missing and updates a stored row that differs from the file, keeping the
row's GUID, its creation time, and an origin's drain state, and it logs a warning that names the fields that
changed (never their values). A row that an earlier version of the file defined and the file no longer does
stays in the database as an API-managed row, with a warning. The instance then loads the full configuration
from the database and starts serving.

After startup, a background task in each instance (`ConfigurationReloadService`) polls the database every 3
seconds, whether or not the management API is enabled on that instance. A change made through the management
API or the dashboard on any instance, whether a new endpoint, an edited origin, a TCP endpoint, a route, a
mapping, a URL rewrite, a blocked header, or an origin drain, reaches every other instance within about 3
seconds, with no restart and no message bus.

Objects defined in an instance's own `sb.json` are its baseline. The instance serves them exactly as its file
describes them and takes only the objects that are *not* in its file from the database. The management API
refuses to change or delete a settings-file origin, endpoint, TCP endpoint, or blocked header with `409`
(drain and undrain still work on settings-file origins), so edit the file and restart instead. The file is read
only at startup: the 3-second poll reads the database and never the file.

When several instances share a database, each one runs its own file, and the stored copy of a settings-file
resource is whatever the instance that started last wrote. If two instances define the same identifier
differently, each keeps serving its own version, the database shows the last starter's, and every restart
of either one rewrites the row (with the warning above). Instances that do not define the resource in their
file use the stored copy, so they follow whichever instance started last.

That decides how to organize configuration. Keep origins and endpoints in the database and manage them through
the API or dashboard, and keep each `sb.json` down to instance-level settings (database, logging, listeners,
secrets). If you prefer configuration in files, keep the files identical on every instance and change them all
together, restarting each instance after its file changes.

Global settings edited through the settings API (`PUT /_sb/v1.0/settings`) are written to the settings file of
the instance that received the request, not to the database. Apply them to each instance, or distribute
`sb.json` with your configuration management tool.

On a fresh database, start one instance first and let it finish before starting the rest. Creating the schema,
creating the default administrator, and importing the settings file are not coordinated between instances.

### What must match on every instance

A few values have to be identical everywhere, or traffic behaves differently depending on which instance a
client reaches.

`AffinityCookieSecret` signs the affinity cookies Switchboard issues. When it is not set, each process
makes up a random secret at startup, and a cookie issued by instance A is ignored by instance B. The client
then gets placed again and receives a new cookie, so it may land on a different origin. Switchboard logs a warning at
startup when affinity cookies are enabled and the secret is missing.

`Management.SecretEncryptionKey` encrypts stored credential tokens and the ACME account and certificate
keys in the database. An instance with a different key cannot decrypt what another instance stored, so
revealing a credential or loading the shared certificate fails on it. When the key is absent, Switchboard
generates one and writes it back to that instance's `sb.json`, so instances that each generate their own end up with
different keys.
Generate one key (`openssl rand -base64 32`) and set it everywhere.

The shared state store, configured in the `SharedState` section (`Memory`, `Redis`, or `PepperX`), holds state
that every instance needs to see: affinity learned from a response header, and rate limits with
`RateLimit.Scope: Shared`. Point every instance at the same Redis or PepperX (a PepperX node in Memory mode
works as well as Redis; see
[Choosing Redis or PepperX for shared state](CACHING.md#choosing-redis-or-pepperx-for-shared-state) for
`docker run` and Compose examples and when to pick which). With `Memory`, the default, each
instance keeps its own copy, which is right for a single instance and wrong for several.
`/_sb/v1.0/config/validate` warns when learned affinity is configured with the `Memory` store.

Two more belong on this list even though a mismatch only costs efficiency. Endpoints with response caching
should use the same `ResponseCache` store (Redis or PepperX) on every instance, or each instance fills and
serves its own cache. Listener definitions should match too, unless you mean for instances to serve
different ports. An endpoint bound to a listener that an instance lacks is inactive on that instance, and
`config/validate` reports it.

Renaming a listener needs the same care. `PUT /_sb/v1.0/settings` with `ListenerRenames` (see
[REST_API.md](REST_API.md#renaming-a-listener)) renames the listener in the settings file of the instance that
received the request (with the endpoints and TCP endpoints that file defines) and, in the shared database, in every
endpoint and TCP endpoint that names it. That instance's running listener answers to the new `Id` as well as the old
one until its next restart, so it keeps serving those endpoints; its Listeners page shows it under the new `Id` with
"Renamed from" the old one. The other instances still run a listener with the old `Id`, so from their next reload
the renamed endpoints are inactive on them. Send the same request to each of them (the database has nothing left
to rename, their listener starts answering to the new `Id` at once, and their own settings files are renamed too),
or rename the listener (and the endpoints in the file that name it) in their settings files and restart them. Request history, telemetry, and analytics report the old `Id` on each instance
until it restarts.

### What stays per instance

Some state is local to each process by design. It explains most cases where two instances treat the same
client differently.

| State | Per instance | Notes |
|---|---|---|
| Rate limit buckets | Yes, unless `RateLimit.Scope` is `Shared` | With per-instance limits, N instances allow up to N times the configured rate in total. |
| Active health checks and their history | Yes | Each instance probes every origin itself. Instances can briefly disagree about an origin that is flapping. |
| Passive ejection | Yes | An origin ejected by A for returning 5xx may still get traffic from B until B sees the errors too. |
| Open connections, in-flight requests, WebSockets | Yes | Lost with the instance. Clients reconnect through the shared address. |
| Dashboard sign-in sessions | Yes | Held in memory. Point the dashboard at one instance; see below. |
| Instance drain (`POST /instance/drain`) | Yes | In memory; a restart starts ready again. |
| Drain of an origin instance expanded from DNS | Yes | Expanded instances are never stored; drain one on every Switchboard instance. |
| Listener rename aliases | Yes | Until that instance restarts; see above. |
| Script files and the `Scripting` section | Yes | Files on each instance. Every instance needs the same scripts under the same names. |
| In-memory response cache | Yes | Use a Redis or PepperX `ResponseCache` store to share it. |
| Learned affinity with the `Memory` store | Yes | Use a shared `SharedState` store (Redis or PepperX), or, in an embedding application, a shared store supplied by the host ([EMBEDDING.md](EMBEDDING.md#shared-state-from-the-host), 7.2.0). With a shared store, a session learned through one instance is routed to its origin by every instance. If the store fails, `Affinity.LearnedOnStoreFailure` `LocalFallback` keeps each instance routing the sessions it served itself, and `LearnedOnOriginUnavailable` `Keep` stops one instance's transient health view from removing an entry for all of them ([POLICIES.md](POLICIES.md#learned-affinity)). |
| Hooks registered by an embedding application | Yes | Code, not configuration: each process registers its own. Every instance that shares the database must register every handler key its endpoints and TCP endpoints name (decision handlers, WebSocket interceptors, and TCP session handlers), or the instance missing one answers that endpoint's requests, or its WebSocket upgrades, with 503, and resets that TCP endpoint's connections at accept. `POST /config/validate` on each instance reports a missing key as `HookHandlerNotRegistered` (v7.1.0; see [EMBEDDING.md](EMBEDDING.md#several-instances)). |

Sticky sessions based on a key (`StickySessionEnabled` with `Affinity.KeySource`) need no shared state at all.
The key is mapped to an origin with rendezvous hashing over the origin identifiers and weights, so every
instance makes the same choice as long as their views of origin health agree.

Request history, credentials, users, and ACME certificates live in the database and are shared. Any instance can
answer an HTTP-01 challenge that another instance requested, and an instance adopts a certificate that another
one renewed.

With DNS-01 (`Acme.ChallengeType` `Dns01`, 7.4.0) the challenge lives in DNS, which every instance sees, so no
listener has to answer it. Each instance adds its own TXT value beside any others at the same name and removes only
its own afterwards, so two instances renewing at once do not disturb each other (a wildcard and its base name share
a record name the same way). If an instance stops in the middle of an order, its value can stay in the zone; it is
harmless (the ACME service only looks for the value of a pending challenge) and can be deleted by hand. Every
instance needs the DNS provider's credentials, or the same `SwitchboardHostOptions.DnsProvider`.

With `Acme.UseRenewalInfo` (7.4.0) the ACME service's renewal window, the random time chosen in it, and when to ask
again are stored in the database: the first instance to ask stores them, the others read them, so the service is
asked once per `Retry-After` for the whole cluster and every instance treats the same time as due. As with
`RenewBeforeDays`, the first instance to renew stores the new certificate and the others adopt it at their next
check instead of ordering another. A window in the past (for example after a revocation) makes every instance
consider the certificate due at once; the one that orders first replaces it, and the others adopt the result.

The dashboard talks to one instance's management API (on its own port, 9000 by default). Because
sign-in sessions are per instance, a dashboard behind a round-robin balancer signs you out whenever a request
lands on a different instance. Give the dashboard a fixed instance, or put the management port behind
something with client affinity. Changes you make there still reach every instance through the database.

## Draining an instance before a restart

Switchboard has two health endpoints on every listener, gateway and management alike, and neither is
proxied or needs a token:

- **Liveness, `GET`/`HEAD /_sb/health`**: `200 OK` for as long as the process answers. Use it to decide whether
  to restart the process (the Docker `HEALTHCHECK` uses it).
- **Readiness, `GET`/`HEAD /_sb/ready`**: `200 Ready` when the instance wants traffic, `503` while it is
  starting, drained, or shutting down. The body names the state (`Starting`, `Drained`, `ShuttingDown`). Use it
  to decide whether to send traffic.

On SIGTERM (and `SwitchboardDaemon.StopAsync` when Switchboard is embedded), Switchboard drains itself:

1. Readiness turns `503` at once. Liveness stays `200`.
2. Every listener keeps serving for `Shutdown.ReadinessGraceMs` (default 0), long enough for the load balancer
   to see the `503` and stop sending new connections.
3. Every listener stops accepting connections.
4. Requests in flight, and connections of any registered drainable such as the TCP listeners, get up to
   `Shutdown.DrainTimeoutMs` (default 10000) to finish. Then the process exits. With
   `Shutdown.CloseWebSocketsAtDrainTimeout` (7.2.0, default false), WebSockets still open at that point are closed
   first (intercepted connections with `1001`, tunnels on both sides) and get up to 2 more seconds to end, so
   clients see a close rather than a dropped connection.

```json
"Shutdown": { "ReadinessGraceMs": 10000, "DrainTimeoutMs": 30000 }
```

Set `ReadinessGraceMs` to at least the load balancer's readiness interval times its failure threshold, and give
the process manager enough time for both values: `stop_grace_period` in Docker Compose (Docker's default is 10
seconds), `TimeoutStopSec` in systemd, `terminationGracePeriodSeconds` in Kubernetes. `Listeners.ShutdownTimeoutMs`
from early v7 builds is still read as `Shutdown.DrainTimeoutMs`, with a warning.

To take an instance out of rotation without stopping it, drain it through its management API:
`POST /_sb/v1.0/instance/drain` makes readiness answer `503` while the instance still serves every request it
receives, and `POST /_sb/v1.0/instance/undrain` restores it. `GET /_sb/v1.0/instance` reports the state. The
state is per instance and in memory, so a restart starts ready again.

A front end that cannot probe readiness still needs the drain done in front of Switchboard: stop sending new
connections to the instance, wait for the requests in flight to finish, then stop it.

How you stop the new connections depends on the front end, and the sections below show each one. With
keepalived, stop keepalived on the active host so the address moves. In Kubernetes, the pod leaves the Service
endpoints when it starts terminating, and a `preStop` delay gives that time to spread. With a cloud load
balancer, deregister the instance and wait out its deregistration delay. How long to wait is your longest
normal request. A minute covers most APIs, while long downloads, Server-Sent Events, and WebSockets may need
more or may simply have to reconnect.

Don't confuse this with draining an *origin*. `POST /_sb/v1.0/origins/{id}/drain` stops Switchboard from
sending new requests to one of your backends so you can restart that backend. Its state is stored in the
database, so one call drains the origin on every Switchboard instance within one reload interval.
`GET /_sb/v1.0/origins/{id}/drain` reports the requests still in flight, the open TCP connections and WebSockets,
and how long affinity pins are still honored, so a script can wait until the origin is idle before restarting the
backend ([LOAD_BALANCING.md](LOAD_BALANCING.md#rolling-restart) has a rolling-restart script). Since 7.2.0 the drain
call can carry one deadline (`{"DeadlineMs": 60000, "CloseWebSockets": true}`) that is stored with the drain, so
every Switchboard instance moves the pins, closes the TCP sessions, and closes the WebSockets on the origin at the
same moment, and the origin goes idle by then even with long-lived WebSockets
([LOAD_BALANCING.md](LOAD_BALANCING.md#one-deadline-for-everything)). The exception is an
instance of an origin expanded from DNS (`origin@address`, below): instances are never stored, so its drain
holds on the Switchboard instance that received the call only. With several Switchboard instances, drain it on
each.

An application that embeds Switchboard can do all of this without the management API, through
`SwitchboardDaemon.Origins` (7.1.0): `DrainAsync` (with `OriginDrainOptions` since 7.2.0), `UndrainAsync`,
`GetDrainStatusAsync`, and `WaitForIdleAsync`, which returns once nothing is in flight on the origin. The drain routes call the same methods, and a drain made in
process is stored like one made through the API, so the other instances on the database follow it. See
[EMBEDDING.md](EMBEDDING.md#origins-and-drain).

### Backends that scale: origins expanded from DNS

When a backend runs as several replicas behind one DNS name (a Docker Compose service with `--scale`, a
Kubernetes headless Service), set `"Connection": { "ExpandAddresses": true }` on the origin. On each DNS refresh
(`DnsRefreshSeconds`, default 300, so lower it, for example to 5), Switchboard keeps one instance per address,
named `<origin>@<address>`, each with its own health, ejection, drain state, and connections. A new address joins
in slow start once it passes its health checks, and an address that disappears is drained rather than cut.
`HealthFrom` between expanded origins pairs instances by address, so draining one surface's instance drains that
whole node. Every Switchboard instance resolves the name itself, so the instances agree without coordination. See
[LOAD_BALANCING.md](LOAD_BALANCING.md#origins-expanded-from-dns).

A container's address leaves Docker's DNS only once the container is stopping, so a plain scale-down gives
Switchboard nothing to drain: requests sent to the node while it stops fail, and only an endpoint with
`MaxRetries` set retries them on another node. To scale down with no failed attempts, drain the node's instance
first (on every Switchboard instance), wait until `GET /origins/{id}/drain` shows it idle, then scale down.

### Validated with PepperX

[`Docker/pepperx-ha/`](../Docker/pepperx-ha/README.md) runs two or more PepperX nodes (Durable mode) as one
scalable compose service behind Switchboard, with every PepperX surface on its own listener: REST, S3,
WebSockets, MCP over HTTP, MCP over TCP, and RESP. It was run on 2026-12-08 (PepperX v0.2.0):

- Smoke tests on every surface, including 1 GiB uploads checked by SHA-256.
- Stopping either node under load: 0 failed HTTP requests over about 5,600 operations each, and RESP and MCP over
  TCP clients reconnected through Switchboard.
- Rolling restart of every node through the drain API (`rolling-restart.sh`): 0 failed HTTP requests over about
  9,800.
- `docker compose up --scale node=3` with no Switchboard change: every origin listed three instances within 1 to 5
  seconds, all healthy within 6 seconds, and 0 failed HTTP requests over about 8,400 during the scale-up.
- Scaling back to two nodes: 0 failed HTTP requests over about 6,300 with a plain scale-down (4 attempts retried
  by `MaxRetries` 1), and 0 failed over about 7,800 with no retries when the node was drained first.

Open TCP connections on a node that stops are closed with it, and their clients reconnect to another node through
the same Switchboard port. The stack uses one Switchboard instance; with several, set `SharedState.Store` so they
share the MCP session affinity they learn, and drain expanded instances on each.

## Active and standby with a floating address

On hosts or VMs, the simplest setup is two Switchboard instances on two machines and one virtual IP that
clients use. keepalived runs on both machines and uses VRRP to decide which one holds the address. The active
machine answers traffic. The standby runs Switchboard too, warm: it has loaded the configuration, polls the
database, and health-checks the origins, so it can take over the moment the address arrives.

Both machines need to be on the same layer 2 network (or a cloud network that supports VRRP or a similar
address move). Bind Switchboard's listeners to `*`, not to a specific address, so the instance accepts traffic
for the virtual IP when it arrives. If you must bind to the virtual IP itself, set
`net.ipv4.ip_nonlocal_bind=1` on both hosts so the standby can start without owning the address.

keepalived learns whether Switchboard is up from a health script, which it runs every 2 seconds. Two
failures in a row put that machine into the FAULT state, which hands the address to its peer. Probe the
gateway listener that carries traffic, not just the management port, so a stuck gateway listener counts as
down:

```sh
#!/bin/sh
# /etc/keepalived/check_switchboard.sh
# Exit 0 when the local Switchboard is ready on the gateway port. /_sb/ready answers 503 once the
# instance is drained or shutting down, so POST /_sb/v1.0/instance/drain moves the address to the peer.
exec curl -fsS --max-time 2 -o /dev/null http://127.0.0.1:8000/_sb/ready
```

Make it executable (`chmod 755`) and owned by root, and create the `keepalived_script` user that runs it
(`useradd -r -s /sbin/nologin keepalived_script`). This is the reference `keepalived.conf` for the first
machine:

```conf
# /etc/keepalived/keepalived.conf on sb-1 (10.0.0.11)
global_defs {
    router_id sb-1
    enable_script_security
    script_user keepalived_script
}

vrrp_script chk_switchboard {
    script "/etc/keepalived/check_switchboard.sh"
    interval 2      # seconds between checks
    timeout 3       # a check that takes longer counts as failed
    fall 2          # failures before this node gives up the address
    rise 2          # successes before it may take the address again
}

vrrp_instance SWITCHBOARD {
    state BACKUP            # both nodes start as BACKUP; priority picks the master
    interface eth0
    virtual_router_id 51    # same on both nodes, unique on the network segment
    priority 150            # 100 on sb-2
    advert_int 1
    authentication {
        auth_type PASS
        auth_pass sbvrrp1   # same on both nodes, at most 8 characters
    }
    unicast_src_ip 10.0.0.11
    unicast_peer {
        10.0.0.12
    }
    virtual_ipaddress {
        10.0.0.10/24 dev eth0
    }
    track_script {
        chk_switchboard
    }
}
```

The second machine uses the same file with `router_id sb-2`, `priority 100`, `unicast_src_ip 10.0.0.12`, and
`10.0.0.11` as its peer. Unicast keeps VRRP working on networks that drop multicast, which includes most cloud
VPCs. Drop the `unicast_*` lines to use multicast instead.

With this configuration the address moves back to sb-1 when it recovers, which is a second brief interruption.
If you'd rather it stay where it is until the next failure, add `nopreempt` to both nodes. Both already start
as `BACKUP`, which `nopreempt` requires.

A failover takes about `fall × interval` seconds to detect (4 seconds here), plus a second or so for the
address to move and the network to learn the new MAC address. Connections that were open on the failed
instance are lost, and clients reconnect to the same address. To restart the active instance on purpose,
drain it first: stop keepalived on it (`systemctl stop keepalived`), wait for its requests in flight to
finish, restart Switchboard, then start keepalived again.

Active and standby leaves half the capacity idle. If you need both machines serving, run two VRRP instances
with two virtual IPs, each machine primary for one, and publish both addresses in DNS.

### Docker Compose cannot float an address

Docker Compose runs containers on one host, and a virtual IP that moves between hosts is a property of the
host network, not of a container. Two Switchboard containers in one Compose project share their host's fate,
so they protect you against a crashed process but not a lost machine. Compose has no way to move an address
between machines.

For a Compose deployment, pick one of these:

- Two entry ports: run two Switchboard containers on one host, publish them on different ports (8000 and
  8001, say), and let whatever sits in front, such as a cloud load balancer or a client that knows both
  addresses, fail over between them. That covers process crashes and rolling restarts.
- DNS with health checks: run Compose on two hosts against the same PostgreSQL, and publish both hosts
  under one name with a DNS service that health-checks `/_sb/ready` and withdraws failed records
  (Route 53 failover or multivalue answers, Cloudflare load balancing, NS1, and so on). Failover takes as long
  as the record TTL plus the check interval, so keep the TTL short.
- keepalived on the hosts: run keepalived on each Docker host, as in the previous section, with Switchboard
  in a container that publishes its ports on the host.

## TCP listeners behind a Layer 4 balancer

An L4 balancer in front of TCP listeners (AWS NLB, HAProxy in TCP mode, a second Switchboard tier) hides the
client: every connection arrives from the balancer's address. Have the balancer send the PROXY protocol v2 header
and set the listener to read it:

```json
{ "Id": "resp", "Port": 6379, "AcceptProxyProtocol": "V2", "TrustedProxies": [ "10.0.1.0/24" ] }
```

From then on the IP filter, TCP session history, analytics, and the PROXY v2 header Switchboard sends to origins
all use the client the header named, and the balancer shows up in session history as `PeerAddress`. With `V2`, a
connection from an address outside `TrustedProxies`, or one that does not start with a valid header within
`ProxyHeaderTimeoutMs`, is closed and recorded as `ProxyProtocolRejected`, so turn it on at the balancer and at
Switchboard together. `V2Optional` accepts both kinds of connection while you switch the balancer over; it costs
server-first protocols a wait of `ProxyHeaderTimeoutMs` on connections without a header. The README section
[Behind a load balancer](../README.md#behind-a-load-balancer-inbound-proxy-protocol) has the details.

A few things to settle for a multi-instance deployment:

- The listener settings live in each instance's settings file and need a restart, like every listener setting.
  Give every instance behind the same balancer the same `AcceptProxyProtocol` and `TrustedProxies`, or the
  instances will disagree about who the client is.
- `TrustedProxies` lists the balancer's own source addresses. For an NLB with client IP preservation turned off
  that is the subnet of its nodes; for HAProxy, the hosts it runs on. Anything in the list can claim any client
  address, so keep it narrow.
- Let the balancer's health checks send the header too where it can (HAProxy `check-send-proxy`). A plain TCP
  check against a `V2` listener still succeeds, because the connect is all it needs, but each one is recorded as a
  rejected session. Switchboard's own TCP health checks against another
  Switchboard tier behave the same way.
- For two Switchboard tiers, set the edge's TCP endpoint to `ProxyProtocol` `V2` and the inner tier's listener to
  `AcceptProxyProtocol` `V2` with the edge instances in `TrustedProxies`. The origin behind the inner tier then sees
  the original client's address and port.

## Kubernetes

In Kubernetes, a Service in front of several replicas provides the shared address. Run Switchboard as a
Deployment with two or more replicas, all pointing at the same PostgreSQL, and mount the shared `sb.json` from a
Secret. Set `Management.SecretEncryptionKey` in it explicitly, because a Secret mount is read-only and
Switchboard cannot write a generated key back.

```yaml
apiVersion: apps/v1
kind: Deployment
metadata:
  name: switchboard
spec:
  replicas: 3
  selector:
    matchLabels:
      app: switchboard
  template:
    metadata:
      labels:
        app: switchboard
    spec:
      terminationGracePeriodSeconds: 75
      containers:
        - name: switchboard
          image: jchristn77/switchboard:v7.6.0
          ports:
            - name: http
              containerPort: 8000
            - name: management
              containerPort: 9000
          volumeMounts:
            - name: config
              mountPath: /app/sb.json
              subPath: sb.json
          readinessProbe:
            httpGet:
              path: /_sb/ready
              port: http
            periodSeconds: 5
            failureThreshold: 2
          livenessProbe:
            httpGet:
              path: /_sb/health
              port: http
            periodSeconds: 10
            failureThreshold: 3
          lifecycle:
            preStop:
              sleep:
                seconds: 15
      volumes:
        - name: config
          secret:
            secretName: switchboard-config
---
apiVersion: v1
kind: Service
metadata:
  name: switchboard
spec:
  selector:
    app: switchboard
  ports:
    - name: http
      port: 80
      targetPort: http
```

On a fresh database, start with `replicas: 1`, wait until the pod is ready, then scale to 3.

Readiness uses `/_sb/ready` and liveness `/_sb/health`, both on the gateway port. A pod is ready once
Switchboard has started, and it stops being ready the moment it is drained or gets SIGTERM. Readiness does not
check the database, which is deliberate:
a database outage should not pull every replica out of the Service at once, since they keep serving the
configuration they have.

The `preStop` sleep covers the gap between the pod leaving the Service endpoints and kube-proxy or an ingress
controller noticing, a few seconds in which new connections still arrive. The 15-second sleep keeps Switchboard
serving during that window. Only then does the container get SIGTERM, after which Switchboard stops accepting
and gives the requests in flight `Shutdown.DrainTimeoutMs` to finish. Instead of the sleep you can set
`Shutdown.ReadinessGraceMs` to the same value. `terminationGracePeriodSeconds` has to cover the sleep (or the
grace period) plus `Shutdown.DrainTimeoutMs`. The `sleep` action needs Kubernetes 1.30 or later. On older
clusters use `exec` with `command: ["sleep", "15"]`.

Expose the management port with a separate Service. For the dashboard, either set
`sessionAffinity: ClientIP` on that Service or reach one pod with `kubectl port-forward`, because dashboard
sessions are per pod. A PodDisruptionBudget with `minAvailable: 1` and pod anti-affinity across nodes are
worth adding too, so that node maintenance never takes every replica at once.

## Checklist

Before calling a deployment highly available, check that:

- every instance points at the same PostgreSQL, and that database has its own failover;
- `AffinityCookieSecret` and `Management.SecretEncryptionKey` are set, and identical everywhere;
- `SharedState` and `ResponseCache` point at the same Redis or PepperX on every instance, if you use
  learned affinity, shared rate limits, or caching;
- origins and endpoints live in the database, or the settings files are identical (and each instance restarted
  after its file changed);
- listener definitions match, and a listener renamed on one instance is renamed on every instance;
- TCP listeners behind an L4 balancer read its PROXY v2 header (`AcceptProxyProtocol`), with only the balancer's
  addresses in `TrustedProxies`, on every instance;
- something in front of Switchboard owns the client-facing address, and it health-checks `/_sb/ready` (or
  `/_sb/health` if it cannot tell readiness from liveness);
- restarts drain first: `Shutdown.ReadinessGraceMs` covers the front end's probe interval, or you take the
  instance out of the front end (`POST /_sb/v1.0/instance/drain`), wait, then stop it;
- backends that scale use `ExpandAddresses` with a short `DnsRefreshSeconds`, and are drained before they are
  scaled down.

Then stop the active instance under load and watch what clients see: how many requests fail, for how long,
and whether long-lived connections come back on their own.
