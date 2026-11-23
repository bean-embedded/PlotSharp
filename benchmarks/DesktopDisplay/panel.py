"""Optional temporary refresh rate for the primary Windows display, preserving geometry."""
from contextlib import contextmanager
import ctypes
from ctypes import wintypes
import struct
import time


def session_unlocked():
    # WTSINFOEXW starts with Level (DWORD), alignment padding, then the level-1 union.
    # On supported Windows, WTSActive=0, WTS_SESSIONSTATE_UNLOCK=1.
    api = ctypes.windll.wtsapi32
    data = ctypes.c_void_p()
    size = wintypes.DWORD()
    if not api.WTSQuerySessionInformationW(0, -1, 25, ctypes.byref(data), ctypes.byref(size)):
        raise OSError('Cannot query the current Windows session')
    try:
        if size.value < 20:
            raise ValueError('Unexpected WTSINFOEXW length')
        level, _, state, flags = struct.unpack_from('I4xIIi', ctypes.string_at(data, 20))
        if level != 1:
            raise ValueError('Unsupported WTS session information level')
        return state == 0 and flags == 1
    finally:
        api.WTSFreeMemory(data)


def wait_for_desktop():
    if session_unlocked():
        return
    print('Waiting for the Windows session to be unlocked before measuring the desktop.', flush=True)
    while not session_unlocked():
        time.sleep(5)


def verify_primary_probe(x, y):
    class MonitorInfo(ctypes.Structure):
        _fields_ = [('size', wintypes.DWORD), ('monitor', wintypes.RECT),
                    ('work', wintypes.RECT), ('flags', wintypes.DWORD)]

    user32 = ctypes.windll.user32
    user32.MonitorFromPoint.argtypes = [wintypes.POINT, wintypes.DWORD]
    user32.MonitorFromPoint.restype = wintypes.HANDLE
    user32.GetMonitorInfoW.argtypes = [wintypes.HANDLE, ctypes.POINTER(MonitorInfo)]
    # The chart sends physical desktop pixels. Use the same coordinate space on mixed-DPI desktops.
    user32.SetThreadDpiAwarenessContext.argtypes = [wintypes.HANDLE]
    user32.SetThreadDpiAwarenessContext.restype = wintypes.HANDLE
    prior = user32.SetThreadDpiAwarenessContext(-4)
    if not prior:
        raise OSError('Cannot select per-monitor DPI awareness')
    try:
        handle = user32.MonitorFromPoint(wintypes.POINT(x, y), 0)
        info = MonitorInfo(size=ctypes.sizeof(MonitorInfo))
        if not handle or not user32.GetMonitorInfoW(handle, ctypes.byref(info)) or not info.flags & 1:
            raise RuntimeError('The chart probe must be on the primary display whose refresh rate was measured')
    finally:
        user32.SetThreadDpiAwarenessContext(prior)


@contextmanager
def panel_rate(requested):
    # 只在短时桌面验收期间维持显示输出，退出时恢复此线程此前的电源要求。
    kernel = ctypes.windll.kernel32
    kernel.SetThreadExecutionState.restype = ctypes.c_uint32
    prior = kernel.SetThreadExecutionState(0x80000003)
    try:
        with _temporary_rate(requested) as actual:
            yield actual
    finally:
        if prior:
            kernel.SetThreadExecutionState(prior)


@contextmanager
def _temporary_rate(requested):
    user32 = ctypes.windll.user32

    def query(index):
        # DEVMODEW.dmSize, dmBitsPerPel through dmDisplayFrequency, as declared by wingdi.h.
        mode = ctypes.create_string_buffer(220)
        struct.pack_into('H', mode, 68, len(mode))
        return mode if user32.EnumDisplaySettingsW(None, index, mode) else None

    def settings(mode):
        return struct.unpack_from('5I', mode, 168)

    previous = query(-1)
    if previous is None:
        raise OSError('Cannot query the primary display')
    original = settings(previous)
    if requested is None or requested == original[-1]:
        yield original[-1]
        return
    index = 0
    while (mode := query(index)):
        if settings(mode) == (*original[:4], requested):
            break
        index += 1
    else:
        raise ValueError(f'{requested} Hz not supported at this resolution')
    # DM_DISPLAYFREQUENCY only. Neither CDS_TEST nor the temporary switch writes the registry.
    for candidate in (mode, previous):
        struct.pack_into('I', candidate, 72, 0x400000)
    if user32.ChangeDisplaySettingsW(mode, 2) != 0:
        raise RuntimeError('Windows rejected the requested display rate')
    try:
        if user32.ChangeDisplaySettingsW(mode, 4) != 0 or settings(query(-1)) != (*original[:4], requested):
            raise RuntimeError('Temporary refresh change was not applied')
        yield requested
    finally:
        if user32.ChangeDisplaySettingsW(previous, 0) != 0 or settings(query(-1)) != original:
            raise RuntimeError(f'Could not restore {original[-1]} Hz')


@contextmanager
def test_gpu_preference(paths, enabled):
    """Give just the dedicated test executables a temporary low-power GPU preference."""
    if not enabled:
        yield
        return
    import winreg
    from contextlib import ExitStack
    with winreg.CreateKeyEx(winreg.HKEY_CURRENT_USER, r'Software\Microsoft\DirectX\UserGpuPreferences',
                            0, winreg.KEY_QUERY_VALUE | winreg.KEY_SET_VALUE) as key, ExitStack() as undo:
        for name in dict.fromkeys(str(p.resolve()) for p in paths):
            try:
                previous, kind = winreg.QueryValueEx(key, name)
            except FileNotFoundError:
                previous, kind = None, winreg.REG_SZ
            if kind != winreg.REG_SZ:
                raise ValueError('Unexpected GPU preference type')
            entries = [v for v in (previous or '').split(';') if v and not v.lower().startswith('gpupreference=')]
            value = ';'.join([*entries, 'GpuPreference=1', ''])
            def restore(name=name, value=value, previous=previous):
                try:
                    current, _ = winreg.QueryValueEx(key, name)
                except FileNotFoundError:
                    return
                if current == value:
                    if previous is None:
                        winreg.DeleteValue(key, name)
                    else:
                        winreg.SetValueEx(key, name, 0, winreg.REG_SZ, previous)
            winreg.SetValueEx(key, name, 0, kind, value)
            undo.callback(restore)
        yield
