#!/usr/bin/env python3
"""Check that every C# example in docs/EMBEDDING.md is code that compiles.

The guide's C# examples are quoted from the sample gateway (src/SampleGateway), which the solution builds and the
V71Int_EmbeddingGuide suite runs end to end. A region of a source file is marked with two comment lines:

    // guide:begin <name>
    ... code ...
    // guide:end <name>

and the guide names the region on the line before the code block:

    <!-- example: <name> -->
    ```csharp
    ... the same code, with the region's common indentation removed ...
    ```

Several regions can be joined into one block (`<!-- example: a, b -->`, separated by one blank line).

Rules checked:
  * every ```csharp block in the guide is preceded by an example marker;
  * every marker names regions that exist, and the block is exactly their text;
  * every region is quoted at least once (an unused region is a sign the guide lost an example);
  * region names are unique, and every begin has a matching end.

Exit status: 0 when the guide and the sources agree, 1 when they do not, 2 on a usage error.

Usage:
  python3 scripts/check-embedding-guide.py
  python3 scripts/check-embedding-guide.py --list     # print the regions found, then exit
"""

import argparse
import difflib
import glob
import os
import re
import sys

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
GUIDE = os.path.join(ROOT, "docs", "EMBEDDING.md")
SOURCES = [os.path.join(ROOT, "src", "SampleGateway")]

BEGIN = re.compile(r"^\s*// guide:begin ([A-Za-z0-9_.-]+)\s*$")
END = re.compile(r"^\s*// guide:end ([A-Za-z0-9_.-]+)\s*$")
MARKER = re.compile(r"^<!-- example: ([A-Za-z0-9_.,\s-]+) -->\s*$")


def source_files():
    for folder in SOURCES:
        for path in sorted(glob.glob(os.path.join(folder, "**", "*.cs"), recursive=True)):
            parts = path.replace("\\", "/").split("/")
            if "bin" in parts or "obj" in parts:
                continue
            yield path


def dedent(lines):
    while lines and not lines[0].strip():
        lines = lines[1:]
    while lines and not lines[-1].strip():
        lines = lines[:-1]
    indents = [len(l) - len(l.lstrip(" ")) for l in lines if l.strip()]
    cut = min(indents) if indents else 0
    return [l[cut:] if l.strip() else "" for l in lines]


def read_regions(errors):
    regions = {}
    for path in source_files():
        rel = os.path.relpath(path, ROOT)
        with open(path, "r", encoding="utf-8-sig") as f:
            lines = f.read().replace("\r\n", "\n").split("\n")
        open_name, open_line, body = None, 0, []
        for number, line in enumerate(lines, 1):
            begin, end = BEGIN.match(line), END.match(line)
            if begin:
                if open_name:
                    errors.append(f"{rel}:{number}: region '{begin.group(1)}' begins inside '{open_name}'")
                open_name, open_line, body = begin.group(1), number, []
            elif end:
                if end.group(1) != open_name:
                    errors.append(f"{rel}:{number}: 'guide:end {end.group(1)}' does not close '{open_name}'")
                elif open_name in regions:
                    errors.append(f"{rel}:{open_line}: region '{open_name}' is also defined in {regions[open_name][0]}")
                else:
                    regions[open_name] = (f"{rel}:{open_line}", dedent(body))
                open_name = None
            elif open_name:
                body.append(line.rstrip())
        if open_name:
            errors.append(f"{rel}:{open_line}: region '{open_name}' has no end")
    return regions


def read_blocks(errors):
    with open(GUIDE, "r", encoding="utf-8-sig") as f:
        lines = f.read().replace("\r\n", "\n").split("\n")
    blocks = []
    i = 0
    while i < len(lines):
        if lines[i].strip() == "```csharp":
            start = i + 1
            j = start
            while j < len(lines) and lines[j].strip() != "```":
                j += 1
            k = i - 1
            while k >= 0 and not lines[k].strip():
                k -= 1
            marker = MARKER.match(lines[k]) if k >= 0 else None
            if not marker:
                errors.append(f"docs/EMBEDDING.md:{i + 1}: csharp block without an '<!-- example: name -->' marker")
            else:
                names = [n.strip() for n in marker.group(1).split(",") if n.strip()]
                blocks.append((i + 1, names, [l.rstrip() for l in lines[start:j]]))
            i = j + 1
            continue
        marker = MARKER.match(lines[i])
        if marker:
            k = i + 1
            while k < len(lines) and not lines[k].strip():
                k += 1
            if k >= len(lines) or lines[k].strip() != "```csharp":
                errors.append(f"docs/EMBEDDING.md:{i + 1}: example marker not followed by a csharp block")
        i += 1
    return blocks


def main():
    parser = argparse.ArgumentParser(description="Check that docs/EMBEDDING.md quotes compiled sample code.")
    parser.add_argument("--list", action="store_true", help="print the regions found, then exit")
    args = parser.parse_args()

    if not os.path.isfile(GUIDE):
        print(f"missing {GUIDE}", file=sys.stderr)
        return 2

    errors = []
    regions = read_regions(errors)
    if args.list:
        for name, (where, body) in sorted(regions.items()):
            print(f"{name:28} {where} ({len(body)} lines)")
        return 0

    used = set()
    blocks = read_blocks(errors)
    for line, names, body in blocks:
        expected = []
        for name in names:
            if name not in regions:
                errors.append(f"docs/EMBEDDING.md:{line}: no region named '{name}' in {', '.join(os.path.relpath(s, ROOT) for s in SOURCES)}")
                expected = None
                break
            used.add(name)
            if expected:
                expected.append("")
            expected.extend(regions[name][1])
        if expected is not None and expected != body:
            diff = difflib.unified_diff(expected, body, f"source ({', '.join(names)})", f"docs/EMBEDDING.md:{line}", lineterm="")
            errors.append(f"docs/EMBEDDING.md:{line}: the block differs from region(s) {', '.join(names)}:\n" + "\n".join(diff))

    for name, (where, _) in sorted(regions.items()):
        if name not in used:
            errors.append(f"{where}: region '{name}' is not quoted in docs/EMBEDDING.md")

    if errors:
        for e in errors:
            print(e)
        print(f"\n{len(errors)} problem(s); {len(blocks)} code block(s), {len(regions)} region(s).")
        return 1

    print(f"docs/EMBEDDING.md: {len(blocks)} C# block(s) match {len(regions)} compiled region(s).")
    return 0


if __name__ == "__main__":
    sys.exit(main())
