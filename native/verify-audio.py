#!/usr/bin/env python3
"""Check sandbox ICY streaming with a loopback HTTP server and real terminal stdout."""
import argparse
import gzip
import http.server
import os
import pty
import select
import subprocess
import threading
import zlib


def verify(executable):
    env = {**os.environ, 'NO_PROXY': '127.0.0.1', 'no_proxy': '127.0.0.1'}
    framed = b'A\0B\0'
    compressed = gzip.compress(framed)
    responses = {
        '/plain': ((), framed),
        '/identity': (('identity',), framed),
        '/gzip': (('gzip',), compressed),
        '/deflate': (('deflate',), zlib.compress(framed)),
        # Brotli-compressed A\0B\0, generated with Node's zlib.brotliCompressSync.
        '/br': (('br',), bytes.fromhex('8b01804100420003')),
        '/identity-gzip': (('identity, gzip',), compressed),
        '/valid-lines': ((' \tIdEnTiTy\t ', 'GzIp', 'identity'), compressed),
    }
    unsupported = {
        '/stacked': ('gzip, gzip',),
        '/unsupported': ('unsupported',),
        '/malformed-line': ('gzip;foo=bar',),
        '/malformed-lines': ('gzip;foo=bar', 'gzip'),
        '/malformed-combined': ('gzip;foo=bar, gzip',),
        '/empty-member': ('identity,,gzip',),
        '/empty-line': ('', 'gzip'),
    }
    requests = []
    release_response = threading.Event()

    class Handler(http.server.BaseHTTPRequestHandler):
        def do_GET(self):
            requested_codings = self.headers.get('Accept-Encoding', '')
            requests.append((self.path, self.headers.get('Icy-MetaData'), requested_codings))
            self.send_response(200)
            self.send_header('icy-metaint', '1')
            if self.path in unsupported:
                # Keep the body pending. The client must reject the coding from the headers alone.
                for value in unsupported[self.path]:
                    self.send_header('Content-Encoding', value)
                self.send_header('Content-Length', '10')
                self.end_headers()
                release_response.wait(15)
                return
            codings, body = responses[self.path]
            for coding in codings:
                self.send_header('Content-Encoding', coding)
            self.send_header('Content-Length', str(len(body)))
            self.end_headers()
            self.wfile.write(body)

        def log_message(self, *args):
            pass

    with http.server.ThreadingHTTPServer(('127.0.0.1', 0), Handler) as server:
        worker = threading.Thread(target=server.serve_forever, daemon=True)
        worker.start()
        base = f'http://127.0.0.1:{server.server_port}'
        try:
            for path in responses:
                result = subprocess.run([executable, '--audio-stream', base + path], capture_output=True, timeout=10, env=env)
                assert (result.returncode, result.stdout, result.stderr) == (0, b'AB', b''), (path, result)

            for path in unsupported:
                result = subprocess.run([executable, '--audio-stream', base + path], capture_output=True, timeout=10, env=env)
                assert result.returncode == 1 and not result.stdout, (path, result)
                assert b'invalid or unsupported Content-Encoding' in result.stderr, (path, result.stderr)

            prior_requests = len(requests)
            master, slave = pty.openpty()
            try:
                # Disable .NET's terminfo keypad initialization so any bytes on the PTY fail this check.
                result = subprocess.run([executable, '--audio-stream', base + '/gzip'], stdin=slave, stdout=slave,
                                        stderr=subprocess.PIPE, env={**env, 'TERM': 'dumb'}, timeout=10)
                assert result.returncode == 2 and b'Redirect --audio-stream stdout' in result.stderr, result
                assert not select.select([master], [], [], 0)[0], 'Audio output reached a terminal'
                assert len(requests) == prior_requests, 'The sandbox started a request with terminal stdout'
            finally:
                os.close(slave)
                os.close(master)
        finally:
            release_response.set()
            server.shutdown()
            worker.join()

    assert [path for path, _, _ in requests] == [*responses, *unsupported], requests
    for path, metadata, codings in requests:
        assert metadata == '1' and {coding.strip().lower() for coding in codings.split(',')} >= {'gzip', 'deflate', 'br'}, path
    print('Audio sandbox: gzip, deflate and Brotli decode before ICY framing; invalid codings and terminal stdout are rejected')


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('executable')
    verify(parser.parse_args().executable)
