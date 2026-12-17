"""Clicks the playing video with the real mouse on Linux (X11) and macOS, and fails when the clicks do not reach Jo3ba.

The video is drawn by VLC into a native window (X11) or view (macOS) inside the player window. One click on it must
play or pause, a double click must toggle fullscreen, a triple click is a double click and a new single click, and the
keys must still work after a click.

Real input goes to whatever is under the pointer, so this is only for a disposable CI desktop: an Xvfb display on Linux
(xdotool), the hosted runner's own session on macOS (cliclick). It refuses to run anywhere else.

Usage: check_video_clicks.py <application> <mio.dll> <data folder>
"""
import os
import shutil
import sqlite3
import subprocess
import sys
import threading
import time
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
from check_playback import build_software_opengl  # noqa: E402

CLIP = Path(__file__).resolve().parent / "h264.mp4"
TITLE = "Clicks with the real mouse"
# Longer than the double-click time of Avalonia on X11 and of macOS (500 ms by default), so clicks are not paired
PAUSE = 0.9


class Failure(Exception):
    pass


def log(text: str) -> None:
    print(f"{time.strftime('%H:%M:%S')} {text}", flush=True)


def main() -> int:
    if os.environ.get("CI") != "true" or os.environ.get("GITHUB_ACTIONS") != "true" \
            or os.environ.get("MIO_VIDEO_CLICK_INPUT") != "github-hosted":
        print("Only runs on a GitHub-hosted runner, with MIO_VIDEO_CLICK_INPUT=github-hosted")
        return 1
    if sys.platform.startswith("linux") and not os.environ.get("DISPLAY"):
        print("No X display: run it under xvfb-run")
        return 1
    tool = "xdotool" if sys.platform.startswith("linux") else "cliclick"
    if shutil.which(tool) is None:
        print(f"{tool} is not installed")
        return 1

    application, mio_dll, data = (Path(a).resolve() for a in sys.argv[1:4])
    data.mkdir(parents=True, exist_ok=True)
    roaming = data / "Roaming" / "Jo3ba"
    roaming.mkdir(parents=True, exist_ok=True)
    (roaming / "settings.json").write_text('{ "HasShownWelcomeScreen": true, "ClipboardMonitor": { "Enabled": false } }')
    clip = data / "clicks.mp4"
    shutil.copyfile(CLIP, clip)

    def mio(*arguments: str) -> str:
        result = subprocess.run(["dotnet", str(mio_dll), "--data", str(data), *arguments],
                                capture_output=True, text=True, encoding="utf-8", errors="replace", timeout=90)
        return (result.stdout + result.stderr).strip()

    def state(name: str) -> str:
        return mio("vm", "get", f"VideoPlayer.{name}")

    def wait_for(condition, what: str, seconds: float = 10) -> None:
        deadline = time.monotonic() + seconds
        while not condition():
            if time.monotonic() > deadline:
                raise Failure(f"Timed out waiting until {what}")
            time.sleep(0.2)

    def wait_for_state(name: str, value: str, what: str) -> None:
        # Short, so that the 15 s clip never ends under a check and pauses by itself
        wait_for(lambda: state(name) == value, what, 4)
        log(f"OK: {what}")

    def video_center() -> tuple[int, int]:
        bounds = mio("get", "#VideoView", "bounds", "--window", TITLE)
        try:
            left, top, right, bottom = (int(v) for v in bounds.split())
        except ValueError:
            raise Failure(f"the video is not on the screen: {bounds}")
        return (left + right) // 2, (top + bottom) // 2

    def click(count: int) -> None:
        """Waits so it is not paired with the clicks before, then clicks count times in a row at the video's center."""
        time.sleep(PAUSE)
        x, y = video_center()
        log(f"Clicking {count}x at {x},{y}")
        if tool == "xdotool":
            # Not --sync: it waits for the pointer to move, forever when it is already there
            subprocess.run(["xdotool", "mousemove", str(x), str(y)], check=True)
            time.sleep(0.2)
            subprocess.run(["xdotool", "click", "--repeat", str(count), "--delay", "60", "1"], check=True)
            dump_stacks_if_stuck()
        else:
            # cliclick spaces two c: clicks at one point so they are not a double click: dc: and tc: are the real ones
            action = {1: "c", 2: "dc", 3: "tc"}[count]
            subprocess.run(["cliclick", f"m:{x},{y}", "w:100", f"{action}:{x},{y}"], check=True)

    def dump_stacks_if_stuck() -> threading.Timer:
        """When the app does not answer a few seconds after a click, shows what its threads are doing."""
        def dump() -> None:
            stack = shutil.which("dotnet-stack") or os.path.expanduser("~/.dotnet/tools/dotnet-stack")
            if not os.path.exists(stack):
                return
            started = time.monotonic()
            answered = subprocess.run(["dotnet", str(mio_dll), "--data", str(data), "status"],
                                      capture_output=True, text=True, timeout=60)
            if time.monotonic() - started < 2:
                return
            log("The app took more than 2 s to answer; its threads:")
            result = subprocess.run([stack, "report", "-p", str(process.pid)], capture_output=True, text=True,
                                    timeout=120)
            print(result.stdout[-20000:], result.stderr[-2000:], answered.stdout, flush=True)
        timer = threading.Timer(2, dump)
        timer.start()
        return timer

    def keys_received() -> int:
        """How many keys have come to the player window, from the app's full log (it logs each one at Debug)."""
        return sum(found.read_text(encoding="utf-8", errors="replace").count("came to the player window")
                   for found in data.rglob("jo3ba-*.log"))

    def press(key: str) -> None:
        """
        Presses a key, and again when it never reached Jo3ba. On the hosted macOS runner the system now and then drops
        a key sent while Jo3ba is in front with the player window active: Jo3ba never gets it, and the same key pressed
        again arrives at once (seen in the CI logs, with Space after a click on the video and Esc after F). A key that
        reaches Jo3ba is never pressed again, so the checks after each press still fail when the player ignores it.
        """
        for attempt in range(1, 4):
            received = keys_received()
            log(f"Pressing {key}")
            if tool == "xdotool":
                subprocess.run(["xdotool", "key", {"space": "space", "f": "f", "esc": "Escape"}[key]], check=True)
            else:
                subprocess.run(["cliclick", {"space": "kp:space", "f": "t:f", "esc": "kp:esc"}[key]], check=True)
            try:
                wait_for(lambda: keys_received() > received, f"{key} reaches Jo3ba", 3)
                return
            except Failure:
                log(f"{key} never reached Jo3ba (try {attempt} of 3); frontmost app: {frontmost_app()}")
        raise Failure(f"{key} never reached Jo3ba in 3 tries")

    def frontmost_app() -> str:
        if sys.platform != "darwin":
            return "unknown"
        found = subprocess.run("lsappinfo info -only name -only pid $(lsappinfo front)", shell=True,
                               capture_output=True, text=True).stdout
        return " ".join(found.split()) + f" (Jo3ba's pid is {process.pid})"

    def show_x11_windows() -> None:
        """The windows under the player and who asks for which of their events, to see what could keep a click."""
        found = subprocess.run(["xdotool", "search", "--name", TITLE], check=False, capture_output=True, text=True).stdout.split()
        for window in found:
            tree = subprocess.run(["xwininfo", "-tree", "-id", window], capture_output=True, text=True).stdout
            print(tree)
            for child in [window] + [line.split()[0] for line in tree.splitlines() if line.strip().startswith("0x")]:
                info = subprocess.run(["xwininfo", "-all", "-id", child], capture_output=True, text=True).stdout
                print(child, " | ".join(line.strip() for line in info.splitlines()
                                        if "events" in line.lower() or "propagate" in line.lower() or "Map State" in line))

    def rewind() -> None:
        """The clip lasts 15 seconds: each part starts from its beginning, so that it does not end under it."""
        said = mio("vm", "run", "VideoPlayer.SeekToPosition", "0")
        time.sleep(0.5)
        log(f"Rewound ({said}): at {state('PositionText')}, {state('PlayerState')}")

    def make_it_play() -> None:
        if state("PlayerState") != "Playing":
            mio("click", "Play/Pause (Space)", "--window", TITLE)
        wait_for_state("PlayerState", "Playing", "it plays")

    environment = dict(os.environ, MAKEITOFFLINE_DATA_ROOT=str(data), MAKEITOFFLINE_NO_EXTERNAL="1",
                       MAKEITOFFLINE_LOG_LEVEL="Debug")
    if sys.platform == "darwin":
        environment["DYLD_INSERT_LIBRARIES"] = build_software_opengl(data)
    else:
        # Xvfb has no sound card and no video acceleration: decode in software, draw with plain X11
        environment["MAKEITOFFLINE_VLC_OPTIONS"] = "--avcodec-hw=none --vout=xcb_x11 --aout=adummy"

    with open(data / "output.log", "w") as output:
        process = subprocess.Popen([str(application)], env=environment, stdout=output, stderr=output)

    failed = None
    try:
        wait_for(lambda: "ready" in mio("status"), "the app is ready", 120)
        wait_for(lambda: "LibVLC warm-up finished" in "".join(
            found.read_text(errors="replace") for found in data.rglob("jo3ba-*.log")),
            "the video player engine has loaded", 240)

        database = next(data.rglob("jo3ba.db"))
        with sqlite3.connect(database, timeout=30) as connection:
            connection.execute(
                "INSERT INTO Videos (CreatedAt, DownloadedAt, FilePath, Status, Title, Url) "
                "SELECT '2026-01-01 00:00:00', '2026-01-01 00:00:00', ?, 2, ?, ?",
                (str(clip), TITLE, "https://example.com/real-clicks"))
        connection.close()

        # The way a person plays it, from the library, in the player window with the video's title
        print(mio("home"))
        print(mio("set", "Search videos...", TITLE))
        wait_for(lambda: TITLE in mio("text"), "the library shows the video")

        def play_clicked() -> bool:
            mio("leave")
            return mio("click", "Play video", "--force").startswith("Clicked ")
        wait_for(play_clicked, "Play video is clicked")
        wait_for(lambda: TITLE in mio("windows"), "the player window opens", 60)
        wait_for(lambda: state("IsLoading") == "False", "the video loads", 60)
        make_it_play()
        print(mio("windows"))
        if tool == "xdotool":
            show_x11_windows()

        # The real mouse reaches the player window's own buttons: if not, a failure below is not about the video
        button = mio("get", "Play/Pause (Space)", "bounds", "--window", TITLE).split()
        if len(button) == 4 and tool == "xdotool":
            bx, by = (int(button[0]) + int(button[2])) // 2, (int(button[1]) + int(button[3])) // 2
            subprocess.run(["xdotool", "mousemove", str(bx), str(by), "sleep", "0.2", "click", "1"], check=True)
            time.sleep(1)
            log(f"After a real click on Play/Pause at {bx},{by}: {state('PlayerState')}")
            make_it_play()

        # The first click may only bring the player window to the front (macOS): start from a known state after it
        click(1)
        time.sleep(PAUSE)
        make_it_play()

        # One click pauses once the double-click time is over, another plays again
        rewind()
        click(1)
        wait_for_state("PlayerState", "Paused", "a click pauses")
        rewind()
        click(1)
        wait_for_state("PlayerState", "Playing", "a click plays")

        # A double click goes fullscreen and back, and leaves playing alone
        rewind()
        click(2)
        wait_for_state("IsFullscreen", "True", "a double click goes fullscreen")
        time.sleep(PAUSE + 1)
        if state("PlayerState") != "Playing":
            raise Failure("a double click to go fullscreen also paused")
        rewind()
        click(2)
        wait_for_state("IsFullscreen", "False", "a double click leaves fullscreen")
        time.sleep(PAUSE + 1)
        if state("PlayerState") != "Playing":
            raise Failure("a double click to leave fullscreen also paused")

        # A triple click is a double click and a new single click: fullscreen stays, and the video pauses. Not on
        # macOS: its third click comes during the fullscreen animation, when macOS gives the window no clicks
        if sys.platform == "darwin":
            log("Triple click not checked on macOS: the fullscreen animation takes its third click")
        else:
            rewind()
            click(3)
            wait_for_state("PlayerState", "Paused", "the third click of a triple click pauses")
            if state("IsFullscreen") != "True":
                raise Failure("a triple click did not leave the player fullscreen")
            time.sleep(1)
            rewind()
            click(2)
            wait_for_state("IsFullscreen", "False", "a double click leaves fullscreen after a triple click")

        # The keys go to the player after a click on the video, which plays it from paused
        rewind()
        if state("PlayerState") == "Playing":
            mio("click", "Play/Pause (Space)", "--window", TITLE)
        wait_for_state("PlayerState", "Paused", "it is paused")
        click(1)
        wait_for_state("PlayerState", "Playing", "a click plays")
        press("space")
        wait_for_state("PlayerState", "Paused", "Space pauses after a click on the video")
        press("f")
        wait_for_state("IsFullscreen", "True", "F goes fullscreen after a click on the video")
        # As a person would: after the window has gone fullscreen, which macOS animates
        time.sleep(2)
        press("esc")
        wait_for_state("IsFullscreen", "False", "Esc leaves fullscreen")

        print(mio("click", "Stop", "--window", TITLE))
        print(mio("close", TITLE))
    except Failure as error:
        failed = str(error)
        log(f"{failed}: player {state('PlayerState')}, fullscreen {state('IsFullscreen')}, at {state('PositionText')}")
        log(f"Frontmost app: {frontmost_app()}")
        print(mio("windows"))
        print(mio("text", "--window", TITLE))
        if sys.platform == "darwin":
            subprocess.run(["screencapture", "-x", str(data / "failure.png")], check=False)
        else:
            subprocess.run(["import", "-window", "root", str(data / "failure.png")], check=False)
    finally:
        mio("stop")
        try:
            process.wait(30)
        except subprocess.TimeoutExpired:
            process.kill()

        for file in data.rglob("logs/*.log"):
            for line in file.read_text(encoding="utf-8", errors="replace").splitlines():
                if "LibVLC" in line or "[ERR]" in line or "[WRN]" in line or "click" in line.lower() \
                        or "Pointer pressed" in line or "fullscreen" in line.lower() \
                        or "came to the player window" in line:
                    print(line[:400])
        if failed:
            print((data / "output.log").read_text(errors="replace")[-3000:])

    print(f"Failed: {failed}" if failed else "Clicks, double clicks and keys on the video all work")
    return 1 if failed else 0


if __name__ == "__main__":
    sys.exit(main())
