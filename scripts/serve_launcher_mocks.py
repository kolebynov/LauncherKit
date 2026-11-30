"""Serve a launcher sandbox's files and acknowledge installation reports without storing telemetry."""

import argparse
from functools import partial
from http import HTTPStatus
from http.server import SimpleHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path


class LauncherMockHandler(SimpleHTTPRequestHandler):
    def do_POST(self):
        if self.path != '/v1/installations':
            self.send_error(HTTPStatus.NOT_FOUND)
            return
        # SimpleHTTPRequestHandler uses HTTP/1.0: the discarded report cannot prefix a subsequent request.
        self.send_response(HTTPStatus.NO_CONTENT)
        self.end_headers()


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('port', type=int)
    parser.add_argument('directory', type=Path)
    args = parser.parse_args()
    handler = partial(LauncherMockHandler, directory=args.directory)
    with ThreadingHTTPServer(('127.0.0.1', args.port), handler) as server:
        try:
            server.serve_forever()
        except KeyboardInterrupt:
            pass
