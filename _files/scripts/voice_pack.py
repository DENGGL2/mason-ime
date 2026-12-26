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


PARAFORMER_REPO = "https://huggingface.co/csukuangfj/sherpa-onnx-streaming-paraformer-bilingual-zh-en/resolve/main/"
MODEL_FILES = {
    "encoder.int8.onnx": (165_462_184, "81a70226a8934e6ed92aa1d4fc486b428b5398e2f2619ed4897b7294cab90e9a"),
    "decoder.int8.onnx": (71_664_561, "f3cca9f77bb9d93c8fcbfb63ae617b6b1ee96818df3aa3b151c40658fe38594f"),
    "tokens.txt": (75_756, "59aba8873a2ed1e122c25fee421e25f283b63290efbde85c1f01a853d83cb6e6"),
    "gtcrn_simple.onnx": (535_638, "e77603ac0c23dac3227dd2d7135b3a585cbee2679048aecfa886657d3ae1b534"),
}
MODEL_SIZE = sum(size for size, _ in MODEL_FILES.values())
GTCRN_URL = "https://github.com/k2-fsa/sherpa-onnx/releases/download/speech-enhancement-models/gtcrn_simple.onnx"
RUNTIME = Asset(
    "v2.0.4", "sherpa-onnx-v2.0.4-win-x64-shared-MT-Release-no-tts-lib", 8_477_986,
    "cb82aa455d4058ab68b64ba0db79f35aabc407c93b679608116555ea1b6a18ae",
)
RUNTIME_FILES = {
    "sherpa-onnx-c-api.dll": (5_258_240, "7040c4df0b2ef8aceed05e63e5ed97fc23377122b84a6b86798695f879dac57e"),
    "onnxruntime.dll": (17_799_168, "7f66f939a881baf4f46a2216496798edf4a1429878b646d12674aa62f27d8a25"),
    "onnxruntime_providers_shared.dll": (104_960, "551d0e1fe4c227d8542314ba718d52f4379e0c7bfe729a37c59833a884e27b4d"),
}
FINALIZER_PACKS = {
    "sensevoice": {
        "folder": "voice-model-sensevoice",
        "label": "SenseVoice 校正模型",
        "asset": Asset("asr-models", "sherpa-onnx-sense-voice-zh-en-ja-ko-yue-int8-2024-07-17",
                        163_002_883, "7d1efa2138a65b0b488df37f8b89e3d91a60676e416f515b952358d83dfd347e"),
        "files": {
            "model.int8.onnx": (239_233_841, "c71f0ce00bec95b07744e116345e33d8cbbe08cef896382cf907bf4b51a2cd51"),
            "tokens.txt": (315_894, None),
        },
    },
    "xasr": {
        "folder": "voice-model-xasr",
        "label": "X-ASR 定稿模型",
        "asset": Asset("asr-models", "sherpa-onnx-x-asr-zipformer-transducer-zh-en-punct-int8-2026-06-03",
                        136_396_739, "5d02c36d7b44e886b7c8f0d8e051f8713acab96c264bb6ef9e718be39a6a2224"),
        "files": {
            "bpe.model": (119_265, "f87a38025a5fdd1e4e9591f6a44bb81295097ce0b80df6f4ab9f44e52c64ca5f"),
            "decoder-epoch-99-avg-1.onnx": (11_309_084, "72f47405d3c1033bebccbef82f90071e7b4ba3e71b9c986f2b74244b25723aed"),
            "encoder-epoch-99-avg-1.int8.onnx": (161_015_713, "7f6aa62056efd8af9da13e0faa81cd3f284d2fb2e3b63de56fd2dfd3450910dc"),
            "joiner-epoch-99-avg-1.int8.onnx": (2_581_422, "aedb7fa697b2ab43f20499826fff7c997eea7d67db77be97769aeeeb726e63b3"),
            "tokens.txt": (58_806, None),
        },
    },
}
LICENSE_FILES = ("sherpa-onnx-LICENSE.txt", "onnxruntime-LICENSE.txt", "onnxruntime-ThirdPartyNotices.txt")
TOTAL = MODEL_SIZE + RUNTIME.size


def matches(path, size, expected):
    if not path.is_file() or path.stat().st_size != size:
        return False
    if expected is None:
        return True
    digest = hashlib.sha256()
    with path.open("rb") as source:
        for block in iter(lambda: source.read(1024 * 1024), b""):
            digest.update(block)
    return digest.hexdigest() == expected


def complete(directory):
    return all(matches(directory / name, size, digest)
               for name, (size, digest) in (MODEL_FILES | RUNTIME_FILES).items())


