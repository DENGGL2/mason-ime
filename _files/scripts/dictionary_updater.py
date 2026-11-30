"""白霜发布版词库更新。保存备份、校验内容，不删除目录或批量删除文件。"""
from contextlib import contextmanager
from dataclasses import dataclass
from datetime import datetime, timedelta, timezone
import ctypes
import hashlib
import http.client
from html.parser import HTMLParser
import json
import os
from pathlib import Path, PurePosixPath
import re
import shutil
import urllib.error
import urllib.parse
import urllib.request
import uuid
import time
import zipfile
import github_updates
from update_state import state_lock
from dictionary_usage import unused_legacy

REPOSITORY = "https://github.com/gaboolic/rime-frost"
ASSET_NAME = "rime-frost-schemas.zip"
STATE_FILE = ".rime-mini-update.json"
SHANGHAI = timezone(timedelta(hours=8))
MAX_DOWNLOAD_BYTES = 160 * 1024 * 1024
MAX_EXPANDED_BYTES = 700 * 1024 * 1024


@dataclass
class UpdateResult:
    changed: bool
    message: str
    checked_at: str
    updated_at: str | None
    release: str


class UpdateCanceled(Exception):
    pass


@contextmanager
def cancellation(token):
    """Allow the settings window to signal cancellation without killing the writer."""
    if token is None:
        yield lambda: None
        return
    if not isinstance(token, str) or not re.fullmatch(r"[0-9a-f]{32}", token):
        raise ValueError("词库更新任务无效。")
    kernel = ctypes.WinDLL("kernel32", use_last_error=True)
    kernel.OpenEventW.argtypes = (ctypes.c_ulong, ctypes.c_int, ctypes.c_wchar_p)
    kernel.OpenEventW.restype = ctypes.c_void_p
    kernel.WaitForSingleObject.argtypes = (ctypes.c_void_p, ctypes.c_ulong)
    kernel.CloseHandle.argtypes = (ctypes.c_void_p,)
    handle = kernel.OpenEventW(0x100000, False, "Local\\Mason.Dictionary.Cancel." + token)
    if not handle:
        raise RuntimeError("无法连接词库更新窗口，请重新检查。")

    def check():
        if kernel.WaitForSingleObject(handle, 0) == 0:
            raise UpdateCanceled("已取消词库更新。")

    try:
        yield check
    finally:
        kernel.CloseHandle(handle)


def now_text():
    return datetime.now(SHANGHAI).strftime("%Y-%m-%d %H:%M")


def read_update_state(rime_dir):
    try:
        value = json.loads((Path(rime_dir) / STATE_FILE).read_text(encoding="utf-8"))
        return value if isinstance(value, dict) else {}
    except (OSError, ValueError):
        return {}


def state_text(state):
    if state.get("status") == "latest":
        updated = state.get("updated_at")
        return "已是最新" + (f" · 上次更新 {updated}" if updated else f" · {state.get('checked_at', '')} 已检查")
    if state.get("status") == "updated":
        return f"{state['updated_at']} 已更新到最新"
    return "尚未检查词库更新"


def _write_state(root, state):
    temporary = root / (".rime-mini-state-" + uuid.uuid4().hex + ".json")
    temporary.write_text(json.dumps(state, ensure_ascii=False, indent=2), encoding="utf-8")
    os.replace(temporary, root / STATE_FILE)


def validate_release(release):
    github_updates.version_tuple(release["tag"])
    url = github_updates.validate_asset_url(release["url"], REPOSITORY, release["tag"])
    if release["asset_name"] != ASSET_NAME or urllib.parse.unquote(url.rsplit("/", 1)[-1]) != ASSET_NAME:
        raise RuntimeError("找不到白霜拼音的词库包。")
    if not isinstance(release["size"], int) or not 0 <= release["size"] <= MAX_DOWNLOAD_BYTES:
        raise RuntimeError("词库包超出预期大小，已停止更新。")
    digest = release.get("digest") or ""
    if digest and not re.fullmatch(r"sha256:[0-9a-f]{64}", digest):
        raise RuntimeError("词库包校验信息格式无效。")
    return release


def latest_release():
    return validate_release(github_updates.latest_release(REPOSITORY, lambda version: ASSET_NAME))


