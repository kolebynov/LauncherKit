"""Upload one local file using a Feed Editor ticket supplied on standard input."""

import argparse
import hashlib
import http.client
import json
import mimetypes
import os
import signal
import ssl
import stat
import sys
import threading
import time
from concurrent.futures import FIRST_COMPLETED, ThreadPoolExecutor, wait
from contextlib import closing, suppress
from urllib.parse import urlsplit


WORKERS = 4
MIB = 1024 * 1024
PART_LIMIT = 128 * MIB


class UploadError(Exception):
    """Only local, non-sensitive messages may be displayed."""


class RequestError(UploadError):
    def __init__(self, operation, status=None):
        self.transient = status in (None, 408, 429, 500, 502, 503, 504)
        reason = f'HTTP {status}' if status else 'connection failed'
        super().__init__(f'{operation}: {reason}')


def request(url, method, headers, body, operation):
    # http.client never follows redirects. Keep editor credentials and signed PUTs separate.
    target = urlsplit(url)
    if not target.hostname or target.username is not None or target.fragment:
        raise UploadError('Invalid upload URL.')
    connection = http.client.HTTPSConnection
    if target.scheme != 'https':
        if method != 'PUT' or target.scheme != 'http' or target.hostname not in ('127.0.0.1', '::1'):
            raise UploadError('HTTPS required.')
        connection = http.client.HTTPConnection
    path = target.path + ('?' + target.query if target.query else '')
    try:
        with closing(connection(target.hostname, target.port, timeout=60)) as client:
            client.request(method, path, body, headers)
            with client.getresponse() as response:
                if not 200 <= response.status < 300:
                    raise RequestError(operation, response.status)
                if method == 'PUT':
                    tag = response.getheader('ETag')
                    if not tag or not tag.strip():
                        raise UploadError('Storage did not return an ETag.')
                    return tag
                if response.status != 204:
                    return json.loads(response.read(65536))
    except ssl.SSLCertVerificationError:
        raise UploadError('TLS certificate verification failed.') from None
    except (OSError, http.client.HTTPException):
        raise RequestError(operation) from None


def send_part(post, number, data, stopped):
    def chunks():
        view = memoryview(data)
        for offset in range(0, len(view), 1024 * 1024):
            if stopped.is_set():
                raise UploadError('Cancelled.')
            yield view[offset:offset + 1024 * 1024]

    for attempt in range(3):
        if stopped.is_set():
            raise UploadError('Cancelled.')
        try:
            signed = post(f'parts/{number}')
            headers = signed['headers']
            if not any(name.lower() == 'content-length' for name in headers):
                headers['Content-Length'] = str(len(data))
            return request(signed['url'], 'PUT', headers, chunks(), f'Upload part {number}')
        except RequestError as error:
            if not error.transient or attempt == 2 or stopped.wait(2 ** attempt):
                raise


def transfer(post, source, size, plan):
    length, count = plan['partSize'], plan['partCount']
    if not 0 < length <= PART_LIMIT or count != max(1, (size + length - 1) // length) or count > 10000:
        raise UploadError('Invalid upload plan.')
    digest = hashlib.sha256()
    etags = [None] * count
    pending = {}
    stopped = threading.Event()
    sent = finished = uploaded = 0
    started = time.monotonic()
    with ThreadPoolExecutor(max_workers=WORKERS) as pool:
        try:
            while finished < count:
                while sent < count and len(pending) < WORKERS:
                    expected = min(length, size - sent * length)
                    data = source.read(expected)
                    if len(data) != expected:
                        raise UploadError('File changed during upload.')
                    digest.update(data)
                    pending[pool.submit(send_part, post, sent + 1, data, stopped)] = sent
                    del data
                    sent += 1
                done, _ = wait(pending, timeout=0.5, return_when=FIRST_COMPLETED)
                for future in done:
                    index = pending.pop(future)
                    etags[index] = future.result()
                    finished += 1
                    uploaded += min(length, size - index * length)
                    elapsed = time.monotonic() - started
                    speed = uploaded / elapsed / MIB if elapsed > 0 else 0.0
                    print(f'Uploaded {finished}/{count} parts, {uploaded / MIB:.1f}/{size / MIB:.1f} MiB, {speed:.1f} MiB/s',
                          file=sys.stderr, flush=True)
        finally:
            stopped.set()
    return etags, digest.hexdigest().upper()


def upload(filename, server, ticket):
    def post(route, payload=None):
        headers = {'Authorization': 'Bearer ' + ticket}
        body = None
        if payload is not None:
            headers['Content-Type'] = 'application/json'
            body = json.dumps(payload).encode()
        return request(f'{server}/{route}', 'POST', headers, body, route)

    try:
        with open(filename, 'rb') as source:
            info = os.fstat(source.fileno())
            if not stat.S_ISREG(info.st_mode):
                raise UploadError('Expected a regular file.')
            size = info.st_size
            content_type = mimetypes.guess_type(filename)[0] or 'application/octet-stream'
            plan = post('start', {'size': size, 'contentType': content_type})
            etags, digest = transfer(post, source, size, plan)
            if source.read(1) or os.fstat(source.fileno()).st_mtime_ns != info.st_mtime_ns:
                raise UploadError('File changed during upload.')
        result = post('complete', {'etags': etags, 'sha256': digest})
        if result['Hash'] != digest or result['Size'] != size or not result['S3Path']:
            raise UploadError('Unexpected completion result.')
        return {'S3Path': result['S3Path'], 'Hash': digest, 'Size': size}
    except (Exception, KeyboardInterrupt):
        with suppress(UploadError, ValueError):
            post('abort')
        raise


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('file')
    parser.add_argument('--server', required=True, help='HTTPS uploadUrl returned by prepare_upload')
    args = parser.parse_args()
    signal.signal(signal.SIGTERM, signal.default_int_handler)
    try:
        if sys.stdin.isatty():
            raise UploadError('Pipe the ticket to standard input.')
        ticket = sys.stdin.readline(1024).strip()
        if not ticket or not ticket.isascii() or not ticket.isprintable():
            raise UploadError('Invalid or missing ticket.')
        server = args.server.rstrip('/')
        if urlsplit(server).query or not server.endswith('/api/uploads'):
            raise UploadError('Expected the editor uploadUrl.')
        print(json.dumps(upload(args.file, server, ticket)))
        return 0
    except KeyboardInterrupt:
        print('Upload interrupted.', file=sys.stderr)
        return 130
    except UploadError as error:
        print(error, file=sys.stderr)
    except OSError:
        print('File I/O failed.', file=sys.stderr)
    except (ValueError, TypeError, KeyError, AttributeError, OverflowError):
        print('Invalid URL or upload response.', file=sys.stderr)
    return 1


if __name__ == '__main__':
    sys.exit(main())
