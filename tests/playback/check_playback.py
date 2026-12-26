"""Plays the clips next to this file in the built application and fails when one of them does not play.

The clips are colored bars. Without --headless, they have to be on the screen too.

Usage: check_playback.py <application> <mio.dll> <data folder> [--headless]
"""
import os
import re
import sqlite3
import struct
import subprocess
import sys
import time
from pathlib import Path

CLIPS = sorted(p for p in Path(__file__).resolve().parent.iterdir() if p.suffix in (".mp4", ".webm", ".mkv"))
POSITION = re.compile(r"\b(?:\d+:)?(\d{1,2}):(\d{2})\b")


WINDOWS_PICTURE = """
Add-Type -AssemblyName System.Windows.Forms, System.Drawing
$area = [System.Windows.Forms.Screen]::PrimaryScreen.Bounds
$picture = New-Object System.Drawing.Bitmap $area.Width, $area.Height
[System.Drawing.Graphics]::FromImage($picture).CopyFromScreen($area.Location, [System.Drawing.Point]::Empty, $area.Size)
$picture.Save('{0}', [System.Drawing.Imaging.ImageFormat]::Bmp)
"""


def take_picture(path: Path) -> None:
    """Of the whole screen, because VLC draws outside of what mio can see."""
    if sys.platform == "darwin":
        subprocess.run(["screencapture", "-x", "-t", "bmp", str(path)], check=False)
    else:
        subprocess.run(["powershell", "-NoProfile", "-Command", WINDOWS_PICTURE.replace("{0}", str(path))], check=False)


def shows_clip(path: Path) -> bool:
    """Looks for large areas of the yellow and the magenta of the clips."""
    content = path.read_bytes()
    offset, _, width, height, _, bits = struct.unpack_from("<IIiiHH", content, 10)
    size = bits // 8
    row = (width * size + 3) // 4 * 4
    yellow = magenta = count = 0
    for y in range(0, abs(height), 4):
        for x in range(0, width, 4):
            blue, green, red = content[offset + y * row + x * size:offset + y * row + x * size + 3]
            count += 1
            yellow += red > 190 and green > 190 and blue < 90
            magenta += red > 190 and blue > 190 and green < 90
    print(f"{path.name}: {100 * yellow // count}% yellow, {100 * magenta // count}% magenta")
    return yellow > count * 0.03 and magenta > count * 0.03


def build_software_opengl(folder: Path) -> str:
    library = folder / "software_opengl.dylib"
    source = Path(__file__).resolve().parent / "software_opengl.m"
    subprocess.run(["clang", "-dynamiclib", "-arch", "arm64", "-arch", "x86_64", "-Wno-deprecated-declarations",
                    "-framework", "Cocoa", "-framework", "OpenGL", str(source), "-o", str(library)], check=True)
    return str(library)


