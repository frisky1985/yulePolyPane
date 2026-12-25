#!/usr/bin/env python3
"""Build an import-friendly ASPICE traceability workbook and its PolyPane Markdown.

The workbook mirrors the sheet layout of the professional ASPICE 4.0 template
(one sheet per level, bilingual-ready columns) but moves the header to row 1,
removes merged cells and adds an explicit `id` / `kind` column so the built-in
Excel importer accepts it.

The Markdown adds what the importer cannot express: `links` between items.
Relation kinds are inferred from the source and target node kinds, following
the same expectations as PolyPane's process rules.
"""
from __future__ import annotations

import json
from pathlib import Path

from openpyxl import Workbook
from openpyxl.styles import Alignment, Font, PatternFill

ROOT = Path(__file__).resolve().parent

KIND_PROCESS = {
    "StakeholderRequirement": "SYS.1",
    "SystemRequirement": "SYS.2",
    "SystemArchitecture": "SYS.3",
    "SystemIntegrationTest": "SYS.4",
    "SystemQualificationTest": "SYS.5",
    "SoftwareRequirement": "SWE.1",
    "SoftwareArchitecture": "SWE.2",
    "SoftwareDetailedDesign": "SWE.3",
    "CodeUnit": "SWE.3",
    "UnitTest": "SWE.4",
    "SoftwareIntegrationTest": "SWE.5",
    "SoftwareQualificationTest": "SWE.6",
}

# (source kind, target kind) -> relation kind PolyPane expects.
RELATION_BY_KINDS = {
    ("StakeholderRequirement", "SystemRequirement"): "refines",
    ("SystemRequirement", "SystemArchitecture"): "allocated_to",
    ("SystemRequirement", "SystemQualificationTest"): "verified_by",
    ("SystemArchitecture", "SoftwareArchitecture"): "allocated_to",
    ("SystemArchitecture", "SystemIntegrationTest"): "verified_by",
    ("SoftwareRequirement", "SystemRequirement"): "allocated_to",
    ("SoftwareRequirement", "SoftwareArchitecture"): "implements",
    ("SoftwareRequirement", "SoftwareQualificationTest"): "verified_by",
    ("SoftwareArchitecture", "SoftwareDetailedDesign"): "implements",
    ("SoftwareArchitecture", "SoftwareIntegrationTest"): "verified_by",
    ("SoftwareDetailedDesign", "CodeUnit"): "implements",
    ("CodeUnit", "UnitTest"): "verified_by",
}

SHEETS = [
    ("涉众需求清单", "StakeholderRequirement"),
    ("系统需求清单", "SystemRequirement"),
    ("系统架构元素清单", "SystemArchitecture"),
    ("系统集成验证清单", "SystemIntegrationTest"),
    ("系统合格性验证清单", "SystemQualificationTest"),
    ("软件需求清单", "SoftwareRequirement"),
    ("软件架构元素清单", "SoftwareArchitecture"),
    ("软件详设清单", "SoftwareDetailedDesign"),
    ("代码单元清单", "CodeUnit"),
    ("软件单元验证清单", "UnitTest"),
    ("软件集成验证清单", "SoftwareIntegrationTest"),
    ("软件合格性验证清单", "SoftwareQualificationTest"),
]

N = []


def node(identifier, kind, title, owner, downstream=(), tests=(), status="approved", result=None):
    N.append(
        {
            "id": identifier,
            "kind": kind,
            "title": title,
            "owner": owner,
            "status": status,
            "downstream": list(downstream),
            "tests": list(tests),
            "result": result,
        }
    )


