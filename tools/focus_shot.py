"""Bring a window to the foreground by title substring, then screenshot it."""
import ctypes
import os
import subprocess
import sys
import time
from ctypes import wintypes

user32 = ctypes.windll.user32

try:
    ctypes.windll.shcore.SetProcessDpiAwareness(2)
except Exception:
    user32.SetProcessDPIAware()

WNDENUMPROC = ctypes.WINFUNCTYPE(wintypes.BOOL, wintypes.HWND, wintypes.LPARAM)


def find_window(substr):
    hits = []

    def cb(hwnd, _):
        if not user32.IsWindowVisible(hwnd):
            return True
        length = user32.GetWindowTextLengthW(hwnd)
        if length == 0:
            return True
        buf = ctypes.create_unicode_buffer(length + 1)
        user32.GetWindowTextW(hwnd, buf, length + 1)
        if substr.lower() in buf.value.lower():
            hits.append((hwnd, buf.value))
        return True

    user32.EnumWindows(WNDENUMPROC(cb), 0)
    return hits


def focus(hwnd):
    user32.ShowWindow(hwnd, 9)  # SW_RESTORE
    user32.SetForegroundWindow(hwnd)
    user32.BringWindowToTop(hwnd)
    time.sleep(0.6)


if __name__ == "__main__":
    title = sys.argv[1] if len(sys.argv) > 1 else "DesktopPaper"
    out = sys.argv[2] if len(sys.argv) > 2 else os.path.join("build", "tmp", "shot.bmp")
    hits = find_window(title)
    print("windows:", hits)
    if hits:
        focus(hits[-1][0])
        rect = wintypes.RECT()
        user32.GetWindowRect(hits[-1][0], ctypes.byref(rect))
        print("rect:", rect.left, rect.top, rect.right, rect.bottom)
    subprocess.run([sys.executable, os.path.join(os.path.dirname(__file__), "screenshot.py"), out],
                   check=True)