def download_file(cache, name, size, sha256, url, offset, progress, total=TOTAL, label="普通话语音包"):
    destination = cache / name
    partial = destination.with_name(destination.name + ".part")

    def report(received, speed=0, message=None):
        if message is None:
            message = "正在下载" + label + "…"
        progress(dict(phase="download", message=message, received=offset + received, total=total,
                      bytes_per_second=speed, percent=(offset + received) * 100 / total))

    if matches(destination, size, sha256):
        report(size, message="正在读取本机缓存…")
        return destination

    for attempt in range(3):
        received = partial.stat().st_size if partial.is_file() else 0
        if received >= size:
            if matches(partial, size, sha256):
                partial.replace(destination)
                report(size)
                return destination
            with partial.open("wb"):
                pass
            received = 0

        req = request(url, binary=True)
        if received:
            req.add_header("Range", f"bytes={received}-")
        report(received)

        try:
            with open_retry(req, timeout=15, attempts=1) as response:
                if response.status == 200:
                    received = 0
                elif response.status != 206 or response.headers.get("Content-Range") != f"bytes {received}-{size - 1}/{size}":
                    raise RuntimeError("语音包服务器返回了无效的文件范围。")
                length = response.headers.get("Content-Length")
                if length and int(length) != size - received:
                    raise RuntimeError("语音包大小与发布记录不一致。")
                last = time.monotonic()
                last_bytes = received
                with partial.open("ab" if received else "wb") as output:
                    while True:
                        block = response.read(64 * 1024)
                        if not block:
                            break
                        received += len(block)
                        if received > size:
                            raise RuntimeError("语音包大小与发布记录不一致。")
                        output.write(block)
                        now = time.monotonic()
                        if now - last >= .15:
                            report(received, (received - last_bytes) / (now - last))
                            last, last_bytes = now, received
                if received != size:
                    raise NetworkError("语音包下载未完成。")
        except (NetworkError, urllib.error.URLError, http.client.HTTPException, TimeoutError, ConnectionError) as error:
            if attempt == 2:
                raise RuntimeError("语音包下载中断，请重试。已下载的部分会保留。") from error
            report(received, message="连接中断，正在重新连接…")
            time.sleep(.5 * (attempt + 1))
            continue

        report(received, message="语音包下载完成，正在校验…")
        if not matches(partial, size, sha256):
            with partial.open("wb"):
                pass
            raise RuntimeError("语音包校验失败，请重新下载。")
        partial.replace(destination)
        return destination


def download_archive(cache, asset, offset, progress, total=TOTAL, label="普通话语音包"):
    url = "https://github.com/k2-fsa/sherpa-onnx/releases/download/" + asset.tag + "/" + asset.name + ".tar.bz2"
    return download_file(cache, asset.name + ".tar.bz2", asset.size, asset.sha256, url, offset, progress,
                         total=total, label=label)


def extract(archive, asset, directory, files, subdir=""):
    prefix = asset.name + "/" + subdir
    remaining = {prefix + name: name for name in files}
    with tarfile.open(archive, "r|bz2") as package:
        for member in package:
            name = remaining.pop(member.name, None)
            if name is None:
                continue
            if not member.isfile():
                raise RuntimeError(f"语音包包含无效文件：{member.name}（不是普通文件）。")
            if member.size != files[name][0]:
                raise RuntimeError(f"语音包包含无效文件：{member.name}（预期 {files[name][0]} 字节，实际 {member.size} 字节）。")
            with package.extractfile(member) as source, (directory / name).open("wb") as output:
                shutil.copyfileobj(source, output, 1024 * 1024)
            if not remaining:
                return
    raise RuntimeError("语音包内容不完整。")


def install(profile, *, progress):
    profile = Path(profile).resolve()
    destination = profile / "voice-model-paraformer"
    cache = profile / "语音包缓存" / "paraformer"
    downloads = cache / "downloads"
    cache.mkdir(parents=True, exist_ok=True)
    downloads.mkdir(exist_ok=True)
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
            offset = 0
            for name, (size, digest) in MODEL_FILES.items():
                local = pending / name
                if matches(local, size, digest):
                    progress(dict(phase="download", message="正在校验已下载文件…",
                                  received=offset + size, total=TOTAL,
                                  bytes_per_second=0, percent=(offset + size) * 100 / TOTAL))
                else:
                    url = GTCRN_URL if name == "gtcrn_simple.onnx" else PARAFORMER_REPO + name
                    cached = download_file(downloads, name, size, digest, url, offset, progress)
                    cached.replace(local)
                offset += size
            runtime = download_archive(downloads, RUNTIME, MODEL_SIZE, progress)
            progress(dict(phase="verify", message="正在解包并校验语音包…", percent=100))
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


def install_finalizer(profile, model, *, progress):
    spec = FINALIZER_PACKS.get(model)
    if spec is None:
        raise RuntimeError("不支持的离线校正模型。")
    profile = Path(profile).resolve()
    destination = profile / spec["folder"]
    cache = profile / "语音包缓存" / model
    downloads = cache / "downloads"
    cache.mkdir(parents=True, exist_ok=True)
    downloads.mkdir(exist_ok=True)
    files = spec["files"]

    with (cache / "download.lock").open("a+b") as lock:
        try:
            msvcrt.locking(lock.fileno(), msvcrt.LK_NBLCK, 1)
        except OSError as error:
            raise RuntimeError(spec["label"] + "正在下载，请稍候。") from error

        if all(matches(destination / name, size, digest) for name, (size, digest) in files.items()):
            progress(dict(phase="verify", message=spec["label"] + "已安装", percent=100))
            return

        pending = cache / "pending"
        pending.mkdir(exist_ok=True)
        if not all(matches(pending / name, size, digest) for name, (size, digest) in files.items()):
            asset = spec["asset"]
            archive = download_archive(downloads, asset, 0, progress, total=asset.size, label=spec["label"])
            progress(dict(phase="verify", message="正在校验并解包" + spec["label"] + "…", percent=100))
            extract(archive, asset, pending, files)
            if not all(matches(pending / name, size, digest) for name, (size, digest) in files.items()):
                raise RuntimeError(spec["label"] + "文件校验失败，请重试。")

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
