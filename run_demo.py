"""Build and exercise the .NET ledger against one disposable local PostgreSQL container."""

import argparse
from contextlib import contextmanager
from hashlib import sha256
import json
import os
from pathlib import Path
import re
import secrets
import shutil
import subprocess
import tempfile
import time


ROOT = Path(__file__).resolve().parent
CONTEXT = "desktop-linux"
ENGINE = "npipe:////./pipe/dockerDesktopLinuxEngine"
IMAGE = "postgres:17"
CREDENTIAL_ENV = ("POSTGRES_USER", "POSTGRES_DB", "POSTGRES_PASSWORD", "RETRY_LEDGER_USER",
                  "RETRY_LEDGER_PASSWORD", "RETRY_LEDGER_PORT")
FILES = ("RetryLedger.csproj", "NuGet.Config", "global.json", "Program.cs", "CheckoutHost.cs", "Ledger.cs", "Payload.cs")
EXPECTED_LINES = [
    ("000701", "response-drop-07", "Réception été", 21430),
    ("000702", "response-drop-07", "Crédit pour retour", -1105),
    ("000703", "concurrent-post-07", "Standard freight", 5725),
    ("000704", "concurrent-post-07", "Shelf units", 12117),
    ("000705", "rollback-retry-07", "Kit assemblé", 30100),
    ("000706", "rollback-retry-07", "Rückgabe", -4145),
]
RECEIPTS = {
    "response-drop-07": ("lost-response.tsv", 20325),
    "concurrent-post-07": ("concurrent.tsv", 17842),
    "rollback-retry-07": ("rollback.tsv", 25955),
}


def require(ok, reason):
    if not ok:
        raise RuntimeError(reason)


def milliseconds(started):
    return round((time.perf_counter_ns() - started) / 1_000_000, 2)


