"""Kiểm tra quy tắc .editorconfig trên toàn bộ mã nguồn đã theo dõi."""
import re
import subprocess
from pathlib import Path

EXTENSIONS = {".cs", ".ts", ".tsx", ".js", ".mjs", ".css", ".py", ".yml", ".yaml"}
# Không sửa migration đã phát hành. CI vẫn chạy diff --check trên mọi dòng mới.
HISTORICAL = {"src/backend/Platform/Persistence/Migrations/20260918_AddTicketTable.cs": {28, 70}}


def check(name, data):
    text = data.decode("utf-8-sig")
    if text and not text.endswith("\n"):
        yield f"{name}: thiếu xuống dòng cuối tệp"
    for number, line in enumerate(text.splitlines(), 1):
        if re.match(r"^ *\t", line):
            yield f"{name}:{number}: thụt dòng bằng tab"
        if line.endswith((" ", "\t")) and number not in HISTORICAL.get(name, ()):
            yield f"{name}:{number}: khoảng trắng cuối dòng"


def main():
    root = Path(__file__).resolve().parents[1]
    entries = subprocess.check_output(["git", "ls-files", "--eol", "-z"], cwd=root)
    errors = []
    count = 0
    for item in entries.decode("utf-8").split("\0"):
        if not item:
            continue
        meta, name = item.split("\t", 1)
        if Path(name).suffix not in EXTENSIONS:
            continue
        count += 1
        if meta.startswith(("i/crlf", "i/mixed")):
            errors.append(f"{name}: Git cần lưu LF")
        errors.extend(check(name, (root / name).read_bytes()))
    if errors or not count:
        raise SystemExit("\n".join(errors) or "Không có mã nguồn để kiểm tra")
    print(f"Định dạng đạt trên {count} tệp")


if __name__ == "__main__":
    main()
