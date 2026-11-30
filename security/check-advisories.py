"""Fail the security gate on high or critical findings or unreadable input."""

import json
from pathlib import Path
import sys


def trivy_findings(report):
    if report["SchemaVersion"] < 2 or not report.get("ArtifactName"):
        raise ValueError("Invalid Trivy report.")
    required_class = {"container_image": "os-pkgs", "filesystem": "lang-pkgs"}.get(report.get("ArtifactType"))
    results = report.get("Results")
    if not isinstance(results, list) or not required_class or not any(
        result.get("Class") == required_class
        and isinstance(result.get("Packages"), list)
        and result["Packages"]
        for result in results
    ):
        raise ValueError("Trivy did not report a package inventory for the scanned artifact.")
    for result in results:
        yield from result.get("Vulnerabilities", ())
        yield from result.get("Misconfigurations", ())


def nuget_findings(report):
    projects = report["projects"]
    if not projects:
        raise ValueError("NuGet reported no projects.")
    for project in projects:
        for problem in project.get("problems", ()):
            raise ValueError(f"NuGet reported a project problem with code {problem.get('code', 'unknown')}.")
        for framework in project.get("frameworks", ()):
            for key in ("topLevelPackages", "transitivePackages"):
                for package in framework.get(key, ()):
                    for advisory in package.get("vulnerabilities", ()):
                        yield {"Severity": advisory["severity"], "ID": advisory["advisoryurl"]}


def main(kind, paths):
    if not paths:
        raise ValueError("Provide at least one security report.")
    parser = {"trivy": trivy_findings, "nuget": nuget_findings}[kind]
    failed = False
    for path in paths:
        report = json.loads(Path(path).read_text(encoding="utf-8"))
        for finding in parser(report):
            if finding["Severity"].upper() in {"HIGH", "CRITICAL"}:
                print(f"{Path(path).name}: {finding['Severity']} {finding.get('VulnerabilityID', finding.get('ID'))}")
                failed = True
    return int(failed)


if __name__ == "__main__":
    try:
        sys.exit(main(sys.argv[1], sys.argv[2:]))
    except (KeyError, OSError, ValueError) as error:
        print(f"Invalid security report: {error}", file=sys.stderr)
        sys.exit(2)
