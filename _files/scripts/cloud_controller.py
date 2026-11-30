"""Local cloud-worker lifecycle. Only enabled, current IME requests reach the provider."""
import configparser
import ctypes
import hashlib
import json
import os
from pathlib import Path
import subprocess
import sys
import time
import uuid


def paths(user):
    user = Path(user).resolve()
    return user / 'mason-cloud-runtime.ini', user.parent / '日志' / '云候选'


def atomic(path, text):
    path = Path(path); path.parent.mkdir(parents=True, exist_ok=True)
    staged = path.with_name(path.name + '.write-' + uuid.uuid4().hex[:8])
    with staged.open('x', encoding='utf-8', newline='\n') as out:
        out.write(text)
    os.replace(staged, path)


def runtime(user):
    parser = configparser.ConfigParser()
    try:
        parser.read(paths(user)[0], encoding='utf-8')
    except (OSError, configparser.Error):
        return {}
    return dict(parser['cloud']) if parser.has_section('cloud') else {}


def process_alive(pid):
    if not pid: return False
    kernel = ctypes.WinDLL('kernel32', use_last_error=True)
    kernel.OpenProcess.restype = ctypes.c_void_p
    kernel.OpenProcess.argtypes = (ctypes.c_ulong, ctypes.c_int, ctypes.c_ulong)
    kernel.WaitForSingleObject.argtypes = (ctypes.c_void_p, ctypes.c_ulong)
    kernel.CloseHandle.argtypes = (ctypes.c_void_p,)
    handle = kernel.OpenProcess(0x100000, False, int(pid))
    if not handle: return False
    try: return kernel.WaitForSingleObject(handle, 0) == 258
    finally: kernel.CloseHandle(handle)


def configure(user, enabled):
    file, cache = paths(user)
    old = runtime(user)
    try: paused = int(old.get('paused_pid', '0'))
    except ValueError: paused = 0
    if paused and not process_alive(paused): paused = 0
    effective = bool(enabled) and not paused
    text = '[cloud]\nversion=1\nconfigured=%d\nenabled=%d\npaused_pid=%d\n' % (bool(enabled), effective, paused)
    if not file.exists() or file.read_text(encoding='utf-8') != text:
        atomic(file, text)
    if enabled: cache.mkdir(parents=True, exist_ok=True)
    return effective


def suspend(user):
    file, cache = paths(user)
    old = runtime(user)
    atomic(file, '[cloud]\nversion=1\nconfigured=%s\nenabled=0\npaused_pid=%d\n' % (old.get('configured', '0'), os.getpid()))
    if cache.exists():
        atomic(cache / 'request.json', json.dumps(dict(version=1, token=uuid.uuid4().hex, cancel=True,
                                                      input='', created=time.time())))


def resume(user):
    import correction_settings
    file, _ = paths(user)
    old = runtime(user)
    try: paused = int(old.get('paused_pid', '0'))
    except ValueError: paused = 0
    if paused not in (0, os.getpid()) and process_alive(paused):
        return
    source = Path(user) / 'rime_frost.custom.yaml'
    enabled = correction_settings.load(source.read_text(encoding='utf-8-sig') if source.is_file() else '')['cloud_enabled']
    atomic(file, '[cloud]\nversion=1\nconfigured=%d\nenabled=%d\npaused_pid=0\n' % (enabled, enabled))
    if enabled: ensure_worker(user, enabled)


def mutex_name(user):
    digest = hashlib.sha256(str(Path(user).resolve()).lower().encode()).hexdigest()[:20]
    return 'Local\\MasonCloudWorker-' + digest


def worker_running(user):
    kernel = ctypes.WinDLL('kernel32', use_last_error=True)
    kernel.OpenMutexW.restype = ctypes.c_void_p
    kernel.OpenMutexW.argtypes = (ctypes.c_ulong, ctypes.c_int, ctypes.c_wchar_p)
    kernel.WaitForSingleObject.argtypes = (ctypes.c_void_p, ctypes.c_ulong)
    kernel.ReleaseMutex.argtypes = (ctypes.c_void_p,)
    kernel.CloseHandle.argtypes = (ctypes.c_void_p,)
    handle = kernel.OpenMutexW(0x100001, False, mutex_name(user))
    if not handle: return False
    try:
        result = kernel.WaitForSingleObject(handle, 0)
        if result == 258: return True
        if result in (0, 128): kernel.ReleaseMutex(handle)
        return False
    finally: kernel.CloseHandle(handle)


def ensure_worker(user, enabled):
    if not configure(user, enabled):
        return
    if worker_running(user): return
    subprocess.Popen([sys.executable, '-X', 'utf8', '-B', str(Path(__file__).with_name('cloud_worker.py')),
                      '--user', str(Path(user).resolve())], creationflags=0x08000000,
                     stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)


def ensure_from_config(user):
    import correction_settings
    source = Path(user) / 'rime_frost.custom.yaml'
    enabled = correction_settings.load(source.read_text(encoding='utf-8-sig') if source.is_file() else '')['cloud_enabled']
    ensure_worker(user, enabled)
    return enabled


def process_started(pid):
    kernel = ctypes.WinDLL('kernel32', use_last_error=True)
    kernel.OpenProcess.restype = ctypes.c_void_p
    kernel.OpenProcess.argtypes = (ctypes.c_ulong, ctypes.c_int, ctypes.c_ulong)
    kernel.GetProcessTimes.argtypes = (ctypes.c_void_p, ctypes.c_void_p, ctypes.c_void_p, ctypes.c_void_p, ctypes.c_void_p)
    kernel.CloseHandle.argtypes = (ctypes.c_void_p,)
    handle = kernel.OpenProcess(0x1000, False, int(pid))
    if not handle: return 0
    values = [ctypes.c_ulonglong() for _ in range(4)]
    try:
        if not kernel.GetProcessTimes(handle, *[ctypes.byref(value) for value in values]): return 0
        return values[0].value
    finally:
        kernel.CloseHandle(handle)


def register_worker(user, pid):
    atomic(paths(user)[1] / 'worker.ini', '[worker]\npid=%d\nstarted=%d\n' % (pid, process_started(pid) if pid else 0))


if __name__ == '__main__':
    import argparse
    parser = argparse.ArgumentParser()
    parser.add_argument('--user', required=True)
    parser.add_argument('--ensure', action='store_true', required=True)
    args = parser.parse_args()
    try:
        ensure_from_config(args.user)
    except Exception as error:
        atomic(paths(args.user)[1] / 'worker-start-error.json',
               json.dumps({'created': time.time(), 'error': str(error)}, ensure_ascii=False))
        raise
