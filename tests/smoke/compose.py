"""Verify the Compose application, its PostgreSQL readiness, and recovery."""

import json
import re
import subprocess
import time
import urllib.error
import urllib.request


def compose(*arguments, **options):
    return subprocess.run(["docker", "compose", *arguments], check=True, text=True, **options)


def fetch(base_url, path):
    try:
        response = urllib.request.urlopen(base_url + path, timeout=7)
    except urllib.error.HTTPError as error:
        response = error
    with response:
        return response.status, response.headers, response.read()


def wait_for_health(base_url, path, expected_code, expected_status):
    deadline = time.monotonic() + 35
    while True:
        code, headers, body = fetch(base_url, path)
        if code == expected_code:
            if json.loads(body) != {"status": expected_status} or headers.get("Cache-Control") != "no-store":
                raise AssertionError(f"Unexpected response contract at {path}")
            print(f"{path} returned {code} ({expected_status})", flush=True)
            return
        if time.monotonic() >= deadline:
            raise AssertionError(f"{path} returned {code}, expected {expected_code}")
        time.sleep(1)


def main():
    published_endpoint = compose("port", "app", "8080", capture_output=True).stdout.strip()
    base_url = "http://" + published_endpoint

    wait_for_health(base_url, "/health/live", 200, "Healthy")
    wait_for_health(base_url, "/health/ready", 200, "Healthy")
    query = compose(
        "exec", "-T", "db", "sh", "-ec",
        'PGPASSWORD="$LEDGERLENS_RUNTIME_PASSWORD" exec psql -h 127.0.0.1 -U ledgerlens_runtime -d ledgerlens -Atc "$1"',
        "--", "SELECT 1",
        capture_output=True,
    ).stdout.strip()
    if query != "1":
        raise AssertionError("PostgreSQL did not return the expected smoke query value")
    print("PostgreSQL SELECT 1 succeeded", flush=True)

    code, _, html = fetch(base_url, "/")
    bundle = re.search(rb'src="(/assets/[^"]+\.js)"', html)
    if code != 200 or b"<title>LedgerLens</title>" not in html or bundle is None:
        raise AssertionError("The app did not serve the built LedgerLens shell")
    code, _, javascript = fetch(base_url, bundle.group(1).decode())
    if code != 200 or not javascript:
        raise AssertionError("The LedgerLens JavaScript bundle is unavailable")
    print("The LedgerLens HTML and JavaScript bundle are available", flush=True)

    compose("stop", "db")
    try:
        wait_for_health(base_url, "/health/ready", 503, "Unhealthy")
        wait_for_health(base_url, "/health/live", 200, "Healthy")
    finally:
        compose("up", "-d", "--wait", "db")
    wait_for_health(base_url, "/health/ready", 200, "Healthy")


if __name__ == "__main__":
    main()
