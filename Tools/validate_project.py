#!/usr/bin/env python3
"""
Static project validator for ApexCitySandbox.
Runs in CI (and locally without Unity) to verify:
1. Zero TODO/FIXME/NotImplementedException stubs in C# scripts
2. Valid JSON in manifest.json and all .asmdef files
3. Balanced braces in C# scripts and HLSL shaders
4. Valid XML in UXML files
5. Unity 6 API compliance (no deprecated Rigidbody.velocity)
"""

import json
import re
import sys
import xml.etree.ElementTree as ET
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent


def check_json_files(errors: list[str]) -> int:
    count = 0
    for path in list((ROOT / "Assets").rglob("*.asmdef")) + [ROOT / "Packages" / "manifest.json"]:
        count += 1
        try:
            json.loads(path.read_text(encoding="utf-8"))
        except Exception as exc:
            errors.append(f"Invalid JSON in {path.relative_to(ROOT)}: {exc}")
    return count


def check_csharp_files(errors: list[str]) -> int:
    count = 0
    for path in sorted((ROOT / "Assets" / "Scripts").rglob("*.cs")):
        count += 1
        text = path.read_text(encoding="utf-8")
        rel = path.relative_to(ROOT)
        if re.search(r"\b(TODO|FIXME|NotImplementedException)\b", text):
            errors.append(f"Stub/TODO found in {rel}")
        if re.search(r"\.velocity\b", text):
            errors.append(f"Deprecated Rigidbody.velocity found in {rel} (use linearVelocity for Unity 6)")
        if "Editor" not in rel.parts and re.search(r"\busing\s+UnityEditor\b", text):
            errors.append(f"Runtime script imports UnityEditor: {rel}")
        if text.count("{") != text.count("}"):
            errors.append(f"Unbalanced braces in {rel}: {{={text.count('{')} }}={text.count('}')}")
    return count


def check_shader_files(errors: list[str]) -> int:
    count = 0
    for path in sorted((ROOT / "Assets" / "Shaders").rglob("*.shader")):
        count += 1
        text = path.read_text(encoding="utf-8")
        rel = path.relative_to(ROOT)
        if "Shader " not in text or "SubShader" not in text:
            errors.append(f"Invalid shader header in {rel}")
        if text.count("{") != text.count("}"):
            errors.append(f"Unbalanced braces in shader {rel}")
    return count


def check_uxml_files(errors: list[str]) -> int:
    count = 0
    for path in sorted((ROOT / "Assets" / "UI").rglob("*.uxml")):
        count += 1
        try:
            ET.parse(path)
        except Exception as exc:
            errors.append(f"Invalid UXML in {path.relative_to(ROOT)}: {exc}")
    return count


def main() -> int:
    errors: list[str] = []
    n_json = check_json_files(errors)
    n_cs = check_csharp_files(errors)
    n_sh = check_shader_files(errors)
    n_uxml = check_uxml_files(errors)

    pv = (ROOT / "ProjectSettings" / "ProjectVersion.txt").read_text(encoding="utf-8")
    m = re.search(r"m_EditorVersion:\s*(\d+)\.(\d+)", pv)
    if not m or int(m.group(1)) != 6000 or int(m.group(2)) > 7:
        errors.append(f"ProjectVersion.txt must target Unity 6.7 LTS or earlier for Intel Mac x86_64 support: {pv.strip()}")

    print(f"[VALIDATE] Checked {n_json} JSON/asmdef, {n_cs} C# scripts, {n_sh} HLSL shaders, {n_uxml} UXML files.")
    if errors:
        print("[FAIL] Validation errors:")
        for e in errors:
            print(f"  - {e}")
        return 1
    print("[PASS] All static checks passed with zero stubs and Unity 6 compliance!")
    return 0


if __name__ == "__main__":
    sys.exit(main())
