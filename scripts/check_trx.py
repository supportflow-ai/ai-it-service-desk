"""Chặn báo cáo xanh khi runner không nạp được assembly kiểm thử."""
from pathlib import Path
from xml.etree import ElementTree


def verify(path):
    counters = ElementTree.parse(path).find("./{*}ResultSummary/{*}Counters")
    if counters is None:
        raise ValueError(f"{path} thiếu Counters")
    executed = int(counters.attrib["executed"])
    if executed < 1 or int(counters.attrib["passed"]) != executed or int(counters.attrib["failed"]):
        raise ValueError(f"{path} không đạt: {counters.attrib}")
    print(f"{path}: PASS {executed}")


if __name__ == "__main__":
    for project in ("Domain.Tests", "Application.Tests", "ArchitectureTests", "IntegrationTests"):
        verify(Path(f"tests/ServiceDesk.{project}/TestResults/unit.trx"))
    verify(Path("tests/ServiceDesk.IntegrationTests/TestResults/integration.trx"))
