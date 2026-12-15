#!/usr/bin/env python3
"""Check that a Switchboard NuGet package contains the assembly, documentation, and symbols it names.

The 7.2.0 package on nuget.org carried the 7.1.0 assembly: `dotnet pack --no-build` over a stale bin/Release took
the package version from the project and the binaries as it found them. This script fails such a package.

Sources of truth:
  * The expected version: --expect-version, else <Version> in src/Switchboard.Core/Switchboard.Core.csproj.
  * The expected commit (optional): --expect-commit, a full or abbreviated commit id.
  * The assembly: --assembly, Switchboard.Core (the default) or Switchboard.Scripting.
  * API markers (Switchboard.Core only): scripts/package-api-markers.json maps each version to documentation member ids first shipped in
    it; every marker of every version up to the package version must be in the package.
  * The member set: --xml, a freshly built Switchboard.Core.xml (default src/Switchboard.Core/Switchboard.Core.xml).

Checks:
  * The nuspec <version> equals the expected version.
  * lib/net10.0/<assembly>.dll: the Win32 version resource's FileVersion and Assembly Version are
    <version>.0, and ProductVersion (the informational version) is <version>+<commit>, the commit matching
    --expect-commit when given.
  * Every API marker is a <member name="..."> in the packed Switchboard.Core.xml, and its simple name occurs in the
    dll's bytes (metadata names are UTF-8), so a fresh XML next to a stale dll is still caught.
  * The packed XML has exactly the members of --xml (skipped with --skip-xml-compare).
  * With --snupkg: the symbol package's version matches, and its Switchboard.Core.pdb (portable) has the PDB id
    (GUID and stamp) of the dll's CodeView debug entry, so the symbols belong to the code.

Exit status: 0 when the package is right, 1 when it is not, 2 on a usage error.

Usage:
  python3 scripts/check-package.py artifacts/nuget/7.2.2/SwitchboardApplicationProxy.7.2.2.nupkg \\
      --snupkg artifacts/nuget/7.2.2/SwitchboardApplicationProxy.7.2.2.snupkg --expect-commit "$(git rev-parse HEAD)"
"""

import argparse
import json
import os
import re
import struct
import sys
import uuid
import zipfile

REPO = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
CSPROJ = os.path.join(REPO, "src", "Switchboard.Core", "Switchboard.Core.csproj")
MARKERS = os.path.join(REPO, "scripts", "package-api-markers.json")


def project_version():
    with open(CSPROJ, encoding="utf-8-sig") as f:
        m = re.search(r"<Version>([^<]+)</Version>", f.read())
    if not m:
        raise SystemExit("error: no <Version> in " + CSPROJ)
    return m.group(1).strip()


def version_key(v):
    return tuple(int(x) for x in re.findall(r"\d+", v))


def nuspec_version(zf):
    names = [n for n in zf.namelist() if n.endswith(".nuspec") and "/" not in n]
    if not names:
        return None
    m = re.search(r"<version>([^<]+)</version>", zf.read(names[0]).decode("utf-8", "replace"))
    return m.group(1).strip() if m else None


def version_strings(dll):
    """Read String entries of the Win32 version resource (UTF-16LE key, padding, value)."""
    found = {}
    for key in ("FileVersion", "ProductVersion", "Assembly Version"):
        pattern = key.encode("utf-16-le") + b"\x00\x00" + b"(?:\x00\x00)*" + b"((?:[^\x00].|\x00[^\x00])*?)\x00\x00"
        m = re.search(pattern, dll, re.S)
        if m:
            raw = m.group(1)
            if len(raw) % 2:
                raw += b"\x00"
            found[key] = raw.decode("utf-16-le", "replace")
    return found


