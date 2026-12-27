"""Run from the repository root with OSCAR_TEST_POSTGRES pointing at a fresh test DB."""
import json
import os
import secrets
import subprocess
import tempfile
import time
import urllib.error
import urllib.request
import zipfile
from contextlib import contextmanager
from pathlib import Path

BASE = "d5cab588d3cb7d806cb8945c019c3bdefffecc2e"
URL = "http://127.0.0.1:51883"
TOKEN = secrets.token_hex(24)
ENV = dict(os.environ, ConnectionStrings__Postgres=os.environ["OSCAR_TEST_POSTGRES"],
           Access__ReporterToken=secrets.token_hex(24), Access__OperatorToken=TOKEN,
           Notifications__Endpoint="", ASPNETCORE_URLS=URL,
           Logging__EventLog__LogLevel__Default="None")


def request(path, data=None, expected=200):
    req = urllib.request.Request(URL + path, None if data is None else json.dumps(data).encode(),
                                 {"Authorization": "Bearer " + TOKEN, "Content-Type": "application/json",
                                  "Idempotency-Key": secrets.token_hex(16)})
    try:
        response = urllib.request.urlopen(req, timeout=10)
    except urllib.error.HTTPError as error:
        response = error
    with response:
        raw = response.read()
        if response.status != expected:
            raise RuntimeError((path, response.status, raw))
        return raw


@contextmanager
def serve(root):
    dll = root / "src/Oscar.Sla.Api/bin/Debug/net10.0/Oscar.Sla.Api.dll"
    with subprocess.Popen(["dotnet", dll], env=ENV) as process:
        try:
            for _ in range(120):
                if process.poll() is not None:
                    raise RuntimeError("API exited during startup")
                try:
                    request("/health/ready")
                    break
                except urllib.error.URLError:
                    time.sleep(.25)
            else:
                raise RuntimeError("API startup timed out")
            yield
        finally:
            process.terminate()


def build(root):
    subprocess.run(["dotnet", "build", "src/Oscar.Sla.Api", "-p:NuGetAudit=false"], cwd=root, check=True)


def verify(old):
    build(old)
    build(Path.cwd())
    with serve(old):
        job = json.loads(request("/jobs", dict(title="Network", description="Synthetic",
                         category="network", priority="high"), 201))
        path = "/jobs/" + job["id"]
        request(path + "/operations", dict(operation="escalate", params=dict(reason="reaction_sla_breached")))
        request(path + "/operations", dict(operation="transition", params=dict(to="CANCELLED")))
        original = request(path)
        assert json.loads(original)["state"] == "CANCELLED"
        print("Before migration:", original)
    advice = path + "/advice"
    with serve(Path.cwd()):
        assert request(path) == original
        missing = json.loads(request(advice, expected=404))
        assert missing["error"]["code"] == "proposal_not_found"
        proposal = json.loads(request(advice, {}))
        print("After migration:", missing, proposal)
        assert proposal["status"] == "pending" and proposal["advice"]["action"] == "check_delivery"
        decision = advice + "/" + proposal["proposal_id"] + "/decision"
        data = dict(choice="accept", comment="Check provider log")
        saved = request(decision, data)
        assert json.loads(saved)["decision"]["comment"] == data["comment"]
    with serve(Path.cwd()):
        assert request(advice) == saved
        assert request(decision, data) == saved
        assert request(path) == original
        print("Restart and replay OK. Old GET byte-identical.", saved)


if __name__ == "__main__":
    with tempfile.TemporaryDirectory() as temp:
        archive = Path(temp) / "old.zip"
        subprocess.run(["git", "archive", "--output", archive, BASE], check=True)
        with zipfile.ZipFile(archive) as source:
            source.extractall(temp)
        verify(Path(temp))