class Runner:
    def __init__(self, scratch, stop_file):
        self.stop_file = stop_file
        self.scratch = scratch
        self.env = dict(os.environ)
        for key in CREDENTIAL_ENV:
            self.env.pop(key, None)
        self.env.update({
            "DOTNET_CLI_HOME": str(scratch / "sdk-home"),
            "DOTNET_CLI_TELEMETRY_OPTOUT": "1",
            "DOTNET_NOLOGO": "1",
            "DOTNET_GENERATE_ASPNET_CERTIFICATE": "false",
            "DOTNET_SKIP_FIRST_TIME_EXPERIENCE": "1",
            "DOTNET_CLI_DO_NOT_USE_MSBUILD_SERVER": "1",
            "MSBUILDDISABLENODEREUSE": "1",
            "NUGET_PACKAGES": str(scratch / "nuget"),
            "NUGET_HTTP_CACHE_PATH": str(scratch / "nuget-http"),
            "NUGET_PLUGINS_CACHE_PATH": str(scratch / "nuget-plugins"),
            "TEMP": str(scratch), "TMP": str(scratch), "TMPDIR": str(scratch),
        })

    def active(self):
        if self.stop_file and self.stop_file.exists():
            raise RuntimeError("Stopped by the workstation guard.")

    def call(self, args, timeout=12, *, stdin=None, env=None, at=None, check=True, cleanup=False):
        if not cleanup:
            self.active()
        if cleanup:
            completed = subprocess.run(args, cwd=at or self.scratch, env=env or self.env,
                                       input=stdin, capture_output=True, timeout=timeout)
        else:
            closed = time.monotonic() + timeout
            with subprocess.Popen(args, cwd=at or self.scratch, env=env or self.env,
                                  stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.PIPE) as process:
                first = True
                try:
                    while True:
                        self.active()
                        remaining = closed - time.monotonic()
                        if remaining <= 0:
                            raise TimeoutError(f"{args[0]} exceeded its bounded run time.")
                        try:
                            out, err = process.communicate(input=stdin if first else None, timeout=min(.25, remaining))
                            completed = subprocess.CompletedProcess(args, process.returncode, out, err)
                            break
                        except subprocess.TimeoutExpired:
                            first = False
                finally:
                    if process.poll() is None:
                        process.kill()
                        process.wait(timeout=4)
        if check and completed.returncode:
            # Diagnostics stay local. Never print a connection string or an environment dump.
            output = (completed.stderr or completed.stdout).decode("utf-8", errors="replace")
            raise RuntimeError(f"{args[0]} {args[1]} failed: {output.strip()[-3500:]}")
        return completed

    def docker(self, *args, **kwargs):
        return self.call(["docker", "--context", CONTEXT, *args], **kwargs)

    def text(self, *args, **kwargs):
        return self.docker(*args, **kwargs).stdout.decode("utf-8").strip()

    def build(self, work):
        for name in FILES:
            shutil.copyfile(ROOT / name, work / name)
        shutil.copytree(ROOT / "fixtures", work / "fixtures")
        sdk = self.call(["dotnet", "--version"], at=work).stdout.decode("utf-8").strip()
        require(sdk.startswith("8."), "Expected .NET SDK 8.")
        self.call(["dotnet", "restore", "RetryLedger.csproj", "--configfile", "NuGet.Config", "--disable-parallel"],
                  timeout=42, at=work)
        self.call(["dotnet", "build", "RetryLedger.csproj", "-c", "Release", "--no-restore",
                   "-m:1", "-nodeReuse:false", "-p:UseSharedCompilation=false"], timeout=32, at=work)
        return sdk

    @contextmanager
    def database(self):
        context = self.text("context", "inspect", CONTEXT, "--format", "{{.Endpoints.docker.Host}}")
        require(context == ENGINE, "Expected the local Docker Desktop Linux named pipe.")
        image = self.text("image", "inspect", IMAGE, "--format", "{{.Id}}")
        require(bool(re.fullmatch(r"sha256:[0-9a-f]{64}", image)), "Expected the already cached PostgreSQL image.")
        nonce = secrets.token_hex(12)
        container = "retry-ledger-" + nonce
        network = container + "-net"
        user = "ledger_" + nonce
        password = secrets.token_hex(24)
        container_env = {**self.env, "POSTGRES_USER": user, "POSTGRES_DB": user, "POSTGRES_PASSWORD": password}

        try:
            self.docker("network", "create", "--driver=bridge", "--label", f"demo.owner={container}", network)
            self.docker(
                "run", "--detach", "--name", container, "--label", f"demo.owner={container}", "--pull=never",
                "--network", network, "--publish", "127.0.0.1::5432/tcp", "--user=postgres", "--read-only",
                "--cap-drop=ALL", "--security-opt=no-new-privileges=true", "--cpus=1",
                "--memory=384m", "--memory-swap=384m", "--pids-limit=64",
                "--tmpfs", "/var/lib/postgresql/data:rw,nosuid,noexec,size=192m,uid=999,gid=999,mode=0700",
                "--tmpfs", "/var/run/postgresql:rw,nosuid,noexec,size=8m,uid=999,gid=999,mode=0770",
                "--tmpfs", "/tmp:rw,nosuid,noexec,size=8m,mode=1777",
                "-e", "POSTGRES_USER", "-e", "POSTGRES_DB", "-e", "POSTGRES_PASSWORD",
                "-e", "POSTGRES_INITDB_ARGS=--auth-host=scram-sha-256 --auth-local=trust",
                IMAGE, "postgres", "-c", "shared_buffers=32MB", "-c", "max_connections=12",
                "-c", "statement_timeout=7000", "-c", "lock_timeout=5000",
                env=container_env, timeout=20,
            )
            config = json.loads(self.text("inspect", container, "--format", "{{json .HostConfig}}"))
            ports = json.loads(self.text("inspect", container, "--format", "{{json .NetworkSettings.Ports}}"))
            mounts = json.loads(self.text("inspect", container, "--format", "{{json .Mounts}}"))
            attached = json.loads(self.text("inspect", container, "--format", "{{json .NetworkSettings.Networks}}"))
            require(set(ports) == {"5432/tcp"} and len(ports["5432/tcp"]) == 1 and
                    ports["5432/tcp"][0]["HostIp"] == "127.0.0.1",
                    "Expected one PostgreSQL binding on local IPv4 only.")
            port = int(ports["5432/tcp"][0]["HostPort"])
            require(1024 <= port <= 65535 and port != 5432, "Expected a temporary PostgreSQL port.")
            require(set(attached) == {network} and config["NetworkMode"] == network
                    and not config["Privileged"] and not config.get("Binds") and
                    all(item["Type"] == "tmpfs" for item in mounts) and config["ReadonlyRootfs"]
                    and config["Memory"] == 384 * 1024 * 1024 and config["MemorySwap"] == config["Memory"]
                    and config["NanoCpus"] == 1_000_000_000 and config["PidsLimit"] == 64
                    and config.get("CapDrop") == ["ALL"],
                    "Container did not match the approved isolation and resource configuration.")

            expiry = time.monotonic() + 18
            while time.monotonic() < expiry:
                ready = self.docker("exec", "--user", "postgres", container, "sh", "-c",
                                    'test "$(cat /proc/1/comm)" = postgres && pg_isready -q -h /var/run/postgresql',
                                    check=False, timeout=4)
                if ready.returncode == 0:
                    break
                time.sleep(.25)
            else:
                raise RuntimeError("PostgreSQL did not become ready within 18 seconds.")

            sql = ("exec", "-i", "--user=postgres", container, "psql", "-X", "-qAt", "-v",
                   "ON_ERROR_STOP=1", "-h", "/var/run/postgresql", "-U", user, "-d", user)
            self.docker(*sql, stdin=(ROOT / "schema.sql").read_bytes())
            postgres_version = self.docker(*sql, stdin=b"SHOW server_version;\n").stdout.decode("utf-8").strip()
            yield sql, {
                **self.env, "RETRY_LEDGER_PORT": str(port), "RETRY_LEDGER_USER": user, "RETRY_LEDGER_PASSWORD": password,
            }, {
                "postgres_version": postgres_version, "cached_image": image, "database_port_binding": "IPv4 loopback",
                "private_bridge": True, "host_mounts": 0, "read_only_root": True, "tmpfs_database": True,
                "memory_cap_mib": 384, "cpu_cap": 1, "pid_cap": 64,
            }
        finally:
            failure = None
            for kind, name in (("container", container), ("network", network)):
                found = self.docker(kind, "inspect", name,
                                    "--format", '{{index .Config.Labels "demo.owner"}}' if kind == "container"
                                    else '{{index .Labels "demo.owner"}}', check=False, cleanup=True)
                if found.returncode == 0:
                    require(found.stdout.decode("utf-8").strip() == container, "Refusing cleanup of unowned resources.")
                    remove = (kind, "rm", "--force", "--volumes", name) if kind == "container" else (kind, "rm", name)
                    deleted = self.docker(*remove, cleanup=True, check=False)
                    if deleted.returncode:
                        failure = kind
            if failure:
                raise RuntimeError(f"Could not remove the owned {failure}.")
            for kind in ("container", "network"):
                extra = ["--all"] if kind == "container" else []
                require(not self.text(kind, "ls", *extra, "--filter", f"label=demo.owner={container}",
                                      "--format", "{{.ID}}", cleanup=True),
                        f"An owned {kind} remains after cleanup.")


