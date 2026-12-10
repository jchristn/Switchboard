# Switchboard improvements: release packaging, Content-Type on empty requests, and TCP stream allocations

Status: **Done** (2026-12-09), released as **v7.2.2**. SB-9: `scripts/pack-release.sh` and `.bat`,
`scripts/check-package.py`, `scripts/package-api-markers.json`, and the CI `package` job (SB-9.4 is a documented
manual step in `docs/CONTRIBUTING.md`, Releasing, rather than a polling script). SB-10: implemented for any content
header, not only `Content-Type` (`V72Int_EmptyBodyHeaders`). SB-11: option A, pooled method builders
(`V72Int_TcpStreamAllocation`; 0 bytes per waiting read or write in Release, about 180 before).

**Origin.** Found while embedding Switchboard in a multi-tenant gateway; every item below is a general Switchboard
issue, and the only consumer-specific notes are in the clearly separated [appendix](#appendix-consumer-notes).

Source read: `~/Code/Switchboard` at `main`, commit `bcdbab4` (the 7.2.1 version bump). That commit changes only
`Constants.SoftwareVersion` and the `.csproj` `Version` and `PackageReleaseNotes`, so every line number below is the
same in 7.2.0 (`c421a12`).

## Contents

- [How to use this plan](#how-to-use-this-plan)
- [Summary](#summary)
- [Suggested order of work](#suggested-order-of-work)
- [Conventions every item follows](#conventions-every-item-follows)
- [SB-9. Release packaging: a package must contain the assembly it names](#sb-9-release-packaging-a-package-must-contain-the-assembly-it-names)
- [SB-10. Content-Type dropped on requests with no body](#sb-10-content-type-dropped-on-requests-with-no-body)
- [SB-11. TcpSocketStream allocates on every read or write that has to wait](#sb-11-tcpsocketstream-allocates-on-every-read-or-write-that-has-to-wait)
- [Version](#version)
- [Appendix: consumer notes](#appendix-consumer-notes)

## How to use this plan

- Work on a feature branch off `main` in `~/Code/Switchboard`, one commit per item (or per sub-item when an item is
  large), ending each commit message with the attribution lines the session requires.
- Follow `src/CLAUDE.md`: Touchstone suites in `src/Test.Shared/Suites/`, registered in
  `src/Test.Shared/SwitchboardSuites.cs` (network-free suites also in the `--unit` list, lines 223 to 258), run
  through `dotnet run --project Test.Automated`, `dotnet test Test.Xunit`, and `dotnet test Test.Nunit`, on SQLite
  and on PostgreSQL (`--provider postgresql`).
- The `Compat` suite (`Suites/CompatSuites.cs`) must pass unchanged after every item. No item may change a Compat
  golden. If an item seems to need one, stop and ask the maintainer. (Every Compat request that sends
  `Content-Type` also sends a body, for example `CompatSuites.cs:154-197` and `:541`, so SB-10 is not expected to
  touch a golden; confirm by running the suite.)
- New suites keep the 7.2 prefix, `V72Unit_` and `V72Int_`, in files named `V72<Area>Suites.cs`, mirroring the
  existing `V72*` files (for example `V72DotSegmentsSuites.cs`).
- Docs to update are listed per item. `docs/EMBEDDING.md` quotes `src/SampleGateway` between guide markers;
  `scripts/check-embedding-guide.py` fails CI when a quoted block and its region differ.
- Add each item to `CHANGELOG.md` under a new `[Unreleased]` heading above `### Changes in v7.2.0` (line 7). Do not
  rename it to a version until the bump is approved.
- No em-dashes or en-dashes in code comments, scripts, docs, or the changelog. Use `127.0.0.1` in examples and
  scripts, never a host name for the loopback address.

## Summary

| ID | Item | Priority | Affects every user | Size |
|---|---|---|---|---|
| SB-9 | Release packaging: fresh Release build before packing, a pack-time check, a post-publish check; 7.2.1 republish | P0 | Yes (the 7.2.0 package shipped 7.1.0 code) | S |
| SB-10 | Forward `Content-Type` (and other content headers) on requests whose body is empty | P1 | Yes (any proxied request with a content header and no body) | XS |
| SB-11 | `TcpSocketStream.ReadAsync` and `WriteAsync`: no allocation per operation that waits | P2 | TCP proxy and TCP session handler users | S |

## Suggested order of work

1. **SB-9** first. A release process that can ship the wrong assembly makes every other fix unreliable to deliver.
   SB-9.1 (the 7.2.1 republish) is already done and verified (see SB-9); the rest is process.
2. **SB-10**. Small, independent, a correctness fix.
3. **SB-11**. Independent of SB-10; measure before and after.

SB-10 and SB-11 touch different files (`Services/GatewayService.cs` and `Tcp/TcpSocketStream.cs`) and can run in
parallel worktrees. Ship both through the SB-9 process.

## Conventions every item follows

- **Behavior.** SB-10 changes default behavior, deliberately: a header the client sent and Switchboard dropped
  now reaches the origin. It is a fix, not an option; there is no setting to restore the drop. SB-11 changes no
  observable behavior.
- **No new public API.** None of the three items adds or changes a public member. `TcpSocketStream` is `internal`
  (`src/Switchboard.Core/Tcp/TcpSocketStream.cs:21`).
- **Tests prove the old behavior first.** Each fix commit is preceded (or accompanied) by a test that fails on the
  unfixed code; say so in the commit message, with the failing output.

---

## SB-9. Release packaging: a package must contain the assembly it names

Priority P0.

### Problem and evidence

The published `SwitchboardApplicationProxy` 7.2.0 package on nuget.org contains the 7.1.0 `Switchboard.Core.dll`.
Verified on 2026-12-09 by downloading both packages from
`https://api.nuget.org/v3-flatcontainer/switchboardapplicationproxy/<version>/switchboardapplicationproxy.<version>.nupkg`:

| Package | `lib/net10.0/Switchboard.Core.dll` SHA-1 | Assembly and file version | Informational version | Entry time in the zip |
|---|---|---|---|---|
| 7.1.0 | `f55ed1778d5ff0ac5ee94de26debd18f13d52cf7` | 7.1.0.0 | `7.1.0+47cda8f` | dll 14:41, nuspec 06:41 |
| 7.2.0 | `f55ed1778d5ff0ac5ee94de26debd18f13d52cf7` | 7.1.0.0 | `7.1.0+47cda8f` | dll 14:41, nuspec 17:07 |
| 7.2.1 | `7b99bc153abef78d08e40046e2fb5ccf749a1001` | 7.2.1.0 | `7.2.1+51aa501` | dll and nuspec at the 7.2.1 build |

- The 7.2.0 nuspec says `<version>7.2.0</version>` and carries the 7.2.0 release notes, but its assembly, its
  `Switchboard.Core.xml` (none of `ByContentType`, `OriginDrainOptions`), and its symbol package
  (`Switchboard.Core.pdb`, same SHA-1 `9ddaf4fb...` as in 7.1.0's `.snupkg`) are all 7.1.0's.
- The nuspec was written at 17:07, after the 7.2.0 version commit (`c421a12`, 16:30), while the binaries date from
  14:41, before it. That is the signature of `dotnet pack -c Release --no-build` run over a `bin/Release` left from
  an earlier build: pack evaluates the project (so the package version and notes are current) and takes the
  binaries as found.
- `src/Switchboard.Core/Switchboard.Core.csproj`:
  - line 5 `Version` and line 8 `PackageReleaseNotes` are the only inputs to the package's identity;
  - line 11 `GeneratePackageOnBuild` is true, so every Release build also drops a `.nupkg` and `.snupkg` into
    `bin/Release/`, next to packages from earlier versions, and a stale or mismatched package can be uploaded from
    there by hand;
  - lines 12 and 13 produce the `.snupkg`, which needs the same check;
  - line 30 sets `ContinuousIntegrationBuild` only when `CI` is `true`; a local release build is not a CI build.
- `src/CLAUDE.md:95-98` documents packing as one command with no clean step and no check. `docs/CONTRIBUTING.md`
  has no release section. `.github/workflows/tests.yaml` builds Debug only (lines 31 and 152) and never packs.
  `build-all.sh` and `build-server.sh` build only the Docker images, from source with
  `/p:GeneratePackageOnBuild=false` (`src/Switchboard.Server/Dockerfile:24` and `:33`), so the `v7.2.0` images were
  not affected; only the NuGet package was.
- The 7.2.1 package was built from a working tree whose `HEAD` was `51aa501`, before the version bump was committed
  as `bcdbab4` (its informational version names `51aa501`). The contents are right, but the package cannot be
  traced to the commit that names its version, and neither `v7.2.0` nor `v7.2.1` is tagged (the newest tag is
  `v7.1.0`).
- `CHANGELOG.md` has no 7.2.1 entry (line 7 is `### Changes in v7.2.0`), and nuget.org lists 7.2.0 with no
  deprecation, so a user can still install a "7.2.0" that lacks every 7.2.0 API.

Reproduction a test can encode (this is what the check script in SB-9.3 does): build Release at version A; change
`Version` to B; run `dotnet pack -c Release --no-build -o <dir>`; the resulting `<id>.B.nupkg` contains an assembly
whose `AssemblyVersion` is `A.0`.

### Proposed change

**SB-9.1. Publish 7.2.1 with the 7.2.0 code. Needs the maintainer's approval. Already done; verify only.**

nuget.org lists 7.2.1 (published 2026-12-10 UTC) and its assembly is `7.2.1.0`, matches a local Release build
(`src/Switchboard.Core/bin/Release/net10.0/Switchboard.Core.dll`, SHA-1 `7b99bc15...`), and its XML documentation
contains the 7.2.0 API (`ByContentType`, `OriginDrainOptions`). The implementer does not republish. Remaining
release hygiene, each needing the maintainer's approval:

- Deprecate 7.2.0 on nuget.org (reason "Critical bugs", alternate package 7.2.1, message "The 7.2.0 package
  contains the 7.1.0 assembly; use 7.2.1."). Deprecation is reversible; unlisting is not recommended, because
  existing lock files that name 7.2.0 would still restore it while new users get a warning either way.
- Tag `v7.2.0` at `c421a12` (or the merge the maintainer considers the release) and `v7.2.1` at `bcdbab4`, and
  create the GitHub release for 7.2.1 stating that it is a republish.
- Add `### Changes in v7.2.1` to `CHANGELOG.md` above line 7: "Republishes v7.2.0. The 7.2.0 NuGet package
  contained the 7.1.0 assembly (and symbols); 7.2.1 contains the 7.2.0 code. No code changes. Docker images
  `v7.2.0` were built from source and are correct." Mention in `README.md` "New in v7.2.0" that the package
  version to install is 7.2.1 or later.

**SB-9.2. A release pack script that always builds fresh.**

New `scripts/pack-release.sh` (and `scripts/pack-release.bat`, as the repository pairs every script). Steps, failing
at the first problem:

1. Refuse to run unless `git status --porcelain` is empty, `HEAD` is the commit to release, and (optional flag)
   `HEAD` is tagged `v<Version>`.
2. Read `Version` from `Switchboard.Core.csproj` and `SoftwareVersion` from `src/Switchboard.Core/Constants.cs:15`;
   fail unless they are equal.
3. Delete `src/Switchboard.Core/bin/Release` and `src/Switchboard.Core/obj/Release`.
4. `dotnet pack src/Switchboard.Core/Switchboard.Core.csproj -c Release -p:ContinuousIntegrationBuild=true
   -o artifacts/nuget/<Version>` (never `--no-build`; pack builds first). Output goes to a new directory, never to
   `bin/Release`, so a stale package cannot be picked up.
5. Run the check script (SB-9.3) on the `.nupkg` and `.snupkg`.
6. After the build, fail if `git status --porcelain` shows tracked changes other than the generated
   `src/*/*.xml` documentation files (they are tracked and rewritten by every build; a difference there means the
   committed XML is stale and should be committed before release).
7. Print the SHA-256 of every file in the package and the exact `dotnet nuget push` commands. Pushing stays a
   manual, approved step.

Add `artifacts/` to `.gitignore`.

Optional belt and braces in the project itself, so `--no-build` over stale output fails even outside the script: a
target in `Switchboard.Core.csproj` that runs before `GenerateNuspec`, reads the identity of the built assembly with
`GetAssemblyIdentity`, and raises `<Error>` when its version is not `$(VersionPrefix).0`. Because the project uses
`TargetFrameworks` (plural, line 10), `GenerateNuspec` runs in the outer build where `$(TargetPath)` is not set;
the target must build the path from `$(OutputPath)net10.0/$(AssemblyName).dll` or collect it per framework. Prove it
fires with the reproduction above before keeping it; drop it if it cannot be made reliable, since the script is the
primary guard.

**SB-9.3. A package check that fails the pack.**

New `scripts/check-package.py`, in the style of `scripts/check-api-docs.py` (docstring with sources of truth, exit
0 when the package is right, 1 when it is not, 2 on a usage error; standard library only). Arguments: the `.nupkg`
path, optional `.snupkg` path, optional `--expect-version`.

Checks:

- The nuspec `<version>` equals `--expect-version` (default: `Version` from the `.csproj`).
- `lib/net10.0/Switchboard.Core.dll`: `AssemblyVersion` and `FileVersion` equal `<version>.0`, and the
  informational version starts with `<version>+` followed by the full commit of `HEAD` when run from the
  repository. Python can read these without .NET: the Win32 version resource holds UTF-16 `FileVersion`,
  `ProductVersion` (the informational version), and `Assembly Version`, which is how the table above was produced.
- Public API markers: a new file `scripts/package-api-markers.json` maps each version to documentation member IDs
  first shipped in it, for example `"7.2.0": ["T:Switchboard.Core.GatewayResponseModeRule",
  "T:Switchboard.Core.Models.OriginDrainOptions", "F:Switchboard.Core.GatewayResponseModeEnum.ByContentType",
  "P:Switchboard.Core.SwitchboardHostOptions.SharedStateStore"]` (IDs as in `src/Switchboard.Core/Switchboard.Core.xml`). Every marker for every version up to the package version must
  appear as a `<member name="...">` in the packed `lib/net10.0/Switchboard.Core.xml`, and the simple type or member
  name must occur in the dll's bytes (metadata names are UTF-8), so a fresh XML next to a stale dll is still caught.
- Whole-surface check: the set of `<member name>` values in the packed XML equals the set in the freshly built
  `src/Switchboard.Core/Switchboard.Core.xml`. This catches any stale packing, not only the marked APIs.
- The `.snupkg` `Switchboard.Core.pdb` has the same PDB ID as the dll's debug directory (CodeView entry GUID and
  age), so symbols match the code.

Releasing a version with new public API adds its markers in the same commit that sets the version (add this line to
the version checklist in `src/CLAUDE.md`).

**SB-9.4. Post-publish verification against nuget.org.**

New `scripts/verify-published-package.py <version> [--local artifacts/nuget/<version>]`:

1. Poll `https://api.nuget.org/v3-flatcontainer/switchboardapplicationproxy/index.json` until the version is
   listed (nuget.org indexing takes minutes; default timeout 30 minutes, poll every 30 seconds).
2. Download the `.nupkg` and the `.snupkg` (from the symbol server) into a new temporary directory.
3. Run every SB-9.3 check on them.
4. With `--local`, compare the SHA-256 of each entry under `lib/` (and the pdb) with the local artifacts. Compare
   entries, not the package file: nuget.org adds a repository signature (`.signature.p7s`), so the package bytes
   differ by design.
5. Exit 0 when everything matches. On failure, print what differs and the deprecation command to run.

Run it once now against 7.2.1 (expected to pass) and against 7.2.0 (expected to fail on the assembly version and
the markers); record both outputs in the SB-9 commit message.

**SB-9.5. CI.**

Add a `package` job to `.github/workflows/tests.yaml` after `test`: `bash scripts/pack-release.sh --ci` (skips the
clean-tree and tag checks, packs to `artifacts/`), then `python3 scripts/check-package.py`, then upload the
package as a workflow artifact. Nothing is pushed from CI. This proves on every commit that a fresh Release pack
passes the check.

### Backward compatibility

No product change. The package identity, dependencies, and contents are unchanged apart from being built from the
right commit.

### Tests

- `scripts/check-package.py` has a self-test mode (`--self-test`) that builds two packages in a temporary copy of
  the project: one fresh (must pass), one by the reproduction above, Release at a lower version then `--no-build`
  at the current version (must fail on the assembly version, the markers, and the member set). Run it in the
  `package` CI job.
- No Touchstone suite is needed; the scripts are the tests. Optionally add `V72Unit_PackageVersion` asserting
  `Constants.SoftwareVersion` equals the loaded assembly's `AssemblyName.Version` (major, minor, build), which
  catches a version bump that missed one of the two places.

### Docs to update

- `src/CLAUDE.md:95-98`: replace the single pack command with `scripts/pack-release.sh` and a warning never to use
  `--no-build` or upload from `bin/Release`; add the markers step to the version checklist.
- `docs/CONTRIBUTING.md`: new section "Releasing" (approve version, set version everywhere, add API markers, commit,
  tag, `pack-release.sh`, push the package and symbols, `verify-published-package.py`, images with `build-all.sh`,
  GitHub release).
- `CHANGELOG.md` 7.2.1 entry (SB-9.1) and a "For contributors" note on the new scripts.
- `README.md` "New in v7.2.0": install 7.2.1 or later.

### Acceptance criteria

- `pack-release.sh` cannot produce a package whose assembly, XML, or symbols do not match the package version and
  the current commit; the self-test proves the 7.2.0 failure mode is caught.
- `verify-published-package.py 7.2.1` passes and `verify-published-package.py 7.2.0` fails.
- 7.2.0 is deprecated on nuget.org pointing at 7.2.1, tags `v7.2.0` and `v7.2.1` exist, and the changelog has a
  7.2.1 entry (each after the maintainer's approval).

---

## SB-10. Content-Type dropped on requests with no body

Priority P1.

### Problem and evidence

A client may send `Content-Type` on a request whose body is empty, and the header can carry meaning on its own.
One real-world example is an object-store copy operation that replaces an object's metadata
(`PUT` with `x-amz-copy-source` and `x-amz-metadata-directive: REPLACE`, no body): the `Content-Type` of the
request becomes the new content type of the object. Through Switchboard the origin never sees it, so the copy keeps
the old type. The same applies to any API that reads `Content-Type`, `Content-Language`, `Content-Disposition`,
`Content-MD5`, or `Content-Encoding` from a body-less `PUT`, `POST`, `PATCH`, or `DELETE`.

In `src/Switchboard.Core/Services/GatewayService.cs`:

- Line 3579 creates the outbound `HttpRequestMessage`. Lines 3584-3663 choose the body. For a request with no body
  (no `Content-Length`, or `Content-Length: 0`, not chunked), neither branch at 3655-3658 (decoded body, only when
  its length is over 0) nor the one at 3659-3662 (only when `DataAsBytes.Length > 0`) sets `req.Content`, so it
  stays null.
- Lines 3687-3692: `Content-Type` is added only `if (req.Content != null)`. With no content it is never written.
- Lines 3713-3717: the header copy loop skips `content-type` unconditionally, because it expects 3687-3692 to have
  handled it.
- Lines 3723-3727: every other `content-*` header goes to `req.Content?.Headers`, which is a no-op when
  `req.Content` is null, so `Content-Language`, `Content-Disposition`, `Content-MD5`, and `Content-Encoding` are
  dropped too.

The header is in the outgoing set (`BuildOutgoingHeaders`, lines 1550-1626, copies it at 1594-1605); only the
transport step drops it.

### Reproduction a test can encode

Endpoint with one origin that records the request head. Send, over a raw socket to the proxy at `127.0.0.1`:

```
PUT /r/obj HTTP/1.1
Host: 127.0.0.1:<port>
Content-Type: text/plain; charset=utf-8
Content-Language: de
Content-Length: 0

```

Expected at the origin: `Content-Type: text/plain; charset=utf-8` and `Content-Language: de`, byte for byte.
Today: neither header arrives. The same with no `Content-Length` at all, with `POST`, `PATCH`, and `DELETE`, and
over HTTP/2 from the client.

### Proposed change

In the request body region, after line 3662 and before line 3687, when `req.Content` is still null and the client
sent a non-empty `Content-Type` (`ctx.Request.ContentType`), attach an empty body that carries it:

```csharp
// A request with no body can still carry content headers that mean something to the origin (a new content type
// for an object whose metadata is replaced, for example). An empty body carries them; without one the transport
// would drop them.
if (req.Content == null && !String.IsNullOrEmpty(ctx.Request.ContentType)
    && !String.Equals(ctx.Request.Method.ToString(), "TRACE", StringComparison.OrdinalIgnoreCase))
    req.Content = new ByteArrayContent(Array.Empty<byte>());
```

Then lines 3687-3692 add the client's `Content-Type` as they do for a body, and lines 3723-3727 attach the other
content headers. Rules:

- Only when the client sent `Content-Type`. A request with neither a body nor a `Content-Type` is unchanged, and the
  `application/octet-stream` default at line 3689 is never added to a body-less request (the new branch only runs
  when the client's value is non-empty, so the default cannot apply).
- The value is the client's, exactly as for a request with a body: `ctx.Request.ContentType`, after the same
  `TryAddWithoutValidation`, so parameters and case are preserved.
- `TRACE` is excluded (RFC 9110 section 9.3.8: a client must not send content in a TRACE request). Check `HEAD`
  with a test: if the handler refuses or alters content on `HEAD`, exclude it too and document that.
- A request with other content headers but no `Content-Type` (for example only `Content-MD5`) is out of scope for
  the default fix; state it in the changelog. Extending the condition to "any `content-*` header" is a small
  follow-up if the maintainer wants it.
- Decision hooks: a decision with a `ReplacementBody` already sets content (lines 3590-3594) and is unaffected. A
  decision that only edits headers sees no change in what it can do.
- The decoded body path (`Compression.DecompressRequests`, 3655-3658) that decodes to zero bytes falls into the new
  branch too; with `state.RequestCodings` set, `Content-Encoding` is still removed (3719-3721).

Framing consequence, to pin in tests: with non-null empty content, the .NET handler sends `Content-Length: 0` on
HTTP/1.1 for every method. For `POST`, `PUT`, and `PATCH` the .NET handler is expected to send `Content-Length: 0`
already when content is null (verify with the pinned test), so nothing would change on the wire except the content
headers. For `GET`, `DELETE`, and `OPTIONS` with a
`Content-Type` and no body, `Content-Length: 0` is new. That is valid HTTP (RFC 9110 section 8.6) and means "no
body", but it is a visible change; list it in the changelog. Over HTTP/2 to the origin, confirm whether the request
ends with `END_STREAM` on the headers or with an empty `DATA` frame, and record which in the commit message.

Related observation, out of scope for this item: line 3689 takes `Content-Type` from the client's request, while
request header rules and decision header edits (`HeaderRuleApplier.Apply` at 1622, `ApplyDecisionHeaders` after
it) operate on the outgoing set, and line 3716 then skips `content-type` from that set. So a request-phase header
rule that sets or removes `Content-Type` has no effect, with or without a body. Record this in the commit message
and leave a follow-up note for the maintainer rather than changing it here, since fixing it changes bodied
requests too.

### Backward compatibility

A behavior fix: origins now receive content headers the client sent on body-less requests. No configuration
restores the old drop. `GET`, `DELETE`, and `OPTIONS` requests that carry `Content-Type` without a body gain
`Content-Length: 0` on HTTP/1.1. Requests without `Content-Type` are byte for byte unchanged; the Compat suite must
pass unchanged.

### Tests

New file `src/Test.Shared/Suites/V72EmptyBodyHeadersSuites.cs`, suite `V72Int_EmptyBodyHeaders` (registered in
`SwitchboardSuites.cs` next to the other `V72*` integration suites). Use `CompatRecordingOrigin` (records each
request as parsed from the wire) or `ScriptedOrigin.LastHeader(path, header)`, and `CompatRawClient` to send exact
bytes.

- **Pinned failure first.** On the unfixed code, `PUT` with `Content-Type: text/plain; charset=utf-8`,
  `Content-Length: 0`: the origin receives no `Content-Type`. Commit this case with the fix; it must fail without it.
- For each of `PUT`, `POST`, `PATCH`, `DELETE`: with `Content-Length: 0`, and with no `Content-Length`, the origin
  receives `Content-Type` exactly as sent (parameters and case), plus `Content-Language: de` and
  `Content-Disposition: attachment; filename="a.txt"` sent alongside.
- A copy-style request: `PUT` with `x-copy-source: /b/src`, `x-metadata-directive: REPLACE` (generic header names),
  `Content-Type: image/png`, no body: all three reach the origin.
- No `Content-Type`, no body: the origin's request head is identical to today's (compare the full head as
  `CompatWire.AssertHead` does), in particular no `Content-Type: application/octet-stream`.
- `GET` with `Content-Type` and no body: header forwarded; record and assert the framing (`Content-Length: 0`).
- `TRACE` (if the endpoint allows it) and `HEAD`: no error, behavior as decided above.
- HTTP/2 from the client (the harness's h2c listener, as in `V72DotSegmentsSuites`) to an HTTP/1.1 origin, and
  HTTP/1.1 to an h2c origin.
- With `Compression.DecompressRequests` and a gzip body that decodes to zero bytes: `Content-Type` forwarded,
  `Content-Encoding` not.
- A decision hook with `ReplacementBody` set: unchanged (its own `ReplacementContentType` wins).
- Retries: a retried body-less request carries the headers on every attempt (the empty content is rebuilt per
  attempt like the rest of the request; check where the retry loop re-enters line 3579).
- Compat: unchanged.

### Docs to update

- `docs/POLICIES.md`, next to the paragraph at line 504 on repeated request headers: "Content headers the client
  sends (`Content-Type`, `Content-Language`, `Content-Disposition`, `Content-MD5`) reach the origin even when the
  request has no body; such a request is sent with `Content-Length: 0`."
- `CHANGELOG.md` `[Unreleased]`, under fixes, with the `GET`/`DELETE`/`OPTIONS` framing note.

### Acceptance criteria

- An origin receives `Content-Type` exactly as the client sent it on any body-less request except `TRACE` (and
  `HEAD` if excluded), over HTTP/1.1 and HTTP/2, with and without `Content-Length: 0`.
- Requests without `Content-Type` are unchanged on the wire; Compat passes unchanged on both database providers.

---

## SB-11. TcpSocketStream allocates on every read or write that has to wait

Priority P2.

### Problem and evidence

`src/Switchboard.Core/Tcp/TcpSocketStream.cs` wraps each socket of a TCP proxy connection. It is the stream the
relay pumps (`TcpRelay.PumpOneAsync`, `src/Switchboard.Core/Tcp/TcpRelay.cs:186` and `:207`) and the stream TCP
session handlers receive (`TcpSessionContext.ClientStream`, `TcpSessionContext.cs:54`; `TcpOriginConnection.Stream`,
`TcpOriginConnection.cs:27`). It is created in `TcpProxyService.cs:1060-1061`, `:1221`, and `:1455`.

- Lines 158-176: `ReadAsync(Memory<byte>, CancellationToken)` is an `async ValueTask<int>` method that awaits
  `Socket.ReceiveAsync`. The socket's `ValueTask` is itself allocation-free (the socket reuses its event args), but
  when the receive does not complete synchronously, the compiler-generated method builder boxes the state machine
  on the heap at the first `await`. That happens on every read that has to wait for data.
- Lines 208-222: `WriteAsync(ReadOnlyMemory<byte>, CancellationToken)` is an `async ValueTask` with the same shape;
  it allocates whenever `SendAsync` has to wait (the socket send buffer is full).
- Lines 151-155 and 201-205: the `byte[]` overloads call `.AsTask()`, which allocates a `Task` whenever the
  operation does not complete synchronously. The relay uses the `Memory` overloads, so these matter only for
  callers that use the array overloads (for example a handler wrapping the stream in another stream type).

Measured: about 290 bytes per unpipelined request and response round trip through the TCP proxy, in two async
allocations (one waiting read on the client side, one on the origin side; writes usually complete at once). On a
request and response protocol nearly every read waits, so this is a fixed cost per message that a consumer cannot
remove, and it dominates the allocation profile of an otherwise allocation-free handler.

### Reproduction a test can encode

A connected loopback socket pair on `127.0.0.1` (listener on port 0, connect, accept). Wrap the accepted socket in
a `TcpSocketStream` (the class is `internal`; `Test.Shared` has `InternalsVisibleTo`, `Switchboard.Core.csproj:38`)
with a `TcpProxyConnection` built from the public constructor (`TcpProxyConnection.cs:290`). Then, per iteration:

1. `ValueTask<int> pending = stream.ReadAsync(buffer, CancellationToken.None);` measured with
   `GC.GetAllocatedBytesForCurrentThread()` immediately before and after the call. Count the iteration only when
   `!pending.IsCompleted` (the read had to wait).
2. Send one byte from the peer socket; `await pending`.

The state machine box is allocated synchronously inside the `ReadAsync` call, on the calling thread, at the first
`await` that does not complete, so a current-thread measurement around the call captures it exactly, with no noise
from other threads. Today this reports about 140 bytes per waiting read. For writes, shrink both sockets' buffers
(`SendBufferSize`, `ReceiveBufferSize` to 4 KiB) and write 1 MiB with nobody reading, so `SendAsync` must wait;
measure around the `WriteAsync` call the same way, then drain from the peer.

### Proposed change

Two acceptable implementations. Start with A; move to B only if the measurement under concurrency (below) shows
pool misses that matter.

**A. Pooling method builder (minimal diff).**

```csharp
[AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder<>))]
public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)

[AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder))]
public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
```

(`using System.Runtime.CompilerServices;`.) The runtime reuses state machine boxes from a small per-thread and
per-core cache. Bodies, exception mapping (lines 169-173 and 216-220), and bookkeeping stay exactly as they are.
Limits: the cache is small, so when many connections wait at once and complete on different threads, some waits
still allocate; and a pooled `ValueTask` must be awaited exactly once (already the `ValueTask` contract, but misuse
becomes silent corruption instead of a harmless extra await).

**B. Per-stream `IValueTaskSource` (zero allocation regardless of concurrency).**

The class contract already says "one reader and one writer at a time" (line 19), so each stream can own one
reusable read source and one write source (`ManualResetValueTaskSourceCore<int>` and `<bool>`), allocated once per
connection. `ReadAsync` calls `Socket.ReceiveAsync`; if it completed synchronously, it runs `AfterRead` and returns
`new ValueTask<int>(read)`; otherwise it stores the socket's awaiter in a field, registers a cached continuation
delegate with `UnsafeOnCompleted`, and returns `new ValueTask<int>(this, version)`. The continuation calls
`GetResult` on the stored awaiter, maps `SocketException` exactly as lines 169-173 do (cancellation first, then
`Fail("read", e)`), runs `AfterRead`, and completes the source. `WriteAsync` loops over partial sends the same way.
Add a guard (an `Interlocked` flag per direction) that throws `InvalidOperationException` on a second concurrent
read or write instead of corrupting state. Do not flow `ExecutionContext` into the continuation beyond what the
socket already does; run continuations asynchronously (`RunContinuationsAsynchronously = true`) so a reader's
continuation never runs inside `AfterRead` of the writer.

For either option, leave the `byte[]` overloads as they are (their `AsTask()` is the documented cost of the
`Task` API), or route them through the `Memory` path with `ValueTask.AsTask()` only when not completed, which is
what they already do.

Note on cancellation: `Socket.ReceiveAsync` with a cancelable token registers on it. Measure whether that
registration allocates in the relay (the relay passes a linked token, `TcpRelay.cs:103-106`); if it does, report the
residual separately; it is not part of this item unless it is per operation and avoidable.

### Timing and measurement notes

- Whether an operation waits depends on timing, not on code: a read issued after the peer's bytes are already in
  the kernel buffer completes synchronously and allocates nothing even today. Pipelined or bulk traffic therefore
  hides the cost, and request and response traffic (one message, wait, one reply) shows it on nearly every read.
  Tests must force the waiting path (issue the read before the peer sends) and count only iterations where
  `IsCompleted` was false after the call; assert a minimum count of waiting iterations (for example 90 percent of
  the loop) so the test cannot pass vacuously.
- Warm up (1,000 iterations) before measuring, so tiered JIT, first-use socket state, and the builder's pool are
  in place. Take the smallest of up to three runs, as `V7AnalyticsGaugeSuites.cs:320-329` does, because the runtime
  can make a one-time allocation on the thread during a run.
- `GC.GetAllocatedBytesForCurrentThread()` only sees the calling thread. It is exact for the box allocated in the
  call, but the completion runs on an I/O or pool thread. For the end-to-end figure use
  `GC.GetTotalAllocatedBytes(precise: true)` around a counted loop of N round trips (N at least 20,000), subtract
  the same loop over raw `Socket.ReceiveAsync` and `SendAsync` (the floor the stream adds to), and divide by N. That
  number is noisy (other threads allocate), so it gets a generous bound and the current-thread test is the gate.
- Run allocation tests in Release when possible; Debug builds can add allocations of their own. If the suite runs
  in Debug in CI (`tests.yaml` builds Debug), keep the bound on the current-thread test at 0 bytes only after
  confirming Debug also reaches 0; otherwise use a small bound such as 16 bytes per waiting call.

### Backward compatibility

No public API or behavior change. Byte counts, telemetry, idle clock, SNI capture, FIN tracking, and the exception
types surfaced to the relay and to session handlers are unchanged. Document in `docs/EMBEDDING.md`, "TCP session
handlers" (line 1361), that the `ValueTask` returned by `ClientStream` and `TcpOriginConnection.Stream` reads and
writes must be awaited once and not stored, and (with option B) that a second concurrent read or write throws.

### Tests

New file `src/Test.Shared/Suites/V72TcpStreamAllocationSuites.cs`, suite `V72Int_TcpStreamAllocation` (it binds a
loopback port, so it is an integration suite, not `--unit`).

- `ReadWaitAllocations`: the reproduction above; 10,000 measured waiting reads after warm-up; at least 9,000 must
  have waited; total bytes measured around the calls divided by waits is 0 (or the agreed small bound).
- `WriteWaitAllocations`: the same for writes forced to wait by small socket buffers.
- `RoundTripAllocations`: two streams relayed by `TcpRelay.PumpAsync` between a client socket pair and an origin
  socket pair, 20,000 one-byte request and one-byte reply round trips; process-wide allocated bytes per round trip
  above the raw-socket baseline under 64 bytes (today about 290). Informational output prints the measured value.
- `Semantics`: unchanged behavior, each case run on the new implementation: a read of 0 bytes returns 0; the
  prefix bytes are returned before socket bytes; FIN is noted (`NoteFin`) on a 0-byte read; a peer reset surfaces
  as `IOException` with the message of `Fail`; cancellation surfaces as `OperationCanceledException` carrying the
  token; byte counts and `switchboard_tcp_bytes_total` match the bytes moved.
- With option B, `ConcurrentReadThrows`: a second `ReadAsync` while one is pending throws
  `InvalidOperationException`.
- Run the existing TCP suites (`V7TcpSuites`, `V7TcpSessionSuites`, `V71TcpHandlerSuites`, `V71ProxyProtocolSuites`)
  and `benchmarks/ci-gate.sh` (TCP byte integrity) unchanged.
- Optional: one benchmark run with many concurrent held connections exchanging small messages
  (`docs/BENCHMARKING.md`, TCP throughput) before and after, recording allocated bytes per round trip and p99
  latency in `benchmarks/RESULTS.md`, to decide between A and B.

### Docs to update

- `docs/EMBEDDING.md` "TCP session handlers": the `ValueTask` note above.
- `docs/EMBEDDING.md` "Performance" (line 1813): one line that the TCP relay does not allocate per read or write.
- `CHANGELOG.md` `[Unreleased]`, under performance.

### Acceptance criteria

- A read or write on `TcpSocketStream` that has to wait allocates nothing on the calling thread (or within the
  agreed bound), proven by a test that forces the waiting path and counts it.
- An unpipelined round trip through the TCP relay allocates under 64 bytes above the raw-socket baseline.
- Every existing TCP suite and the benchmark gate pass unchanged.

---

## Version

**Requires the maintainer's approval before any version number changes.**

The maintainer's call is a patch release for SB-10 and SB-11: both are fixes with no public API change.

- **7.2.1 is already taken.** It was published on 2026-12-10 UTC as the republish of the 7.2.0 code (SB-9.1). A
  package version cannot be reused on nuget.org, so SB-10 and SB-11 would ship as **7.2.2**, released with the
  SB-9 process.
- If the maintainer prefers, SB-11 can wait for the next minor release; SB-10 alone justifies a patch.
- When approved, set the version everywhere commit `c421a12` did for 7.2.0 (the `.csproj` `Version` and
  `PackageReleaseNotes`, `Constants.SoftwareVersion`, the dashboard files, Dockerfiles, compose files, run scripts,
  demo settings, Postman collection, README, and the docs naming the current version), add the 7.2.2 entries to
  `scripts/package-api-markers.json` (none expected: no new public API), and turn `[Unreleased]` into
  `### Changes in v7.2.2` under `## Current Version`.

---

## Appendix: consumer notes

This appendix is the only consumer-specific part of the plan. It is not work for the Switchboard implementer.

The originating consumer is PepperX.Warden (`~/Code/PepperX`, branch `feature/warden`), which references
`SwitchboardApplicationProxy` 7.1.0 in `src/PepperX.Warden.Core/PepperX.Warden.Core.csproj:15`.

- **SB-9.** Warden held its 7.2 adoption because the 7.2.0 package carried the 7.1.0 assembly (`WARDEN_PLAN.md`,
  log entry "Switchboard 7.2, 2026-12-10"). 7.2.1 is now published and verified, so the adoption can resume by
  moving the `PackageReference` to 7.2.1.
- **SB-10.** The AWS CLI `s3 cp` with `--metadata-directive REPLACE` (S3 `CopyObject`) through Warden loses the new
  `Content-Type` (`WARDEN_PLAN.md`, log entry "W9.6, W12.8, W12.9, W17, 2026-12-10"; 43 of 44 AWS CLI cases pass).
  Once SB-10 ships, that case should pass with no Warden change; re-enable it in the external client suite.
- **SB-11.** Warden's RESP hot path budget test was loosened to absorb Switchboard's per-read allocation (PepperX
  commit `70367f4`, `src/Test.Shared/Suites/Warden/WardenRespSuite.cs`: about 690 bytes per SET measured against a
  512-byte budget, now best of five rounds against 1024 bytes). Once SB-11 ships, restore the tighter budget.