class ReleaseNotesParser(HTMLParser):
    def __init__(self):
        super().__init__()
        self.parts = []
        self.depth = 0
        self.finished = False

    def handle_starttag(self, tag, attrs):
        if self.finished:
            return
        if tag == "div":
            if self.depth or "markdown-body" in (dict(attrs).get("class") or "").split():
                self.depth += 1
        if self.depth and tag in ("li", "br"):
            self.parts.append("\n")

    def handle_endtag(self, tag):
        if not self.depth:
            return
        if tag == "div":
            self.depth -= 1
            self.finished = self.depth == 0
        if tag in ("p", "li", "h1", "h2", "h3", "h4"):
            self.parts.append("\n")

    def handle_data(self, text):
        if self.depth:
            self.parts.append(text)


def release_notes(release):
    text = release.get("notes") or ""
    if not text.strip() and release.get("source") == "release-page":
        # The public asset list gives the checksum but contains no release notes.
        url = REPOSITORY + "/releases/tag/" + urllib.parse.quote(release["tag"], safe="")
        try:
            request = urllib.request.Request(url, headers={"User-Agent": "Mason-update"})
            with github_updates.open_retry(request, timeout=6, attempts=1) as response:
                parser = ReleaseNotesParser()
                parser.feed(github_updates.read_limited(response).decode("utf-8"))
            text = "".join(parser.parts)
        except (OSError, RuntimeError, UnicodeError):
            pass
    text = re.sub(r"<!--.*?-->|!\[[^\]]*\]\([^)]+\)", "", text, flags=re.S)
    text = re.sub(r"\[([^\]]+)\]\([^)]+\)", r"\1", text)
    notes = []
    for line in text.splitlines():
        line = line.strip(" \t#*-")
        if not line or line.casefold().startswith(("full changelog", "https://", "http://")):
            continue
        notes.append(line[:240])
        if len(notes) == 16:
            break
    return notes


def _same_archive(installed, release):
    if not installed.get("release_tag"):
        return False
    if github_updates.version_tuple(installed["release_tag"]) != github_updates.version_tuple(release["tag"]):
        return False
    asset = str(installed.get("asset_id") or "")
    old_digest = installed.get("release_digest") or asset.partition(":")[2]
    if old_digest and release.get("digest"):
        return old_digest == release["digest"]
    return bool(asset) and asset == str(release["asset_id"])


def _newer_local(installed, release):
    tag = installed.get("release_tag")
    return bool(tag and github_updates.version_tuple(tag) > github_updates.version_tuple(release["tag"]))


def check_update(rime_dir, *, details=False, release_provider=latest_release):
    root = Path(rime_dir).resolve()
    release = release_provider()
    installed = read_update_state(root)
    same_archive = _same_archive(installed, release)
    available = not _newer_local(installed, release) and (
        not same_archive or (details and not _current_matches(root, installed, unused_legacy(root))))
    if details and not available:
        installed.update(checked_at=now_text(), status="latest")
        _write_state(root, installed)
    current = installed.get("release_tag", "").removeprefix("v")
    return dict(has_update=available, current_version=current, release=release,
                notes=release_notes(release) if details and available else [],
                update_status=state_text(installed))


def download_release(release, destination, progress, check_cancel=lambda: None):
    for attempt in range(3):
        check_cancel()
        partial = destination.with_name(destination.name + '.part-' + str(attempt + 1))
        try:
            _download_once(release, partial, progress, check_cancel)
            os.replace(partial, destination)
            return
        except github_updates.NetworkError as error:
            check_cancel()
            if attempt == 2:
                raise RuntimeError('词库下载未完成，已重试。请稍后重试。\n' + str(error)) from error
            progress(dict(phase="download", message='词库下载中断，正在重试… ' + str(attempt + 2) + '/3'))
            time.sleep(.5 * (attempt + 1))


