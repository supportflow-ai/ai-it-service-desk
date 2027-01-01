"""Hồi quy runner chạy Category=R2Live; không kết nối R2 hoặc Docker thật."""
import contextlib
import importlib.util
import io
import os
import tempfile
import unittest
from pathlib import Path
from unittest.mock import patch

spec = importlib.util.spec_from_file_location("run_r2_tests", Path(__file__).parents[1] / "run_r2_tests.py")
runner = importlib.util.module_from_spec(spec)
spec.loader.exec_module(runner)


class R2TestRunnerTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.addCleanup(self.temp.cleanup)
        self.root = Path(self.temp.name)
        self.valid = {
            "R2_TEST__Endpoint": "https://test-account.r2.cloudflarestorage.com",
            "R2_TEST__AccessKeyId": "test-access-key",
            "R2_TEST__SecretAccessKey": "sentinel-private",
            "R2_TEST__Bucket": "servicedesk-r2-test",
        }

    def invoke(self, arguments, environment, file_contents=None, filename=".env"):
        if file_contents is not None:
            (self.root / filename).write_text(file_contents, encoding="utf-8")
        output = io.StringIO()
        with patch.object(runner, "ROOT", self.root), patch.dict(os.environ, environment, clear=True), \
                patch.object(runner.subprocess, "call", return_value=0) as call, \
                contextlib.redirect_stderr(output):
            status = runner.main(arguments)
        self.assertNotIn("sentinel-private", output.getvalue())
        return status, call, output.getvalue()

    def test_missing_r2_test_variables_fails_without_fallback_to_app_r2(self):
        app_only = {
            "R2__Endpoint": "https://app.r2.cloudflarestorage.com",
            "R2__AccessKeyId": "app-key",
            "R2__SecretAccessKey": "sentinel-private",
            "R2__Bucket": "app-bucket",
        }
        status, call, output = self.invoke(["--no-build"], app_only)
        self.assertEqual(status, 2)
        for key in runner.R2_TEST_KEYS:
            self.assertIn(key, output)
        call.assert_not_called()

    def test_invalid_endpoint_rejected_without_starting_tests(self):
        for bad in (
            "https://user:sentinel-private@test.r2.cloudflarestorage.com/path",
            "http://test.r2.cloudflarestorage.com",
            "https://:443",
        ):
            with self.subTest(bad=bad):
                invalid = {**self.valid, "R2_TEST__Endpoint": bad}
                status, call, output = self.invoke([], invalid)
                self.assertEqual(status, 2)
                self.assertIn("R2_TEST__Endpoint", output)
                call.assert_not_called()

    def test_app_variables_in_dotenv_are_not_leaked_to_child_process_and_trailing_slash_trimmed(self):
        dotenv = "\n".join([
            "Database__ConnectionString=Host=prod;Password=sentinel-private",
            "Jwt__SecretKey=sentinel-private-jwt",
            "Email__Smtp__Password=sentinel-private-smtp",
            "R2__SecretAccessKey=sentinel-private-app-r2",
            "R2_TEST__Endpoint=https://test-account.r2.cloudflarestorage.com/",
            "R2_TEST__AccessKeyId=test-access-key",
            "R2_TEST__SecretAccessKey=sentinel-private",
            "R2_TEST__Bucket=servicedesk-r2-test",
        ])
        status, call, _ = self.invoke(["--no-build"], {}, dotenv)
        self.assertEqual(status, 0)
        child_env = call.call_args.kwargs["env"]
        for app_key in ("Database__ConnectionString", "Jwt__SecretKey", "Email__Smtp__Password", "R2__SecretAccessKey"):
            self.assertNotIn(app_key, child_env)
        self.assertEqual(child_env["R2_TEST__Endpoint"], "https://test-account.r2.cloudflarestorage.com")

    def test_custom_env_file_supported_and_missing_explicit_file_fails(self):
        content = "\n".join(f"{k}={v}" for k, v in self.valid.items())
        env_path = self.root / ".env.r2-test"
        status, call, _ = self.invoke(["--env-file", str(env_path), "--no-build"], {}, content, ".env.r2-test")
        self.assertEqual(status, 0)
        command = call.call_args.args[0]
        self.assertIn("Category=R2Live", command)
        self.assertIn("--no-build", command)
        self.assertEqual(command[-2:], ["--", "RunConfiguration.TreatNoTestsAsError=true"])

        missing_status, missing_call, _ = self.invoke(["--env-file", str(self.root / "absent")], self.valid)
        self.assertEqual(missing_status, 1)
        missing_call.assert_not_called()

    def test_process_env_wins_file_case_insensitively_and_parent_unchanged(self):
        file_content = "\n".join(f"{k}={v}" for k, v in {**self.valid, "R2_TEST__Bucket": "from-file"}.items())
        parent = {"r2_test__bucket": "from-process"}
        with patch.object(runner, "ROOT", self.root), patch.dict(os.environ, parent, clear=True), \
                patch.object(runner.subprocess, "call", return_value=7) as call:
            snapshot = dict(os.environ)
            (self.root / ".env").write_text(file_content, encoding="utf-8")
            status = runner.main(["--", "--logger", "trx;LogFileName=r2-live.trx"])
            self.assertEqual(dict(os.environ), snapshot)
        self.assertEqual(status, 7)
        self.assertEqual(call.call_args.kwargs["env"]["R2_TEST__Bucket"], "from-process")
        self.assertEqual(call.call_args.args[0][-4:], [
            "--logger", "trx;LogFileName=r2-live.trx", "--", "RunConfiguration.TreatNoTestsAsError=true"
        ])

    def test_reuse_existing_runsettings_separator(self):
        _, call, _ = self.invoke(["--", "--", "RunConfiguration.MaxCpuCount=1"], self.valid)
        command = call.call_args.args[0]
        self.assertEqual(command.count("--"), 1)
        self.assertEqual(command[-2:], [
            "RunConfiguration.MaxCpuCount=1", "RunConfiguration.TreatNoTestsAsError=true"
        ])


if __name__ == "__main__":
    unittest.main()
