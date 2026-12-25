"""Uses the app on a computer of GitHub, as somebody would who sees it for the first time.

    python tools/film/try.py start FOLDER             builds what is committed here and opens it (about 8 minutes)
    python tools/film/try.py linux FOLDER STEP ...    does the steps and gets a picture after each; also `windows`, or `both`
    python tools/film/try.py linux FOLDER -           reads the steps from the input, one a line
    python tools/film/try.py both FOLDER end          stops it. It also stops after 30 minutes without steps

The words are in docs-internal/TRY.md. Everything goes through git; the pictures can be seen by anyone who sees the repository.
"""
import datetime
import os
import subprocess
import sys
import tempfile
import time

HERE = os.path.dirname(os.path.abspath(__file__))
# A folder of its own, so that nothing is added to the repository someone works in.
STORE = os.path.join(tempfile.gettempdir(), "odd-try")


def git(*args, folder=STORE, data=None, may_fail=False):
    done = subprocess.run(["git", *args], cwd=folder, input=data, capture_output=True)
    if done.returncode and not may_fail:
        sys.exit(f"git {args[0]}: {done.stderr.decode('utf-8', 'replace').strip()}")
    return None if done.returncode else done.stdout


def text(*args, **more):
    said = git(*args, **more)
    return None if said is None else said.decode("utf-8").strip()


def send(systems, steps, now):
    """One file for each system. Two people can send at once: who comes second does it again."""
    for _ in range(5):
        old = text("fetch", "-q", "--depth", "1", "origin", "+try-steps:refs/try/steps", may_fail=True)
        files = {}
        if old is not None:
            for line in text("ls-tree", "refs/try/steps").splitlines():
                files[line.split("\t")[1]] = line.split()[2]
        blob = text("hash-object", "-w", "--stdin", data="\n".join([now, *steps, ""]).encode())
        files.update({f"{system}.txt": blob for system in systems})
        tree = text("mktree", data="".join(f"100644 blob {files[name]}\t{name}\n" for name in sorted(files)).encode())
        parent = [] if old is None else ["-p", "refs/try/steps"]
        commit = text("commit-tree", tree, *parent, "-m", "Steps")
        if git("push", "-q", "origin", f"{commit}:refs/heads/try-steps", may_fail=True) is not None:
            return
    sys.exit("The steps could not be sent.")


def receive(systems, folder, now, longest):
    begun, missing = time.time(), list(systems)
    while missing:
        if time.time() - begun > longest:
            sys.exit(f"Nothing came from {' and '.join(missing)}. Is it still running? See the workflow Try.")
        time.sleep(5 if longest < 1000 else 10)
        for system in list(missing):
            ref = f"refs/try/{system}"
            if git("fetch", "-q", "--depth", "1", "origin", f"+try-pictures-{system}:{ref}", may_fail=True) is None:
                continue
            log = git("show", f"{ref}:log.txt").decode("utf-8").splitlines()
            if log[0] != now or log[-1] != "done":
                continue
            missing.remove(system)
            place = os.path.join(folder, system)
            os.makedirs(place, exist_ok=True)
            print(f"{system}, after {time.time() - begun:.0f} s:")
            for line in log[1:-1]:
                name = f"{now[9:]}-{line[:2]}.png"
                with open(os.path.join(place, name), "wb") as file:
                    file.write(git("show", f"{ref}:{line[:2]}.png"))
                print(f"  {name}  {line[3:]}")
            with open(os.path.join(place, "log.txt"), "a", encoding="utf-8") as file:
                file.write("\n".join([now, *log[1:-1], ""]))


def main():
    sys.stdout.reconfigure(encoding="utf-8")
    if len(sys.argv) < 3 or sys.argv[1] not in ("start", "windows", "linux", "both"):
        sys.exit(__doc__)
    what, folder, steps = sys.argv[1], os.path.abspath(sys.argv[2]), sys.argv[3:]
    now = datetime.datetime.now(datetime.timezone.utc).strftime("%Y%m%d-%H%M%S")
    systems = ["windows", "linux"] if what in ("start", "both") else [what]
    os.makedirs(STORE, exist_ok=True)
    git("init", "-q")
    git("config", "remote.origin.url", text("remote", "get-url", "origin", folder=HERE))
    for key in ("user.name", "user.email"):
        git("config", key, text("config", key, folder=HERE))
    if what == "start":
        # A commit of its own on top, so that there is always something to push. Nothing here changes.
        commit = text("commit-tree", "HEAD^{tree}", "-p", "HEAD", "-m", f"Try {now}", folder=HERE)
        git("push", "-q", "--force", "origin", f"{commit}:refs/heads/try", folder=HERE)
        receive(systems, folder, now, 1800)
        return
    if steps == ["-"]:
        steps = sys.stdin.read().splitlines()
    steps = [step.strip() for step in steps if step.strip()]
    if not steps:
        sys.exit("There are no steps.")
    send(systems, steps, now)
    receive(systems, folder, now, 120 + 15 * len(steps))


main()
