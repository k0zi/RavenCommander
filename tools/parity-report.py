#!/usr/bin/env python3
"""Parity report (M5): every requirement of plan.md with the code and tests marked [Requirement("ID")].

Usage: tools/parity-report.py            writes docs/parity/README.md
       tools/parity-report.py --check    exits 1 when a requirement has no implementation or no test
"""
import pathlib
import re
import sys

root = pathlib.Path(__file__).resolve().parent.parent
plan = (root / "plan.md").read_text(encoding="utf-8")
catalog = re.findall(r"^\| *([PFSVANU]\d{2}) *\| *([^|]+?) *\| *(.+?) *\|$", plan, re.M)

req = re.compile(r'Requirement(?:Attribute)?\("([A-Z]\d{2}|M\d)"\)|"([PFSVANU]\d{2})"')
impl: dict[str, set[str]] = {}
for path in sorted((root / "src").rglob("*.cs")):
    if "/obj/" in str(path) or "/bin/" in str(path):
        continue
    text = path.read_text(encoding="utf-8")
    rel = path.relative_to(root).as_posix()
    for m in re.finditer(r'Requirement\("([A-Z]\d{2})"\)', text):
        impl.setdefault(m.group(1), set()).add(rel)
    # command registrations name their requirements as plain strings ("P01", "F02")
    for line in text.splitlines():
        if "Add(registry" in line:
            for rid in re.findall(r'"([PFSVANU]\d{2})"', line):
                impl.setdefault(rid, set()).add(rel)

tests: dict[str, set[str]] = {}
test_method = re.compile(r"\[(?:Fact|Theory|AvaloniaFact)[^\]]*\]\s*(?:\[[^\]]*\]\s*)*public\s+(?:async\s+)?\w+(?:<\w+>)?\s+(\w+)\(", re.S)
for path in sorted((root / "tests").rglob("*.cs")):
    if "/obj/" in str(path) or "/bin/" in str(path):
        continue
    text = path.read_text(encoding="utf-8")
    for m in re.finditer(r"((?:\[[^\]]*\]\s*)+)public\s+(?:async\s+)?[\w<>]+\s+(\w+)\(", text):
        attrs, name = m.group(1), m.group(2)
        if not re.search(r"Fact|Theory", attrs):
            continue
        for rid in re.findall(r'Requirement\("([A-Z]\d{2})"\)', attrs):
            tests.setdefault(rid, set()).add(f"{path.stem}.{name}")

# what the implementation knowingly leaves out (kept short and honest; see the milestone notes)
gaps = {
}

lines = [
    "# Paritási riport",
    "",
    "Generálva: `tools/parity-report.py` a `plan.md` katalógusából és a forrás `[Requirement(\"…\")]` jelöléseiből.",
    "Állapot: **kész** = van megvalósítás és teszt; **részleges** = van, de ismert hiánnyal; **hiányzik** = nincs jelölt kód vagy teszt.",
    "",
    "| ID | Forrás | Állapot | Megvalósítás | Tesztek | Megjegyzés |",
    "| --- | --- | --- | --- | --- | --- |",
]
missing = []
for rid, source, _ in catalog:
    files = sorted(impl.get(rid, set()))
    names = sorted(tests.get(rid, set()))
    if not files or not names:
        status = "hiányzik"
        missing.append(rid)
    elif rid in gaps:
        status = "részleges"
    else:
        status = "kész"
    shown = ", ".join(f"`{pathlib.PurePosixPath(f).name}`" for f in files[:4]) + (f" +{len(files) - 4}" if len(files) > 4 else "")
    test_text = f"{len(names)}: " + ", ".join(f"`{n.split('.')[-1]}`" for n in names[:3]) + (" …" if len(names) > 3 else "") if names else "–"
    lines.append(f"| {rid} | {source.strip()} | {status} | {shown or '–'} | {test_text} | {gaps.get(rid, '')} |")

done = sum(1 for l in lines if "| kész |" in l)
partial = sum(1 for l in lines if "| részleges |" in l)
lines += ["", f"Összesen {len(catalog)} követelmény: {done} kész, {partial} részleges, {len(missing)} hiányzik.", ""]
lines += ["## Részletes tesztlista", ""]
for rid, _, _ in catalog:
    names = sorted(tests.get(rid, set()))
    if names:
        lines.append(f"- **{rid}**: " + ", ".join(f"`{n}`" for n in names))
(root / "docs" / "parity" / "README.md").write_text("\n".join(lines) + "\n", encoding="utf-8")
print(f"{len(catalog)} requirements: {done} done, {partial} partial, missing: {', '.join(missing) or 'none'}")
if "--check" in sys.argv and missing:
    sys.exit(1)
