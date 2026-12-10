"""Download and verify Mason's optional Windows x64 Mandarin speech pack."""
import hashlib
import http.client
import msvcrt
from pathlib import Path
import shutil
import tarfile
import time
from typing import NamedTuple
import urllib.error
import uuid

from github_updates import NetworkError, open_retry, request


class Asset(NamedTuple):
    tag: str
    name: str
    size: int
    sha256: str


MODEL = Asset(
    "asr-models", "sherpa-onnx-streaming-zipformer-zh-int8-2025-06-30", 132_634_597,
    "5a2832047ea1f97dd0dc595b816c230c4bafad65cfc0341fa57517cadc50afd0",
)
RUNTIME = Asset(
    "v2.0.4", "sherpa-onnx-v2.0.4-win-x64-shared-MT-Release-no-tts-lib", 8_477_986,
    "cb82aa455d4058ab68b64ba0db79f35aabc407c93b679608116555ea1b6a18ae",
)
MODEL_FILES = {
    "decoder.onnx": (5_165_083, "06522ad63cec0fdf6809f4e1db9bb4f7d710c34582e3b35db62ac60eccafac7e"),
    "encoder.int8.onnx": (161_141_793, "5ac51e27981bb4dab01bb9be4958453ba50c3b61c063ddda0eab23fd3671aa4f"),
    "joiner.int8.onnx": (1_033_416, "b34584dc6f561089e1d747fedebb3765f2caa72c927ef54d7ca55e5ae40a814b"),
    "tokens.txt": (20_628, "6193c7ea1c96d0d9a1e9652789b40d13a8a913b434a5451e93158f5a09fd6652"),
}
RUNTIME_FILES = {
    "sherpa-onnx-c-api.dll": (5_258_240, "7040c4df0b2ef8aceed05e63e5ed97fc23377122b84a6b86798695f879dac57e"),
    "onnxruntime.dll": (17_799_168, "7f66f939a881baf4f46a2216496798edf4a1429878b646d12674aa62f27d8a25"),
    "onnxruntime_providers_shared.dll": (104_960, "551d0e1fe4c227d8542314ba718d52f4379e0c7bfe729a37c59833a884e27b4d"),
}
LICENSE_FILES = ("sherpa-onnx-LICENSE.txt", "onnxruntime-LICENSE.txt", "onnxruntime-ThirdPartyNotices.txt")
TOTAL = MODEL.size + RUNTIME.size


def matches(path, size, expected):
    if not path.is_file() or path.stat().st_size != size:
        return False
    digest = hashlib.sha256()
    with path.open("rb") as source:
        for block in iter(lambda: source.read(1024 * 1024), b""):
            digest.update(block)
    return digest.hexdigest() == expected


def complete(directory):
    return all(matches(directory / name, size, digest)
               for name, (size, digest) in (MODEL_FILES | RUNTIME_FILES).items())


def archive_path(cache, asset):
    return cache / (asset.name + ".tar.bz2")