def _download_once(release, destination, progress, check_cancel):
    size = release.get("size", 0)
    downloaded = 0
    last_time, last_bytes = time.monotonic() - .12, 0
    digest = hashlib.sha256()
    try:
        def retry(message):
            check_cancel()
            progress(dict(phase="download", message=message))

        with github_updates.open_retry(github_updates.request(release["url"], binary=True), timeout=12,
                                       progress=retry) as response, destination.open("xb") as output:
            reported = int(response.headers.get("Content-Length") or 0)
            if reported > MAX_DOWNLOAD_BYTES or size and reported and size != reported:
                raise RuntimeError("下载大小与发布信息不一致。")
            size = size or reported
            while True:
                check_cancel()
                chunk = response.read(256 * 1024)
                if not chunk:
                    break
                downloaded += len(chunk)
                if downloaded > MAX_DOWNLOAD_BYTES:
                    raise RuntimeError("下载内容超出预期大小，当前词库保持原状。")
                output.write(chunk)
                digest.update(chunk)
                now = time.monotonic()
                if now - last_time >= .12 or downloaded == size:
                    progress(dict(phase="download", message="正在下载词库…", received=downloaded, total=size,
                                  bytes_per_second=(downloaded - last_bytes) / max(.01, now - last_time),
                                  percent=min(100, downloaded * 100 / size) if size else None))
                    last_time, last_bytes = now, downloaded
    except (github_updates.NetworkError, urllib.error.URLError, TimeoutError, OSError, http.client.HTTPException) as error:
        raise github_updates.NetworkError("词库下载未完成。\n" + str(error)) from error
    if size and downloaded != size:
        raise github_updates.NetworkError("词库包下载不完整。")
    expected = release.get("digest") or ""
    if expected.startswith("sha256:") and digest.hexdigest() != expected.removeprefix("sha256:"):
        raise RuntimeError("词库包校验失败，当前词库保持原状。")


def _allowed(relative):
    path = PurePosixPath(relative)
    if path.is_absolute() or not path.parts or ".." in path.parts or any(":" in part or "\\" in part for part in path.parts):
        return False
    if len(path.parts) > 1:
        return path.parts[0] in ("cn_dicts", "cn_dicts_cell", "en_dicts", "opencc")
    return relative.endswith(".dict.yaml") or relative in ("essay.txt", "zh-moqi.gram")


def _target(root, relative):
    if not _allowed(relative):
        raise RuntimeError("词库路径不符合预期，已停止更新。")
    result = (root / relative).resolve()
    if root not in result.parents:
        raise RuntimeError("词库目标路径超出用户目录，已停止更新。")
    return result


def _hash(path, check_cancel=lambda: None):
    if not path.is_file():
        return None
    digest = hashlib.sha256()
    with path.open("rb") as source:
        for chunk in iter(lambda: source.read(1024 * 1024), b""):
            check_cancel()
            digest.update(chunk)
    return digest.hexdigest()


def _current_matches(root, state, ignored=frozenset(), check_cancel=lambda: None):
    hashes = state.get("file_hashes")
    if not isinstance(hashes, dict) or not hashes:
        return False
    for relative, expected in hashes.items():
        if relative in ignored:
            continue
        if not isinstance(relative, str) or not _allowed(relative) or _hash(_target(root, relative), check_cancel) != expected:
            return False
    return True


def _stage_archive(archive_path, stage, ignored=frozenset(), check_cancel=lambda: None):
    hashes = {}
    with zipfile.ZipFile(archive_path) as archive:
        names = [entry.filename for entry in archive.infolist() if not entry.is_dir()]
        markers = [name for name in names if PurePosixPath(name).name == "rime_frost.schema.yaml"]
        if len(markers) != 1:
            raise RuntimeError("词库包结构不符合预期，当前词库保持原状。")
        prefix = markers[0][:-len("rime_frost.schema.yaml")]
        selected = []
        total = 0
        for entry in archive.infolist():
            if entry.is_dir() or not entry.filename.startswith(prefix):
                continue
            relative = entry.filename[len(prefix):]
            if relative in ignored or not _allowed(relative):
                continue
            if relative in hashes or any(name == relative for _, name in selected):
                raise RuntimeError("词库包中存在重复文件，已停止更新。")
            total += entry.file_size
            if total > MAX_EXPANDED_BYTES:
                raise RuntimeError("词库包解压大小超出预期，已停止更新。")
            selected.append((entry, relative))
        if not any(relative == "rime_frost.dict.yaml" for _, relative in selected) or not any(relative.startswith("cn_dicts/") for _, relative in selected):
            raise RuntimeError("词库包缺少核心词典，当前词库保持原状。")
        for entry, relative in selected:
            target = _target(stage, relative)
            target.parent.mkdir(parents=True, exist_ok=True)
            digest = hashlib.sha256()
            with archive.open(entry) as source, target.open("xb") as output:
                for chunk in iter(lambda: source.read(1024 * 1024), b""):
                    check_cancel()
                    digest.update(chunk)
                    output.write(chunk)
            hashes[relative] = digest.hexdigest()
    return hashes


