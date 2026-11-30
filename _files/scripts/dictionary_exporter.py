"""Export personal dictionaries as a verified, consistent copy; never relocate Rime."""
from contextlib import ExitStack, contextmanager
import ctypes
from ctypes import wintypes
import hashlib
import os
from pathlib import Path
import shutil
import time
import uuid
import cloud_controller
import correction_settings
from learning_history import HISTORY_NAME, FORGOTTEN_NAME


def regular(path):
    stat = path.lstat()
    if path.is_symlink() or getattr(stat, 'st_file_attributes', 0) & 0x400:
        raise RuntimeError('个人词库包含链接目录，无法安全导出：' + path.name)
    return path


def personal_items(user):
    """Select only personal words and their event history from the live directory."""
    root = regular(Path(user)).resolve()
    files, directories = [], []
    for item in sorted(root.iterdir()):
        if item.name.startswith('[可删除]'):
            continue
        if item.name.endswith('.userdb') and item.is_dir():
            regular(item)
            directories.append(item.relative_to(root))
            for base, children, names in os.walk(item, followlinks=False):
                for name in children:
                    regular(Path(base) / name)
                    directories.append((Path(base) / name).relative_to(root))
                for name in sorted(names):
                    path = regular(Path(base) / name)
                    if not path.is_file():
                        raise RuntimeError('词库包含非普通文件：' + path.name)
                    files.append(path.relative_to(root))
        elif item.name in (HISTORY_NAME, FORGOTTEN_NAME, 'custom_phrase.txt') or item.name.endswith('.userdb.txt'):
            if item.is_file():
                regular(item)
                files.append(item.relative_to(root))
    return root, files, directories


@contextmanager
def frozen_file(path):
    """Deny writes/deletes while copying LevelDB manifests, WALs and learning data."""
    kernel = ctypes.WinDLL('kernel32', use_last_error=True)
    kernel.CreateFileW.argtypes = (wintypes.LPCWSTR, wintypes.DWORD, wintypes.DWORD, ctypes.c_void_p,
                                  wintypes.DWORD, wintypes.DWORD, wintypes.HANDLE)
    kernel.CreateFileW.restype = wintypes.HANDLE
    kernel.CloseHandle.argtypes = (wintypes.HANDLE,)
    handle = kernel.CreateFileW(str(path), 0x80000000, 1, None, 3, 0x80, None)
    if handle == ctypes.c_void_p(-1).value:
        raise RuntimeError('个人词库仍在写入，请稍后再导出：' + path.name)
    try:
        yield
    finally:
        kernel.CloseHandle(handle)


def sha(path):
    digest = hashlib.sha256()
    with path.open('rb') as stream:
        for block in iter(lambda: stream.read(1024 * 1024), b''):
            digest.update(block)
    return digest.hexdigest()


def export_dictionary(user, parent, weasel, progress=lambda message: None,
                      stop_fn=None, start_fn=None, suspend_fn=cloud_controller.suspend,
                      resume_fn=cloud_controller.resume):
    if stop_fn is None or start_fn is None:
        import settings_core
        stop_fn = stop_fn or settings_core.stop_server
        start_fn = start_fn or settings_core.start_server
    root = regular(Path(user)).resolve()
    parent = Path(parent).resolve(strict=True)
    if not parent.is_dir() or parent == root or root in parent.parents:
        raise RuntimeError('请选择用户数据目录以外的位置。')
    stamp = time.strftime('%Y%m%d-%H%M%S') + '-' + uuid.uuid4().hex[:6]
    target = parent / '用户数据'
    if target.exists():
        target = parent / ('用户数据-' + stamp)
    staging = parent / ('用户数据-导出中-' + stamp)
    if staging.parent != parent or target.parent != parent:
        raise RuntimeError('导出位置无效。')
    suspended = False
    stopped = False
    try:
        suspend_fn(root); suspended = True
        progress('正在准备个人词库…')
        stopped = True
        stop_fn(weasel)
        root, files, directories = personal_items(root)
        if not files:
            raise RuntimeError('当前没有可导出的个人词库。')
        with ExitStack() as locks:
            for relative in files:
                locks.enter_context(frozen_file(root / relative))
            # Recheck the file set after locking it, before producing the snapshot.
            if personal_items(root)[1] != files:
                raise RuntimeError('个人词库刚发生变化，请稍后重试。')
            generated = {}
            if Path(HISTORY_NAME) in files:
                for name in ('rime_frost.custom.yaml', 'user.yaml', correction_settings.PORTABLE_NAME):
                    config = root / name
                    if config.is_file():
                        locks.enter_context(frozen_file(regular(config)))
                generated[correction_settings.PORTABLE_NAME] = correction_settings.portable_text(
                    correction_settings.load_user(root))
                # An empty source deletion log must replace a stale one on restore.
                if Path(FORGOTTEN_NAME) not in files:
                    generated[FORGOTTEN_NAME] = 'v1\t' + uuid.uuid4().hex + '\n'
            staging.mkdir(exist_ok=False)
            for relative in directories:
                (staging / relative).mkdir(parents=True, exist_ok=True)
            for relative in files:
                source, destination = root / relative, staging / relative
                destination.parent.mkdir(parents=True, exist_ok=True)
                shutil.copy2(source, destination)
                if sha(source) != sha(destination):
                    raise RuntimeError('导出文件校验失败：' + source.name)
            for name, content in generated.items():
                (staging / name).write_bytes(content.encode('ascii'))
            staging.rename(target)  # A concurrent export cannot overwrite an existing one.
        progress('个人词库已导出。')
        return dict(path=str(target), files=len(files) + len(generated),
                    message='个人词库已导出到：\n' + str(target))
    except Exception:
        if staging.exists():
            failed = parent / ('[可删除]用户数据-导出未完成-' + stamp)
            staging.rename(failed)
        raise
    finally:
        try:
            if stopped:
                start_fn(weasel)
        finally:
            if suspended:
                resume_fn(root)