def audit_db(snapshot):
    """Compare independent psql output with original bytes and a literal answer key."""
    rows = [tuple(item[key] for key in ("invoice_key", "receipt_key", "label", "cents")) for item in snapshot["lines"]]
    require(rows == EXPECTED_LINES, "PostgreSQL line keys, Unicode labels or cents disagree.")
    require(len(snapshot["receipts"]) == len(RECEIPTS), "Unexpected receipt count.")
    require(snapshot["outbox"] == [{"event_name": "receipt.accepted", "receipt_key": key} for key in sorted(RECEIPTS)],
            "The committed outbox differs from the expected one event per receipt.")
    evidence = []
    found = set()
    for record in snapshot["receipts"]:
        key = record["receipt_key"]
        require(key in RECEIPTS and key not in found, "Invalid or duplicate receipt key.")
        found.add(key)
        filename, cents = RECEIPTS[key]
        expected = (ROOT / "fixtures" / filename).read_bytes()
        stored = bytes.fromhex(record["payload_hex"])
        digest = sha256(expected).hexdigest()
        require(stored == expected and record["sha256"] == digest, "PostgreSQL did not preserve the fixture bytes.")
        require(record["line_count"] == 2 and record["net_cents"] == cents, "Wrong receipt line count or cents.")
        crlf = expected.count(b"\r\n")
        evidence.append({
            "receipt_key": key, "source": filename, "sha256": digest, "bytes": len(stored),
            "line_ending": "CRLF" if crlf else "LF", "utf8_bom": expected.startswith(b"\xef\xbb\xbf"),
            "line_count": record["line_count"], "net_cents": cents,
        })
    return {
        "receipts": len(evidence), "lines": len(rows), "outbox": len(snapshot["outbox"]),
        "net_cents": sum(row[-1] for row in rows), "matching_payloads": len(evidence),
        "invoice_keys": [row[0] for row in rows], "byte_evidence": evidence,
    }


