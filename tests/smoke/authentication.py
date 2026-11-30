"""Verify authenticator UI and recovery with an isolated synthetic Compose identity."""

import json
import subprocess

from imports import compose, provision


def main():
    binding = compose("port", "app", "8080", check=True).stdout.strip()
    assert binding.startswith("127.0.0.1:"), "Use an isolated local Compose instance."
    identity, _ = provision(False)
    subprocess.run(["node", "src/web/tests/authentication.browser.mjs"], text=True, check=True,
                   input=json.dumps({"origin": "http://" + binding, "identity": identity}))


if __name__ == "__main__":
    main()
