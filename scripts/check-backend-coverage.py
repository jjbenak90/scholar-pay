#!/usr/bin/env python3
"""Merge Cobertura coverage reports from coverlet.collector and enforce line-coverage floors."""

from __future__ import annotations

import argparse
import glob
import os
import re
import sys
import xml.etree.ElementTree as ET
from dataclasses import dataclass, field

CONDITION_RATIO_RE = re.compile(r"\((\d+)/(\d+)\)")
PERCENT_RE = re.compile(r"([0-9]+(?:\.[0-9]+)?)%")


@dataclass
class LineRecord:
	hits: int = 0
	is_branch: bool = False
	branches_covered: int = 0
	branches_valid: int = 0
	conditions: dict[str, float] = field(default_factory=dict)


def parse_branch_counts(line_elem: ET.Element) -> tuple[int, int]:
	cond_cov = line_elem.attrib.get("condition-coverage", "")
	match = CONDITION_RATIO_RE.search(cond_cov)
	if match:
		return int(match.group(1)), int(match.group(2))
	return 0, 0


def merge_cobertura_files(
	paths: list[str],
) -> dict[str, dict[tuple[str, int], LineRecord]]:
	# package_name -> (filename, line_number) -> LineRecord
	packages: dict[str, dict[tuple[str, int], LineRecord]] = {}

	for path in paths:
		root = ET.parse(path).getroot()
		for pkg in root.findall("./packages/package"):
			pkg_name = pkg.attrib.get("name", "unknown")
			pkg_lines = packages.setdefault(pkg_name, {})

			for cls in pkg.findall("./classes/class"):
				filename = cls.attrib.get("filename", "")
				for line_elem in cls.findall("./lines/line"):
					line_no = int(line_elem.attrib["number"])
					hits = int(line_elem.attrib.get("hits", "0"))
					is_branch = (
						line_elem.attrib.get("branch", "false").lower() == "true"
					)

					key = (filename, line_no)
					rec = pkg_lines.get(key)
					if rec is None:
						rec = LineRecord()
						pkg_lines[key] = rec

					rec.hits += hits
					if is_branch:
						rec.is_branch = True
						covered, valid = parse_branch_counts(line_elem)
						rec.branches_valid = max(rec.branches_valid, valid)
						rec.branches_covered = max(rec.branches_covered, covered)

						for cond in line_elem.findall("./conditions/condition"):
							cond_id = cond.attrib.get("number", "0")
							pct_match = PERCENT_RE.search(
								cond.attrib.get("coverage", "0%")
							)
							pct = float(pct_match.group(1)) if pct_match else 0.0
							prev = rec.conditions.get(cond_id, 0.0)
							rec.conditions[cond_id] = max(prev, pct)

	# Recompute branch covered counts from merged per-condition percentages when available
	for pkg_lines in packages.values():
		for rec in pkg_lines.values():
			if rec.is_branch and rec.branches_valid > 0 and rec.conditions:
				avg_pct = sum(rec.conditions.values()) / len(rec.conditions)
				inferred = round((avg_pct / 100.0) * rec.branches_valid)
				rec.branches_covered = min(
					rec.branches_valid, max(rec.branches_covered, inferred)
				)

	return packages


def summarize_packages(
	packages: dict[str, dict[tuple[str, int], LineRecord]],
) -> tuple[list[tuple[str, int, int, int, int]], int, int, int, int]:
	rows: list[tuple[str, int, int, int, int]] = []
	total_lines_covered = 0
	total_lines_valid = 0
	total_branches_covered = 0
	total_branches_valid = 0

	for pkg_name in sorted(packages.keys()):
		lines = packages[pkg_name].values()
		lines_valid = len(packages[pkg_name])
		lines_covered = sum(1 for r in lines if r.hits > 0)
		branches_valid = sum(r.branches_valid for r in lines if r.is_branch)
		branches_covered = sum(r.branches_covered for r in lines if r.is_branch)

		rows.append(
			(
				pkg_name,
				lines_covered,
				lines_valid,
				branches_covered,
				branches_valid,
			)
		)
		total_lines_covered += lines_covered
		total_lines_valid += lines_valid
		total_branches_covered += branches_covered
		total_branches_valid += branches_valid

	return (
		rows,
		total_lines_covered,
		total_lines_valid,
		total_branches_covered,
		total_branches_valid,
	)


def rate_pct(covered: int, valid: int) -> float:
	if valid <= 0:
		return 0.0
	return (covered / valid) * 100.0