def main() -> int:
    # The text of the window has icon characters, which a Windows console's own encoding cannot print
    sys.stdout.reconfigure(encoding="utf-8", errors="replace")
    application, mio_dll, data = (Path(a).resolve() for a in sys.argv[1:4])
    data.mkdir(parents=True, exist_ok=True)
    roaming = data / "Roaming" / "Jo3ba"
    roaming.mkdir(parents=True, exist_ok=True)
    (roaming / "settings.json").write_text('{ "HasShownWelcomeScreen": true, "ClipboardMonitor": { "Enabled": false } }')

    def mio(*arguments: str) -> str:
        result = subprocess.run(["dotnet", str(mio_dll), "--data", str(data), *arguments],
                                capture_output=True, text=True, encoding="utf-8", errors="replace", timeout=90)
        return result.stdout + result.stderr

    def position() -> int:
        times = [int(m) * 60 + int(s) for m, s in POSITION.findall(mio("text"))]
        return times[0] if times else -1

    def wait_for_position() -> int:
        deadline = time.monotonic() + 12
        while time.monotonic() < deadline:
            seconds = position()
            if seconds > 0:
                return seconds
            time.sleep(0.25)
        return -1

    def use_play_button(*arguments: str) -> str:
        # A gallery card shows its button only while the pointer is on it, and the runner's real pointer can take it away
        for _ in range(12):
            mio("leave")
            result = mio(arguments[0], "Play video", *arguments[1:], "--force").strip()
            if result.startswith(("Clicked ", "Chose ")):
                break
            time.sleep(0.25)
        return result

    environment = dict(os.environ, MAKEITOFFLINE_DATA_ROOT=str(data), MAKEITOFFLINE_NO_EXTERNAL="1")
    if sys.platform == "darwin":
        environment["DYLD_INSERT_LIBRARIES"] = build_software_opengl(data)

    with open(data / "output.log", "w") as output:
        process = subprocess.Popen([str(application), *sys.argv[4:]], env=environment, stdout=output, stderr=output)

    failed = []
    try:
        for _ in range(60):
            if "ready" in mio("status"):
                break
            time.sleep(2)
        else:
            print((data / "output.log").read_text(errors="replace")[-3000:])
            print("The application did not start")
            return 1

        # The player engine loads in the background after startup; its first load builds the plugin cache
        # and can take minutes on slow runners (Intel macOS under Rosetta). Playback is tested after that.
        deadline = time.monotonic() + 240
        while time.monotonic() < deadline:
            logs = "".join(log.read_text(errors="replace") for log in data.rglob("jo3ba-*.log"))
            if "LibVLC warm-up finished" in logs:
                break
            time.sleep(2)
        else:
            print("The video player engine did not finish loading within 4 minutes")

        database = next(data.rglob("jo3ba.db"))
        with sqlite3.connect(database, timeout=30) as connection:
            for clip in CLIPS:
                connection.execute(
                    "INSERT INTO Videos (CreatedAt, DownloadedAt, FilePath, Status, Title, Url) "
                    "SELECT '2026-01-01 00:00:00', '2026-01-01 00:00:00', ?, 2, ?, ?",
                    (str(clip), clip.name, "https://example.com/" + clip.name))
        connection.close()

        for clip in CLIPS:
            print(mio("home").strip())
            if clip == CLIPS[-1]:
                print(mio("click", "Toggle between list and gallery view").strip())
            print(mio("set", "Search videos...", clip.stem).strip())
            for _ in range(25):
                if clip.name in mio("text"):
                    break
                time.sleep(0.2)
            print(use_play_button("menu", "Open with default app"))
            if str(clip).casefold() not in mio("opened").casefold():
                failed.append(f"default player menu for {clip.name}")
            print(use_play_button("click"))
            first = wait_for_position()
            if "--headless" not in sys.argv:
                take_picture(data / f"{clip.stem}.bmp")
                if not shows_clip(data / f"{clip.stem}.bmp"):
                    failed.append(f"picture of {clip.name}")
            time.sleep(4)
            second = position()
            print(f"{clip.name}: {first} s, then {second} s")
            if not 0 <= first < second:
                failed.append(clip.name)
                print(mio("text"))
            print(mio("close", clip.name).strip())
            if second > first >= 0:
                print(use_play_button("click"))
                resumed = wait_for_position()
                print(f"{clip.name}: resumed at {resumed} s")
                if resumed < second:
                    failed.append(f"resume of {clip.name}")
                print(mio("close", clip.name).strip())
    finally:
        mio("stop")
        try:
            if process.wait(30) != 0:
                failed.append("application exited with an error")
        except subprocess.TimeoutExpired:
            failed.append("closing the application")
            process.kill()

        for log in data.rglob("logs/*.log"):
            for line in log.read_text(encoding="utf-8", errors="replace").splitlines():
                if "LibVLC" in line or "[ERR]" in line:
                    print(line[:400])

    print("Failed: " + ", ".join(failed) if failed else "All clips play")
    return 1 if failed else 0


if __name__ == "__main__":
    sys.exit(main())
