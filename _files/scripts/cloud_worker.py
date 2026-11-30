"""Debounced Sogou cloud queries, off the IME thread.

The binary protocol follows librime-cloud/scripts/lua/sougou.lua; original
project attribution and licences are retained in THIRD_PARTY_NOTICES.md.
"""
import argparse
import ctypes
import json
import os
from pathlib import Path
import queue
import re
import struct
import threading
import time
import unicodedata
import urllib.request
from cloud_controller import atomic, mutex_name, paths, runtime, register_worker

URL = 'https://shouji.sogou.com/web_ime/mobile.php?durtot=0&h=000000000000000&r=store_mf_wandoujia&v=3.7'

def eligible_code(code):
    return isinstance(code, str) and bool(re.fullmatch(r"[a-z][a-z']{2,31}", code)) \
        and code[0] not in 'uv' and code not in ('rj', 'sj', 'xq', 'nl')


def serialize(code):
    if not eligible_code(code): raise ValueError('Invalid cloud code.')
    encoded = code.encode('ascii')
    data = bytes([len(encoded) + 10]) + b'\0\5\0\0\0\0\1' + bytes([len(encoded)]) + encoded
    checksum = 0
    for value in data: checksum ^= value
    return data + bytes([checksum])


def parse_response(data):
    if len(data) < 20 or data[0] + 2 != len(data): raise ValueError('Invalid cloud response length.')
    count = struct.unpack_from('<H', data, 18)[0]
    if count > 32: raise ValueError('Invalid cloud word count.')
    pos, words = 20, []
    def size():
        nonlocal pos
        if pos + 2 > len(data): raise ValueError('Truncated cloud response.')
        value = struct.unpack_from('<H', data, pos)[0]; pos += 2
        return value
    def take(length):
        nonlocal pos
        if pos + length > len(data): raise ValueError('Truncated cloud word.')
        value = data[pos:pos + length]; pos += length
        return value
    for _ in range(count):
        length = size()
        if length > 255 or length % 2: raise ValueError('Invalid cloud word length.')
        raw = take(length)
        if raw:
            word = raw.decode('utf-16-le').strip()
            if word and len(word) <= 48 and not any(unicodedata.category(char).startswith('C') for char in word):
                if word not in words: words.append(word)
        take(size()); take(size()); take(1)
    return words[:5]


def query(code):
    request = urllib.request.Request(URL, data=serialize(code), method='POST',
        headers={'Content-Type': 'application/octet-stream', 'User-Agent': 'MasonIME/2.4.11'})
    with urllib.request.urlopen(request, timeout=2.0) as response:
        if response.status != 200: raise ValueError('Cloud service did not return success.')
        data = response.read(2048)
    return parse_response(data)


def read_request(cache):
    try:
        value = json.loads((cache / 'request.json').read_text(encoding='utf-8'))
        if not isinstance(value, dict) or value.get('version') != 1 or value.get('cancel'):
            return None
        if not re.fullmatch(r'[A-Za-z0-9_-]{1,80}', value.get('token', '')):
            return None
        raw = value.get('input')
        if 'query' in value and (not isinstance(raw, str) or not re.fullmatch(r"[a-z][a-z;']{2,31}", raw)):
            return None
        query = value.get('query', raw)
        if not eligible_code(query):
            return None
        age = time.time() - float(value['created'])
        value['query'] = query
        return value if -2 <= age <= 15 else None
    except (OSError, ValueError, KeyError, TypeError): return None


def publish(cache, request, words, error=''):
    reply = dict(version=1, token=request['token'], input=request['input'], words=words,
                 created=time.time(), error=error)
    atomic(cache / 'reply.json', json.dumps(reply, ensure_ascii=False))
    atomic(cache / 'ready.ini', '[result]\nrevision=' + request['token'] + '\n')


def serve(user, provider=query, stop_event=None):
    _, cache = paths(user)
    recent = {}
    active, stable, since, completed, backoff = None, '', 0.0, '', 0.0
    while runtime(user).get('enabled') == '1' and not (stop_event and stop_event.is_set()):
        now = time.monotonic(); request = read_request(cache)
        token = request['token'] if request else ''
        if token != stable: stable, since = token, now
        if active and not active[1].empty():
            old, results = active; words, error = results.get(); active = None
            current = read_request(cache)
            if current and current['token'] == old['token'] and runtime(user).get('enabled') == '1':
                publish(cache, old, words, error); completed = old['token']
                if not error:
                    recent[old['query']] = (now, words)
                    if len(recent) > 128:
                        recent.pop(next(iter(recent)))
            if error: backoff = now + 2
        if active is None and request and token != completed and now - since >= .20 and now >= backoff:
            saved = recent.get(request['query'])
            if saved and now - saved[0] <= 300:
                publish(cache, request, saved[1]); completed = token
                continue
            results = queue.Queue(1)
            def fetch(captured=request, output=results):
                try: output.put((provider(captured['query']), ''))
                except Exception as error: output.put(([], str(error)))
            threading.Thread(target=fetch, daemon=True).start(); active = request, results
        time.sleep(.05 if request or active else .10)


def main():
    parser = argparse.ArgumentParser(); parser.add_argument('--user', required=True); args = parser.parse_args()
    kernel = ctypes.WinDLL('kernel32', use_last_error=True)
    kernel.CreateMutexW.restype = ctypes.c_void_p
    kernel.CreateMutexW.argtypes = (ctypes.c_void_p, ctypes.c_int, ctypes.c_wchar_p)
    kernel.WaitForSingleObject.argtypes = (ctypes.c_void_p, ctypes.c_ulong)
    kernel.ReleaseMutex.argtypes = (ctypes.c_void_p,)
    kernel.CloseHandle.argtypes = (ctypes.c_void_p,)
    handle = kernel.CreateMutexW(None, False, mutex_name(args.user))
    if not handle: return
    acquired = kernel.WaitForSingleObject(handle, 0) in (0, 128)
    try:
        if acquired:
            register_worker(args.user, os.getpid())
            serve(Path(args.user))
    finally:
        if acquired:
            try: register_worker(args.user, 0)
            finally: kernel.ReleaseMutex(handle)
        kernel.CloseHandle(handle)


if __name__ == '__main__': main()