def update_dictionary(rime_dir, weasel_dir, *, deploy_fn, progress=lambda message: None,
                      release_provider=latest_release, download_fn=None,
                      before_apply=lambda: None, after_apply=lambda: None, check_cancel=lambda: None):
    root = Path(rime_dir).resolve()
    if not root.is_dir():
        raise RuntimeError("用户词库目录不存在，请先安装输入法。")

    def report(phase, message, **details):
        progress(dict(phase=phase, message=message, **details))

    # Separate from the small availability state lock so the UI can keep reading status.
    with state_lock(root / STATE_FILE):
        check_cancel()
        report("check", "正在确认最新词库…")
        release = release_provider()
        previous = read_update_state(root)
        ignored = unused_legacy(root)
        checked = now_text()

        def already_latest(state):
            check_cancel()
            _write_state(root, dict(state, checked_at=checked, status="latest"))
            return UpdateResult(False, "已是最新。", checked, state.get("updated_at"), state["release_tag"])

        if _newer_local(previous, release) or (
                _same_archive(previous, release) and _current_matches(root, previous, ignored, check_cancel)):
            return already_latest(previous)

        run = root / ".rime-mini-updates" / (datetime.now(SHANGHAI).strftime("%Y%m%d-%H%M%S") + "-" + uuid.uuid4().hex[:8])
        stage, backup = run / "staged", run / "backup"
        stage.mkdir(parents=True, exist_ok=False)
        archive_path = run / ASSET_NAME
        report("download", "正在连接下载…", percent=0, total=release.get("size") or 0)
        if download_fn is None:
            download_release(release, archive_path, progress, check_cancel)
        else:
            download_fn(release, archive_path, progress)
        check_cancel()
        report("verify", "正在校验词库内容…")
        hashes = _stage_archive(archive_path, stage, ignored, check_cancel)
        changed = [relative for relative, expected in hashes.items()
                   if _hash(_target(root, relative), check_cancel) != expected]
        state = dict(release_id=release["id"], asset_id=release["asset_id"], release_tag=release["tag"],
                     release_digest=release.get("digest"), checked_at=checked, file_hashes=hashes,
                     updated_at=previous.get("updated_at"))
        if not changed:
            return already_latest(state)

        report("backup", "正在备份当前词库…")
        backup.mkdir()
        old = set()
        for relative in changed:
            check_cancel()
            target = _target(root, relative)
            if target.is_file():
                saved = _target(backup, relative)
                saved.parent.mkdir(parents=True, exist_ok=True)
                shutil.copy2(target, saved)
                old.add(relative)
        check_cancel()
        written = []
        try:
            before_apply()
            report("apply", "正在写入新词库…", percent=0)
            for index, relative in enumerate(changed, 1):
                check_cancel()
                target = _target(root, relative)
                target.parent.mkdir(parents=True, exist_ok=True)
                os.replace(_target(stage, relative), target)
                written.append(relative)
                report("apply", "正在写入新词库…", percent=100 * index / len(changed))
            check_cancel()
            report("deploy", "正在部署最新词库…")
            success, error = deploy_fn(weasel_dir)
            if not success:
                raise RuntimeError("词库部署未完成：" + error)
            check_cancel()
            updated = now_text()
            state.update(status="updated", updated_at=updated, backup_dir=str(backup))
            _write_state(root, state)
        except Exception as error:
            if written:
                report("rollback", "正在恢复原词库…")
                try:
                    for relative in reversed(written):
                        target = _target(root, relative)
                        if relative in old:
                            shutil.copy2(_target(backup, relative), target)
                        else:
                            os.replace(target, _target(stage, relative))
                    restored, detail = deploy_fn(weasel_dir)
                    if not restored:
                        raise RuntimeError(detail)
                except Exception as recovery:
                    raise RuntimeError("词库恢复未完成。备份位置：" + str(backup) + "\n" + str(recovery)) from error
            if isinstance(error, UpdateCanceled):
                raise
            raise RuntimeError("更新未完成。原词库已保留。\n" + str(error)) from error
        finally:
            after_apply()
        return UpdateResult(True, updated + " 已更新到最新词库。", checked, updated, release["tag"])
