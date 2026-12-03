"""HaMi11: execute only locally approved, hash-pinned PowerShell scripts."""
import hashlib
import os
from pathlib import Path
import re
import stat
import subprocess
import tempfile
import threading

import win32con
import win32file
from mcp.server import MCPServer

ROOT = Path(__file__).resolve().parent
APPROVED = ROOT / "approved"
ALLOWLIST = ROOT / "approved-sha256.txt"
PWSH = Path(r"C:\Program Files\PowerShell\7\pwsh.exe")
HASH = re.compile(r"[0-9a-f]{64}", re.ASCII)
LOCK = threading.Lock()
TIMEOUT_SECONDS = 120
OUTPUT_LIMIT = 16384

mcp = MCPServer("HaMi11 Verification")


def regular_local_file(path: Path) -> bool:
    info = path.lstat()
    return (
        stat.S_ISREG(info.st_mode)
        and not info.st_file_attributes & stat.FILE_ATTRIBUTE_REPARSE_POINT
        and info.st_nlink == 1
    )


def output_text(stream) -> str:
    stream.seek(0)
    data = stream.read(OUTPUT_LIMIT + 1)
    return data[:OUTPUT_LIMIT].decode("utf-8", errors="replace") + (
        "\n[output truncated]" if len(data) > OUTPUT_LIMIT else ""
    )


@mcp.tool()
def run_approved_verification(sha256: str) -> dict:
    """Execute one locally authorized PowerShell verification script by SHA-256.
    Changes may occur. Requires operator approval; never retry an uncertain run.
    No script text, path, command or arguments are accepted.
    """
    digest = sha256.lower()
    if not HASH.fullmatch(digest):
        return {"status": "denied", "reason": "invalid_sha256"}

    if not LOCK.acquire(blocking=False):
        return {"status": "denied", "reason": "verification_busy"}
    try:
        try:
            if not regular_local_file(ALLOWLIST):
                return {"status": "denied", "reason": "invalid_allowlist"}
            allowed = ALLOWLIST.read_text(encoding="utf-8-sig").splitlines()
            if digest not in allowed:
                return {"status": "denied", "reason": "not_approved"}

            if APPROVED.resolve() != APPROVED or (
                APPROVED.lstat().st_file_attributes & stat.FILE_ATTRIBUTE_REPARSE_POINT
            ):
                return {"status": "denied", "reason": "invalid_approved_directory"}
            script = APPROVED / (digest + ".ps1")
            if not regular_local_file(script):
                return {"status": "denied", "reason": "invalid_script_file"}

            # Deny concurrent writes/deletion while hashing and executing.
            handle = win32file.CreateFile(
                str(script), win32con.GENERIC_READ, win32con.FILE_SHARE_READ,
                None, win32con.OPEN_EXISTING,
                0x00200000, None,
            )
        except (OSError, ValueError):
            return {"status": "denied", "reason": "approval_or_script_unavailable"}

        try:
            if hashlib.sha256(script.read_bytes()).hexdigest() != digest:
                return {"status": "denied", "reason": "hash_mismatch"}
            if not PWSH.is_file():
                return {"status": "denied", "reason": "pwsh_not_found"}

            # Do not pass runtime keys or other inherited credentials.
            env = {
                name: os.environ[name]
                for name in ("SystemRoot", "WINDIR", "TEMP", "TMP", "USERPROFILE",
                             "LOCALAPPDATA", "APPDATA", "COMSPEC")
                if name in os.environ
            }
            env["PATH"] = str(PWSH.parent) + r";C:\Windows\System32;C:\Windows"
            with tempfile.TemporaryFile() as out, tempfile.TemporaryFile() as err:
                try:
                    result = subprocess.run(
                        [str(PWSH), "-NoLogo", "-NoProfile", "-NonInteractive",
                         "-File", str(script)],
                        cwd=ROOT, env=env, stdin=subprocess.DEVNULL,
                        stdout=out, stderr=err, timeout=TIMEOUT_SECONDS,
                        shell=False, check=False,
                    )
                except subprocess.TimeoutExpired:
                    return {
                        "status": "timeout_effect_unknown", "sha256": digest,
                        "exit_code": None, "stdout": output_text(out),
                        "stderr": output_text(err), "retry_allowed": False,
                    }
                except OSError:
                    return {"status": "launch_failed_effect_unknown",
                            "sha256": digest, "retry_allowed": False}

                return {
                    "status": "completed", "sha256": digest,
                    "exit_code": result.returncode, "stdout": output_text(out),
                    "stderr": output_text(err),
                }
        finally:
            handle.Close()
    finally:
        LOCK.release()


if __name__ == "__main__":
    mcp.run()