def write_merged_cobertura(
	output_path: str,
	packages: dict[str, dict[tuple[str, int], LineRecord]],
	rows: list[tuple[str, int, int, int, int]],
	total_lc: int,
	total_lv: int,
	total_bc: int,
	total_bv: int,
) -> None:
	os.makedirs(os.path.dirname(output_path) or ".", exist_ok=True)
	root = ET.Element(
		"coverage",
		{
			"line-rate": f"{(total_lc / total_lv) if total_lv else 0.0:.6f}",
			"branch-rate": f"{(total_bc / total_bv) if total_bv else 0.0:.6f}",
			"lines-covered": str(total_lc),
			"lines-valid": str(total_lv),
			"branches-covered": str(total_bc),
			"branches-valid": str(total_bv),
			"version": "1.0",
		},
	)
	pkgs_elem = ET.SubElement(root, "packages")

	for pkg_name, lc, lv, bc, bv in rows:
		pkg_elem = ET.SubElement(
			pkgs_elem,
			"package",
			{
				"name": pkg_name,
				"line-rate": f"{(lc / lv) if lv else 0.0:.6f}",
				"branch-rate": f"{(bc / bv) if bv else 0.0:.6f}",
			},
		)
		classes_elem = ET.SubElement(pkg_elem, "classes")
		by_file: dict[str, list[tuple[int, LineRecord]]] = {}
		for (filename, line_no), rec in packages[pkg_name].items():
			by_file.setdefault(filename, []).append((line_no, rec))

		for filename in sorted(by_file.keys()):
			file_lines = sorted(by_file[filename], key=lambda item: item[0])
			fl_valid = len(file_lines)
			fl_cov = sum(1 for _, r in file_lines if r.hits > 0)
			fb_valid = sum(r.branches_valid for _, r in file_lines if r.is_branch)
			fb_cov = sum(r.branches_covered for _, r in file_lines if r.is_branch)
			cls_elem = ET.SubElement(
				classes_elem,
				"class",
				{
					"name": filename,
					"filename": filename,
					"line-rate": f"{(fl_cov / fl_valid) if fl_valid else 0.0:.6f}",
					"branch-rate": f"{(fb_cov / fb_valid) if fb_valid else 0.0:.6f}",
				},
			)
			lines_elem = ET.SubElement(cls_elem, "lines")
			for line_no, rec in file_lines:
				attrs = {
					"number": str(line_no),
					"hits": str(rec.hits),
					"branch": "True" if rec.is_branch else "False",
				}
				if rec.is_branch and rec.branches_valid > 0:
					pct = round((rec.branches_covered / rec.branches_valid) * 100)
					attrs["condition-coverage"] = (
						f"{pct}% ({rec.branches_covered}/{rec.branches_valid})"
					)
				ET.SubElement(lines_elem, "line", attrs)

	tree = ET.ElementTree(root)
	ET.indent(tree, space="  ")
	tree.write(output_path, encoding="utf-8", xml_declaration=True)


def render_markdown(
	title: str,
	rows: list[tuple[str, int, int, int, int]],
	total_lc: int,
	total_lv: int,
	total_bc: int,
	total_bv: int,
	min_line: float,
) -> str:
	total_line_pct = rate_pct(total_lc, total_lv)
	total_branch_pct = rate_pct(total_bc, total_bv)
	lines = [
		f"## {title}",
		"",
		f"- **Total Line Coverage:** {total_line_pct:.2f}% ({total_lc}/{total_lv}, floor: {min_line:.2f}%)",
		f"- **Total Branch Coverage:** {total_branch_pct:.2f}% ({total_bc}/{total_bv})",
		"",
		"| Assembly | Line % | Branch % | Lines |",
		"| :--- | ---: | ---: | ---: |",
	]
	for pkg_name, lc, lv, bc, bv in rows:
		lines.append(
			f"| `{pkg_name}` | {rate_pct(lc, lv):.2f}% | {rate_pct(bc, bv):.2f}% | {lc}/{lv} |"
		)
	lines.append("")
	return "\n".join(lines)


def expand_inputs(patterns: list[str]) -> list[str]:
	found: list[str] = []
	for pattern in patterns:
		matches = sorted(glob.glob(pattern, recursive=True))
		if not matches:
			print(
				f"ERROR: No Cobertura coverage files matched pattern '{pattern}'.",
				file=sys.stderr,
			)
			sys.exit(1)
		found.extend(matches)
	return found


def main() -> int:
	parser = argparse.ArgumentParser()
	parser.add_argument("--title", default="Backend Code Coverage Summary")
	parser.add_argument("--inputs", nargs="+", required=True)
	parser.add_argument("--min-line", type=float, required=True)
	parser.add_argument("--require-modules", nargs="*", default=[])
	parser.add_argument("--output", default="")
	parser.add_argument("--summary-file", default="")
	args = parser.parse_args()

	files = expand_inputs(args.inputs)
	packages = merge_cobertura_files(files)
	rows, total_lc, total_lv, total_bc, total_bv = summarize_packages(packages)

	markdown = render_markdown(
		args.title, rows, total_lc, total_lv, total_bc, total_bv, args.min_line
	)
	print(markdown)

	if args.output:
		write_merged_cobertura(
			args.output, packages, rows, total_lc, total_lv, total_bc, total_bv
		)

	if args.summary_file:
		with open(args.summary_file, "a", encoding="utf-8") as handle:
			handle.write(markdown + "\n")

	missing = [m for m in args.require_modules if m not in packages]
	if missing:
		print(
			f"ERROR: Missing expected instrumented modules: {', '.join(missing)}",
			file=sys.stderr,
		)
		return 1

	total_line_pct = rate_pct(total_lc, total_lv)
	if total_line_pct < args.min_line:
		print(
			f"ERROR: Total line coverage {total_line_pct:.2f}% is below the required {args.min_line:.2f}% threshold.",
			file=sys.stderr,
		)
		return 1

	return 0


if __name__ == "__main__":
	sys.exit(main())