def codeview_id(dll):
    """GUID and stamp of the PE's CodeView debug entry, as a portable PDB id (20 bytes), or None."""
    if dll[:2] != b"MZ":
        return None
    pe = struct.unpack_from("<I", dll, 0x3C)[0]
    if dll[pe:pe + 4] != b"PE\x00\x00":
        return None
    coff = pe + 4
    sections = struct.unpack_from("<H", dll, coff + 2)[0]
    opt_size = struct.unpack_from("<H", dll, coff + 16)[0]
    opt = coff + 20
    magic = struct.unpack_from("<H", dll, opt)[0]
    dirs = opt + (96 if magic == 0x10B else 112)
    debug_rva, debug_size = struct.unpack_from("<II", dll, dirs + 6 * 8)
    sec = opt + opt_size

    def rva_to_offset(rva):
        for i in range(sections):
            s = sec + i * 40
            vsize, vaddr, rsize, raddr = struct.unpack_from("<IIII", dll, s + 8)
            if vaddr <= rva < vaddr + max(vsize, rsize):
                return rva - vaddr + raddr
        return None

    off = rva_to_offset(debug_rva)
    if off is None:
        return None
    for i in range(debug_size // 28):
        e = off + i * 28
        _, stamp, _, _, typ, size, _, ptr = struct.unpack_from("<IIHHIIII", dll, e)
        if typ == 2 and dll[ptr:ptr + 4] == b"RSDS":
            return dll[ptr + 4:ptr + 20] + struct.pack("<I", stamp)
    return None


def portable_pdb_id(pdb):
    """The 20-byte PDB id at the start of the #Pdb stream of a portable PDB, or None."""
    if pdb[:4] != b"BSJB":
        return None
    length = struct.unpack_from("<I", pdb, 12)[0]
    pos = 16 + length
    streams = struct.unpack_from("<H", pdb, pos + 2)[0]
    pos += 4
    for _ in range(streams):
        offset, _size = struct.unpack_from("<II", pdb, pos)
        pos += 8
        end = pdb.index(b"\x00", pos)
        name = pdb[pos:end].decode("ascii")
        pos = (end + 4) & ~3
        if name == "#Pdb":
            return pdb[offset:offset + 20]
    return None


def members(xml_text):
    return set(re.findall(r'<member name="([^"]+)"', xml_text))


def simple_name(member_id):
    name = member_id.split(":", 1)[1].split("(", 1)[0]
    return name.rsplit(".", 1)[-1].split("`", 1)[0]


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("nupkg")
    ap.add_argument("--snupkg")
    ap.add_argument("--expect-version")
    ap.add_argument("--expect-commit")
    ap.add_argument("--assembly", default="Switchboard.Core")
    ap.add_argument("--xml")
    ap.add_argument("--skip-xml-compare", action="store_true")
    args = ap.parse_args()
    if args.xml is None:
        args.xml = os.path.join(REPO, "src", args.assembly, args.assembly + ".xml")
    dll_entry = "lib/net10.0/" + args.assembly + ".dll"
    xml_entry = "lib/net10.0/" + args.assembly + ".xml"
    pdb_entry = "lib/net10.0/" + args.assembly + ".pdb"

    for p in [args.nupkg] + ([args.snupkg] if args.snupkg else []):
        if not os.path.isfile(p):
            print("error: no such file: " + p, file=sys.stderr)
            return 2

    expect = args.expect_version or project_version()
    problems = []
    notes = []

    with zipfile.ZipFile(args.nupkg) as zf:
        names = set(zf.namelist())
        version = nuspec_version(zf)
        if version != expect:
            problems.append("nuspec version is %s, expected %s" % (version, expect))
        if dll_entry not in names:
            problems.append("missing " + dll_entry)
            dll = b""
        else:
            dll = zf.read(dll_entry)
        xml = zf.read(xml_entry).decode("utf-8-sig") if xml_entry in names else ""
        if not xml:
            problems.append("missing " + xml_entry)

    if dll:
        vs = version_strings(dll)
        for key in ("FileVersion", "Assembly Version"):
            if vs.get(key) != expect + ".0":
                problems.append("dll %s is %s, expected %s.0" % (key, vs.get(key), expect))
        info = vs.get("ProductVersion", "")
        if not info.startswith(expect + "+"):
            problems.append("dll informational version is %s, expected %s+<commit>" % (info, expect))
        elif args.expect_commit:
            commit = info.split("+", 1)[1]
            a, b = commit.lower(), args.expect_commit.lower()
            if not (a.startswith(b) or b.startswith(a)):
                problems.append("dll was built from commit %s, expected %s" % (commit, args.expect_commit))
        notes.append("dll: FileVersion %s, Assembly Version %s, informational %s"
                     % (vs.get("FileVersion"), vs.get("Assembly Version"), info))

    packed = members(xml)
    if args.assembly == "Switchboard.Core" and os.path.isfile(MARKERS):
        with open(MARKERS, encoding="utf-8") as f:
            markers = json.load(f)
        checked = 0
        for v, ids in sorted(markers.items(), key=lambda kv: version_key(kv[0])):
            if version_key(v) > version_key(expect):
                continue
            for mid in ids:
                checked += 1
                if mid not in packed:
                    problems.append("API marker of %s missing from the packed XML: %s" % (v, mid))
                if dll and simple_name(mid).encode("utf-8") not in dll:
                    problems.append("API marker of %s missing from the dll: %s" % (v, mid))
        notes.append("API markers checked: %d" % checked)

    if not args.skip_xml_compare:
        if not os.path.isfile(args.xml):
            problems.append("fresh documentation file not found: " + args.xml)
        else:
            with open(args.xml, encoding="utf-8-sig") as f:
                fresh = members(f.read())
            missing, extra = fresh - packed, packed - fresh
            if missing or extra:
                problems.append("packed XML differs from %s: %d members missing, %d extra (first: %s)"
                                % (args.xml, len(missing), len(extra), sorted(missing or extra)[0]))
            notes.append("documentation members: %d" % len(packed))

    if args.snupkg:
        with zipfile.ZipFile(args.snupkg) as zf:
            sv = nuspec_version(zf)
            if sv != expect:
                problems.append("symbol package version is %s, expected %s" % (sv, expect))
            if pdb_entry not in zf.namelist():
                problems.append("missing %s in the symbol package" % pdb_entry)
            elif dll:
                pdb_id = portable_pdb_id(zf.read(pdb_entry))
                dll_id = codeview_id(dll)
                if pdb_id is None or dll_id is None or pdb_id != dll_id:
                    problems.append("pdb id %s does not match the dll's CodeView id %s"
                                    % (pdb_id.hex() if pdb_id else None, dll_id.hex() if dll_id else None))
                else:
                    notes.append("pdb id matches the dll: %s age/stamp %s"
                                 % (uuid.UUID(bytes_le=pdb_id[:16]), pdb_id[16:].hex()))

    print("Package: " + args.nupkg + " (expected " + expect + ")")
    for n in notes:
        print("  " + n)
    if problems:
        print("FAILED:")
        for p in problems:
            print("  - " + p)
        return 1
    print("OK")
    return 0


if __name__ == "__main__":
    sys.exit(main())
