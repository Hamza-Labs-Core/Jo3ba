"""Check the Tartube inventory's structure and totals. Does not test product parity."""

from collections import Counter
from pathlib import Path
import re


REPORT = Path(__file__).resolve().parents[1] / "docs" / "TARTUBE-PARITY.md"
STATUSES = ("Mapped", "Partial", "Missing")


def check(text):
    summary, details = text.split("## Downloading\n", 1)
    details, _ = details.split("## Not in Tartube\n", 1)
    sections = ("## Downloading\n" + details).split("\n## ")
    ids = set()
    total = Counter()
    summary_lines = summary.splitlines()

    def verify_counts(label, counts):
        values = [sum(counts.values()), *(counts[k] for k in STATUSES)]
        line = "| " + label + " | " + " | ".join(map(str, values)) + " |"
        if summary_lines.count(line) != 1:
            raise ValueError(f"Expected summary row {line}")

    for section in sections:
        title, *lines = section.splitlines()
        title = title.removeprefix("## ")
        anchor = title.lower().replace(",", "").replace(" ", "-")
        counts = Counter()
        for line in lines:
            if not line.startswith("|") or line.startswith(("| ID |", "|---")):
                continue
            if not line.endswith("|"):
                raise ValueError(f"Incomplete row in {title}")
            key, feature, upstream, status, evidence, note = map(str.strip, line[1:-1].split("|"))
            if not re.fullmatch("[A-Z]{2}[1-9][0-9]*", key) or key in ids:
                raise ValueError(f"Invalid or duplicate ID {key}")
            if status not in STATUSES or not all((feature, upstream, evidence)):
                raise ValueError(f"Invalid status or incomplete evidence for {key}")
            if status != "Mapped" and not note:
                raise ValueError(f"Explain the gap for {key}")
            ids.add(key)
            counts[status] += 1
        verify_counts(f"[{title}](#{anchor})", counts)
        total.update(counts)

    verify_counts("**Total**", total)
    return total


if __name__ == "__main__":
    print(dict(check(REPORT.read_text(encoding="utf-8"))))
