"""Read numeric counters from an active push trial. Does not open any profile or log."""
import ctypes
from ctypes import wintypes
import struct
import sys

KEYS = ("LOGIN LOGIN_ERROR PUSH DISPATCH BROADCAST BROADCAST_ERROR "
        "NOTIFY BLOCKED CHANNEL_OFF EMPTY QUIET NEW CANCEL OTHER READY CONNECTED DISCONNECTED "
        "REQUEST SHOWN FAILED READ_ERROR CLICK OUTPUT MARKER FCM_NEW FCM_CANCEL FCM_OTHER DIRECT SOUND SOUND_ERROR").split()


def read(pid):
    api = ctypes.WinDLL("kernel32", use_last_error=True)
    api.OpenFileMappingW.argtypes = [wintypes.DWORD, wintypes.BOOL, wintypes.LPCWSTR]
    api.OpenFileMappingW.restype = wintypes.HANDLE
    api.MapViewOfFile.argtypes = [wintypes.HANDLE, wintypes.DWORD, wintypes.DWORD, wintypes.DWORD, ctypes.c_size_t]
    api.MapViewOfFile.restype = ctypes.c_void_p
    api.UnmapViewOfFile.argtypes = [ctypes.c_void_p]
    api.CloseHandle.argtypes = [wintypes.HANDLE]
    size = len(KEYS) * 4
    handle = api.OpenFileMappingW(4, False, "Local\\SR110Push-" + str(int(pid)))
    if not handle:
        raise ctypes.WinError(ctypes.get_last_error())
    try:
        view = api.MapViewOfFile(handle, 4, 0, 0, size)
        if not view:
            raise ctypes.WinError(ctypes.get_last_error())
        try:
            return dict(zip(KEYS, struct.unpack("<" + "I"*len(KEYS), ctypes.string_at(view, size))))
        finally:
            api.UnmapViewOfFile(view)
    finally:
        api.CloseHandle(handle)


if __name__ == "__main__":
    print(read(int(sys.argv[1])))