node("SYS1-001", "StakeholderRequirement", "整车安全法规对车窗防夹的要求", "王强", downstream=["SYS2-001"])
node("SYS2-001", "SystemRequirement", "防夹力限制", "张伟", downstream=["SYS3-001"], tests=["SYS5-001"])
node("SYS2-002", "SystemRequirement", "防夹反转响应时间", "张伟", downstream=["SYS3-001"], tests=["SYS5-002"])
node("SYS2-003", "SystemRequirement", "手动上升与下降控制", "张伟", downstream=["SYS3-002"], tests=["SYS5-003"])
node("SYS2-004", "SystemRequirement", "故障诊断与降级", "张伟", downstream=["SYS3-003"], tests=["SYS5-004"])
node("SYS3-001", "SystemArchitecture", "防夹检测与反转控制架构", "李娜", downstream=["SWE2-001"], tests=["SYS4-001"])
node("SYS3-002", "SystemArchitecture", "电机驱动架构", "李娜", downstream=["SWE2-002"], tests=["SYS4-002"])
node("SYS3-003", "SystemArchitecture", "诊断与降级架构", "李娜", downstream=["SWE2-003"], tests=["SYS4-003"])
node("SYS4-001", "SystemIntegrationTest", "防夹控制集成测试", "陈晨", result="passed")
node("SYS4-002", "SystemIntegrationTest", "电机驱动集成测试", "陈晨", result="passed")
node("SYS4-003", "SystemIntegrationTest", "诊断集成测试", "陈晨", result="passed")
node("SYS5-001", "SystemQualificationTest", "防夹力合格性测试", "陈晨", result="passed")
node("SYS5-002", "SystemQualificationTest", "反转响应合格性测试", "陈晨", result="passed")
node("SYS5-003", "SystemQualificationTest", "手动控制合格性测试", "陈晨", result="passed")
node("SYS5-004", "SystemQualificationTest", "诊断降级合格性测试", "陈晨", result="passed")
node(
    "SWE1-001",
    "SoftwareRequirement",
    "防夹力阈值计算",
    "赵敏",
    downstream=["SYS2-001", "SWE2-001"],
    tests=["SWE6-001"],
)
node(
    "SWE1-002",
    "SoftwareRequirement",
    "反转电机控制",
    "赵敏",
    downstream=["SYS2-002", "SWE2-001"],
    tests=["SWE6-001"],
)
node(
    "SWE1-003",
    "SoftwareRequirement",
    "手动开关处理",
    "赵敏",
    downstream=["SYS2-003", "SWE2-002"],
    tests=["SWE6-002"],
)
node(
    "SWE1-004",
    "SoftwareRequirement",
    "故障诊断上报",
    "赵敏",
    downstream=["SYS2-004", "SWE2-003"],
    status="in_review",
)
node("SWE2-001", "SoftwareArchitecture", "防夹控制器组件", "孙浩", downstream=["SWE3-001"], tests=["SWE5-001"])
node("SWE2-002", "SoftwareArchitecture", "电机驱动组件", "孙浩", downstream=["SWE3-002"], tests=["SWE5-002"])
node("SWE2-003", "SoftwareArchitecture", "诊断组件", "孙浩", downstream=["SWE3-003"], tests=["SWE5-003"])
node("SWE3-001", "SoftwareDetailedDesign", "阈值与反转算法详设", "周洁", downstream=["CU-001"])
node("SWE3-002", "SoftwareDetailedDesign", "电机驱动详设", "周洁", downstream=["CU-002"])
node("SWE3-003", "SoftwareDetailedDesign", "诊断状态机详设", "周洁")
node("CU-001", "CodeUnit", "阈值与反转算法实现", "吴磊", tests=["SWE4-001"])
node("CU-002", "CodeUnit", "电机驱动实现", "吴磊", tests=["SWE4-002"])
node("SWE4-001", "UnitTest", "算法单元测试", "吴磊", result="passed")
node("SWE4-002", "UnitTest", "驱动单元测试", "吴磊", result="passed")
node("SWE5-001", "SoftwareIntegrationTest", "防夹控制器集成测试", "陈晨", result="passed")
node("SWE5-002", "SoftwareIntegrationTest", "电机驱动集成测试", "陈晨", result="passed")
node("SWE5-003", "SoftwareIntegrationTest", "诊断组件集成测试", "陈晨", result="passed")
node("SWE6-001", "SoftwareQualificationTest", "防夹与反转软件合格性测试", "陈晨", result="passed")
node("SWE6-002", "SoftwareQualificationTest", "手动控制软件合格性测试", "陈晨", result="passed")