def main():
    cli = argparse.ArgumentParser(description=__doc__)
    cli.add_argument("--scratch", required=True, type=Path)
    cli.add_argument("--output", required=True, type=Path)
    cli.add_argument("--stop-file", type=Path)
    args = cli.parse_args()
    scratch, output = args.scratch.resolve(), args.output.resolve()
    require(scratch.is_dir() and not scratch.is_relative_to(ROOT), "Use owned scratch outside the source package.")
    runner = Runner(scratch, args.stop_file)
    overall = time.perf_counter_ns()
    with tempfile.TemporaryDirectory(prefix="retry-build-", dir=scratch) as temp:
        work = Path(temp)
        started = time.perf_counter_ns()
        sdk = runner.build(work)
        build_ms = milliseconds(started)
        with runner.database() as (sql, app_env, runtime):
            app = runner.call(["dotnet", "bin/Release/net8.0/RetryLedger.dll"],
                              env=app_env, at=work, timeout=29)
            observed = json.loads(app.stdout)
            snapshot = json.loads(runner.docker(*sql, stdin=(ROOT / "snapshot.sql").read_bytes()).stdout)
            audited = audit_db(snapshot)

    evidence = {
        "schema_version": 1, "fictional": True, "monetary_unit": "USD cents", "dotnet_sdk": sdk, "runtime": runtime,
        "observed": observed, "postgres_audit": audited, "owned_resources_removed": True,
        "elapsed_ms": {"restore_and_build": build_ms, "total_with_cleanup": milliseconds(overall)},
        "source_sha256": {name: sha256((ROOT / name).read_bytes()).hexdigest() for name in
                          (*FILES, "run_demo.py", "schema.sql", "snapshot.sql", *(f"fixtures/{path.name}" for path in sorted((ROOT / "fixtures").glob("*.tsv"))))},
    }
    runner.active()
    output.mkdir(parents=True, exist_ok=True)
    rendered = json.dumps(evidence, ensure_ascii=True, indent=2, sort_keys=True)
    (output / "result.json").write_text(rendered + "\n", encoding="utf-8", newline="\n")
    (output / "result.js").write_text("window.LEDGER_EVIDENCE = " + rendered + ";\n", encoding="utf-8", newline="\n")
    print(f"Verified {audited['receipts']} receipts, {audited['lines']} lines, {audited['outbox']} outbox events, "
          f"{audited['net_cents']} USD cents. Removed the owned container and bridge.")


if __name__ == "__main__":
    main()
