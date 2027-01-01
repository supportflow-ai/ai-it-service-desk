"""Nạp cấu hình test R2 riêng và chạy nhóm kiểm thử Category=R2Live; không fallback sang R2__* của ứng dụng."""
import argparse
import os
import subprocess
import sys
from pathlib import Path
from urllib.parse import urlsplit

SCRIPT_DIR = Path(__file__).resolve().parent
if str(SCRIPT_DIR) not in sys.path:
    sys.path.insert(0, str(SCRIPT_DIR))

import run_backend

ROOT = run_backend.ROOT
R2_TEST_KEYS = (
    "R2_TEST__Endpoint",
    "R2_TEST__AccessKeyId",
    "R2_TEST__SecretAccessKey",
    "R2_TEST__Bucket",
)
CANONICAL_R2_TEST = {key.casefold(): key for key in R2_TEST_KEYS}


def normalize_r2_test(values):
    return {CANONICAL_R2_TEST.get(key.casefold(), key): value for key, value in values.items()}


def configuration_errors(environment):
    errors = []
    for key in R2_TEST_KEYS:
        value = environment.get(key, "").strip()
        if not value or "SET_LOCALLY" in value.upper() or "CHANGE_ME" in value.upper():
            errors.append(f"Thiếu hoặc còn giá trị mẫu: {key}.")
    endpoint = environment.get("R2_TEST__Endpoint", "").strip()
    if endpoint and not any("R2_TEST__Endpoint" in e for e in errors):
        parsed = urlsplit(endpoint)
        if (
            parsed.scheme != "https"
            or not parsed.hostname
            or parsed.username is not None
            or parsed.password is not None
            or parsed.path not in ("", "/")
            or parsed.query
            or parsed.fragment
        ):
            errors.append("Cấu hình không hợp lệ: R2_TEST__Endpoint phải là origin HTTPS hợp lệ.")
    return errors


def build_child_environment(path, inherited):
    loaded = run_backend.load_environment(path, inherited) if path is not None else run_backend.normalize(inherited)
    normalized_r2_test = normalize_r2_test(loaded)
    r2_test_values = {key: normalized_r2_test.get(key, "") for key in R2_TEST_KEYS if key in normalized_r2_test}
    errors = configuration_errors(r2_test_values)
    if errors:
        return None, errors
    child_env = {k: v for k, v in inherited.items() if k.casefold() not in CANONICAL_R2_TEST}
    for key in R2_TEST_KEYS:
        value = r2_test_values[key].strip()
        if key == "R2_TEST__Endpoint":
            value = value.rstrip("/")
        child_env[key] = value
    return child_env, []


def main(argv=None):
    parser = argparse.ArgumentParser(description="Chạy kiểm thử Category=R2Live với R2_TEST__*; không fallback sang R2__*.")
    parser.add_argument("--env-file", type=Path, help="Mặc định đọc .env tại gốc repo nếu có (ví dụ: .env.r2-test).")
    parser.add_argument("--no-build", action="store_true", help="Chỉ dùng sau build Release thành công.")
    parser.add_argument("arguments", nargs=argparse.REMAINDER, help="Tham số bổ sung chuyển cho dotnet test.")
    args = parser.parse_args(argv)
    try:
        path = args.env_file.resolve() if args.env_file else ROOT / ".env"
        source_path = path if (args.env_file or path.exists()) else None
        environment, errors = build_child_environment(source_path, dict(os.environ))
        if errors:
            print("\n".join(errors), file=sys.stderr)
            print(
                "Cần cấu hình đủ bốn biến R2_TEST__* (bucket test riêng, không fallback từ R2__*); không gửi bí mật trong chat.",
                file=sys.stderr,
            )
            return 2
        extra = list(args.arguments)
        if extra and extra[0] == "--":
            extra = extra[1:]
        command = [
            "dotnet",
            "test",
            str(ROOT / "tests/ServiceDesk.IntegrationTests"),
            "-c",
            "Release",
            "--filter",
            "Category=R2Live",
        ]
        if args.no_build:
            command.append("--no-build")
        command.extend(extra)
        # VSTest có thể trả 0 khi không nạp được DLL và không phát hiện ca nào.
        if "--" not in extra:
            command.append("--")
        command.append("RunConfiguration.TreatNoTestsAsError=true")
        return subprocess.call(command, cwd=ROOT, env=environment)
    except FileNotFoundError:
        print("Không tìm thấy tệp --env-file hoặc công cụ dotnet; kiểm tra đường dẫn và .NET SDK.", file=sys.stderr)
        return 1
    except (OSError, ValueError, UnicodeError):
        print("Không đọc được cấu hình môi trường: kiểm tra KEY=value, dấu nháy và UTF-8; không in nội dung bí mật.",
              file=sys.stderr)
        return 1
    except KeyboardInterrupt:
        return 130


if __name__ == "__main__":
    sys.stdout.reconfigure(encoding="utf-8")
    sys.stderr.reconfigure(encoding="utf-8")
    raise SystemExit(main())