def download_archive(cache, asset, offset, progress):
    destination = archive_path(cache, asset)
    partial = destination.with_suffix(".bz2.part")

    def report(received, speed=0, message="正在下载普通话语音包…"):
        progress(dict(phase="download", message=message, received=offset + received, total=TOTAL,
                      bytes_per_second=speed, percent=(offset + received) * 100 / TOTAL))

    if matches(destination, asset.size, asset.sha256):
        report(asset.size, message="正在读取本机缓存…")
        return destination

    for attempt in range(3):
        received = partial.stat().st_size if partial.is_file() else 0
        if received >= asset.size:
            if matches(partial, asset.size, asset.sha256):
                partial.replace(destination)
                report(asset.size)
                return destination
            with partial.open("wb"):
                pass
            received = 0

        url = "https://github.com/k2-fsa/sherpa-onnx/releases/download/" + asset.tag + "/" + destination.name
        req = request(url, binary=True)
        if received:
            req.add_header("Range", f"bytes={received}-")
        report(received)

        try:
            with open_retry(req, timeout=15, attempts=1) as response:
                if response.status == 200:
                    received = 0
                elif response.status != 206 or response.headers.get("Content-Range") != f"bytes {received}-{asset.size - 1}/{asset.size}":
                    raise RuntimeError("语音包服务器返回了无效的文件范围。")
                length = response.headers.get("Content-Length")
                if length and int(length) != asset.size - received:
                    raise RuntimeError("语音包大小与发布记录不一致。")
                last = time.monotonic()
                last_bytes = received
                with partial.open("ab" if received else "wb") as output:
                    while True:
                        block = response.read(64 * 1024)
                        if not block:
                            break
                        received += len(block)
                        if received > asset.size:
                            raise RuntimeError("语音包大小与发布记录不一致。")
                        output.write(block)
                        now = time.monotonic()
                        if now - last >= .15:
                            report(received, (received - last_bytes) / (now - last))
                            last, last_bytes = now, received
                if received != asset.size:
                    raise NetworkError("语音包下载未完成。")
        except (NetworkError, urllib.error.URLError, http.client.HTTPException, TimeoutError, ConnectionError) as error:
            if attempt == 2:
                raise RuntimeError("语音包下载中断，请重试。已下载的部分会保留。") from error
            report(received, message="连接中断，正在重新连接…")
            time.sleep(.5 * (attempt + 1))
            continue

        report(received, message="语音包下载完成，正在校验…")
        if not matches(partial, asset.size, asset.sha256):
            with partial.open("wb"):
                pass
            raise RuntimeError("语音包校验失败，请重新下载。")
        partial.replace(destination)
        return destination


def extract(archive, asset, directory, files, subdir=""):
    prefix = asset.name + "/" + subdir
    remaining = {prefix + name: name for name in files}
    with tarfile.open(archive, "r|bz2") as package:
        for member in package:
            name = remaining.pop(member.name, None)
            if name is None:
                continue
            if not member.isfile() or member.size != files[name][0]:
                raise RuntimeError("语音包包含无效文件。")
            with package.extractfile(member) as source, (directory / name).open("wb") as output:
                shutil.copyfileobj(source, output, 1024 * 1024)
            if not remaining:
                return
    raise RuntimeError("语音包内容不完整。")


def install(profile, *, progress):
    profile = Path(profile).resolve()
    destination = profile / "voice-model"
    cache = profile / "语音包缓存"
    cache.mkdir(exist_ok=True)
    with (cache / "download.lock").open("a+b") as lock:
        try:
            msvcrt.locking(lock.fileno(), msvcrt.LK_NBLCK, 1)
        except OSError as error:
            raise RuntimeError("语音包正在下载，请稍候。") from error
        if complete(destination):
            return

        pending = cache / "pending"
        pending.mkdir(exist_ok=True)
        progress(dict(phase="verify", message="正在检查本机缓存…", percent=0))
        if not complete(pending):
            model = download_archive(cache, MODEL, 0, progress)
            runtime = download_archive(cache, RUNTIME, MODEL.size, progress)
            progress(dict(phase="verify", message="正在解包并校验语音包…", percent=100))
            extract(model, MODEL, pending, MODEL_FILES)
            extract(runtime, RUNTIME, pending, RUNTIME_FILES, "lib/")
            if not complete(pending):
                raise RuntimeError("语音包文件校验失败，请重试。")
        else:
            progress(dict(phase="verify", message="已校验本机缓存，正在安装…", percent=100))

        licenses = Path(__file__).resolve().parent.parent / "ui" / "voice-licenses"
        for name in LICENSE_FILES:
            shutil.copyfile(licenses / name, pending / name)

        backup = None
        if destination.exists():
            backup = cache / ("previous-" + uuid.uuid4().hex)
            destination.rename(backup)
        try:
            pending.rename(destination)
        except OSError:
            if backup is not None and not destination.exists():
                backup.rename(destination)
            raise

        # These two verified archives were created for this download.
        try:
            archive_path(cache, MODEL).unlink(missing_ok=True)
        except OSError:
            pass
        try:
            archive_path(cache, RUNTIME).unlink(missing_ok=True)
        except OSError:
            pass