BY_ID = {item["id"]: item for item in N}

for item in N:
    for target in item["downstream"] + item["tests"]:
        if target not in BY_ID:
            raise SystemExit(f"{item['id']} points at unknown {target}")
        expected = RELATION_BY_KINDS.get((item["kind"], BY_ID[target]["kind"]))
        if expected is None:
            raise SystemExit(
                f"no relation rule for {item['kind']} -> {BY_ID[target]['kind']} ({item['id']} -> {target})"
            )


def write_workbook(path: Path) -> None:
    workbook = Workbook()
    workbook.remove(workbook.active)
    header_fill = PatternFill("solid", fgColor="DDEBF7")
    for sheet_name, kind in SHEETS:
        sheet = workbook.create_sheet(sheet_name)
        header = ["id", "title", "kind", "status", "owner", "下游元素", "测试用例"]
        sheet.append(header)
        for cell in sheet[1]:
            cell.font = Font(bold=True)
            cell.fill = header_fill
            cell.alignment = Alignment(horizontal="center")
        for item in (entry for entry in N if entry["kind"] == kind):
            sheet.append(
                [
                    item["id"],
                    item["title"],
                    item["kind"],
                    item["status"],
                    item["owner"],
                    "; ".join(item["downstream"]),
                    "; ".join(item["tests"]),
                ]
            )
        for column, width in zip("ABCDEFG", (14, 34, 26, 11, 10, 24, 20), strict=True):
            sheet.column_dimensions[column].width = width
        sheet.freeze_panes = "A2"
    workbook.save(path)


def write_markdown(path: Path) -> None:
    lines = [
        "# 车窗防夹项目追溯（由 ASPICE 模板转换）",
        "",
        "本文件由 `convert.py` 从导入友好的 `.xlsx` 生成：节点来自清单行，关系由上下游与测试用例列推断。",
        "",
    ]
    for sheet_name, kind in SHEETS:
        lines.append(f"## {sheet_name}")
        lines.append("")
        lines.append("| id | title | kind | status | owner |")
        lines.append("| --- | --- | --- | --- | --- |")
        for item in (entry for entry in N if entry["kind"] == kind):
            lines.append(
                f"| {item['id']} | {item['title']} | {item['kind']} | {item['status']} | {item['owner']} |"
            )
        lines.append("")
        for item in (entry for entry in N if entry["kind"] == kind):
            links = []
            for target in item["downstream"] + item["tests"]:
                relation = RELATION_BY_KINDS[(item["kind"], BY_ID[target]["kind"])]
                links.append({"type": relation, "target": target})
            attributes = {"status": item["status"], "owner": item["owner"]}
            if item["kind"] in {
                "SystemIntegrationTest",
                "SystemQualificationTest",
                "UnitTest",
                "SoftwareIntegrationTest",
                "SoftwareQualificationTest",
            }:
                attributes["verification"] = "test"
                attributes["result"] = item["result"] or "passed"
            declaration = {
                "id": item["id"],
                "kind": item["kind"],
                "processes": [KIND_PROCESS[item["kind"]]],
                "title": item["title"],
                "attributes": attributes,
                "links": links,
            }
            lines.append("```polypane")
            lines.append(json.dumps(declaration, ensure_ascii=False, indent=2))
            lines.append("```")
            lines.append("")
    path.write_text("\n".join(lines) + "\n", encoding="utf-8")


if __name__ == "__main__":
    write_workbook(ROOT / "traceability.xlsx")
    write_markdown(ROOT / "traceability.md")
    print(f"nodes={len(N)}")
    print(f"relations={sum(len(item['downstream']) + len(item['tests']) for item in N)}")
