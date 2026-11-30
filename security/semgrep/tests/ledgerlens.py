import subprocess


def check_invocation(program):
    # ruleid: ledgerlens-python-subprocess-shell
    subprocess.run(program, shell=True, check=True)
    # ok: ledgerlens-python-subprocess-shell
    subprocess.run([program, "--version"], check=True)
