#!/usr/bin/env python3
"""Валидация артефактов FlowForge: DSL Schema + примеры + реестр блоков.
Запускается из корня репозитория; используется в CI (M1) и перед каждым PR."""
import json
import sys
from collections import Counter
from pathlib import Path

import jsonschema

ROOT = Path(__file__).resolve().parent.parent
ERRORS = []


def ok(msg):
    print(f"  [OK]   {msg}")


def fail(msg):
    ERRORS.append(msg)
    print(f"  [FAIL] {msg}")


def validate_schema_and_examples():
    print("== Workflow DSL Schema (draft 2020-12) ==")
    schema = json.loads((ROOT / "schemas/workflow-dsl.schema.json").read_text(encoding="utf-8"))
    try:
        jsonschema.Draft202012Validator.check_schema(schema)
        ok("схема — валидный Draft 2020-12")
    except Exception as e:  # noqa: BLE001
        fail(f"схема невалидна: {e}")
        return
    validator = jsonschema.Draft202012Validator(schema)
    for path in sorted((ROOT / "schemas/examples").glob("*.workflow.json")):
        instance = json.loads(path.read_text(encoding="utf-8"))
        errs = sorted(validator.iter_errors(instance), key=lambda e: list(e.path))
        if errs:
            for e in errs:
                fail(f"{path.name}: {'/'.join(map(str, e.path)) or '<root>'}: {e.message}")
        else:
            ok(f"{path.name} — валиден против схемы")


def validate_registry():
    print("== Реестр блоков ==")
    reg = json.loads((ROOT / "registry/block-catalog.json").read_text(encoding="utf-8"))
    blocks = reg["blocks"]
    m1 = [b for b in blocks if b.get("m1") is True]

    checks = [
        (reg["totalBlocks"] == len(blocks) == 202, f"totalBlocks = {len(blocks)} = 202"),
        (reg["m1Blocks"] == len(m1) == 45, f"m1Blocks = {len(m1)} = 45"),
        (len({b["id"] for b in blocks}) == 202, "202 id уникальны"),
        (len(reg["groups"]) == 20, "групп ровно 20"),
        (sum(g["count"] for g in reg["groups"].values()) == 202, "Σcount по группам = 202"),
        (sum(g["m1"] for g in reg["groups"].values()) == 45, "Σm1 по группам = 45"),
    ]
    per_group = Counter(b["group"] for b in blocks)
    checks.append((all(reg["groups"][g]["count"] == per_group[g] for g in reg["groups"]),
                    "число блоков в каждой группе совпадает с count"))
    per_m1 = Counter(b["group"] for b in m1)
    checks.append((all(reg["groups"][g]["m1"] == per_m1.get(g, 0) for g in reg["groups"]),
                    "число m1-блоков в каждой группе совпадает"))

    for passed, message in checks:
        (ok if passed else fail)(message)


def validate_marketplace():
    print("== Маркет блоков (§5.4 M4) ==")
    market = json.loads((ROOT / "registry/block-marketplace.json").read_text(encoding="utf-8"))
    entries = market["entries"]

    checks = [
        (isinstance(entries, list) and len(entries) >= 1, "записи есть"),
        (all(e.get("packageId") and e.get("version") and e.get("status") for e in entries),
         "packageId/version/status у каждой"),
        (all(e["status"] in ("verified", "rejected", "pending") for e in entries),
         "статусы из допустимых"),
        (all(e.get("checksum") for e in entries if e["status"] == "verified"),
         "verified ⇒ checksum"),
        (all(e.get("error") for e in entries if e["status"] == "rejected"),
         "rejected ⇒ причина"),
    ]
    for passed, message in checks:
        (ok if passed else fail)(message)


def validate_runtime_maturity():
    print("== Runtime-состав и maturity (§17) ==")
    runtime = json.loads((ROOT / "artifacts/runtime-blocks.json").read_text(encoding="utf-8"))
    types = set(runtime["types"])
    reg = json.loads((ROOT / "registry/block-catalog.json").read_text(encoding="utf-8"))
    l2 = {b["type"] for b in reg["blocks"] if b["maturity"] == "L2"}
    in_catalog = types & {b["type"] for b in reg["blocks"]}

    checks = [
        (runtime["count"] == len(types) == 148, f"runtime = {len(types)} = 148"),
        (l2 == in_catalog, "L2-множество совпадает с runtime-составом"),
        (len(l2) == len(in_catalog), f"L2 = {len(l2)}"),
        (len(types - {b['type'] for b in reg['blocks']}) <= 1, "вне каталога — только CUSTOM-пример"),
    ]
    for passed, message in checks:
        (ok if passed else fail)(message)


def validate_hw_certification():
    print("== HW-сертификация (§17 M4) ==")
    cert = json.loads((ROOT / "artifacts/hw-certification.json").read_text(encoding="utf-8"))
    blocks = cert["blocks"]
    ids = [b["id"] for b in blocks]

    checks = [
        (cert["environment"] == "simulator", "прогон против симулятора"),
        (cert["passed"] is True, "итоговый passed = true"),
        (len(blocks) == 10, f"блоков = {len(blocks)} = 10 (HW-01..10)"),
        (ids == [f"HW-{i:02d}" for i in range(1, 11)], "порядок/номера HW-01..HW-10"),
        (all(b["passed"] for b in blocks), "каждый блок прошёл"),
        (all(b.get("error") is None for b in blocks), "ошибок нет"),
        (all(b.get("version") == "1.0.0" and b.get("gateway") for b in blocks),
         "версия и шлюз у каждого"),
    ]
    for passed, message in checks:
        (ok if passed else fail)(message)

    reg = json.loads((ROOT / "registry/block-catalog.json").read_text(encoding="utf-8"))
    hw = {b["type"]: b for b in reg["blocks"] if b["group"] == "HW"}
    matched = all(
        b["type"] in hw and hw[b["type"]]["maturity"] == "L2" for b in blocks)
    (ok if matched else fail)("типы совпадают с реестром, maturity = L2")


if __name__ == "__main__":
    validate_schema_and_examples()
    validate_registry()
    validate_hw_certification()
    validate_marketplace()
    validate_runtime_maturity()
    print()
    if ERRORS:
        print(f"ИТОГ: {len(ERRORS)} ошибок")
        sys.exit(1)
    print("ИТОГ: артефакты валидны")
