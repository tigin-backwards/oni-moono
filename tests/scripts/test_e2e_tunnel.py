"""The sandbox lane's e2e tunnel (scripts/e2e.py's Tunnel, the host's TestTunnel): the launcher's
output before its sync line goes to the log, then frames; OniMcp's HTTP and E2eDriver's lines go
through channels; a channel to a service the game doesn't take, and the game's end, close it."""

import json, os, struct, tempfile, threading, time, unittest

import helpers

e2e = helpers.script('e2e.py')


class FakeLauncher:
    """The launcher and the game behind it, over two pipes: what e2e.py's Popen would hand over."""

    def __init__(self, noise=b'launch step: hello\n'):
        to_runner_r, to_runner_w = os.pipe()
        to_game_r, to_game_w = os.pipe()
        self.stdout = os.fdopen(to_runner_r, 'rb', buffering=0)
        self.stdin = os.fdopen(to_game_w, 'wb', buffering=0)
        self.out = os.fdopen(to_runner_w, 'wb', buffering=0)
        self.inp = os.fdopen(to_game_r, 'rb', buffering=0)
        self.out.write(noise + b'MOONO-TEST-TUNNEL 1\n')
        self.services = {}
        threading.Thread(target=self.serve, daemon=True).start()

    def frame(self, kind, channel, payload=b''):
        self.out.write(struct.pack('<2sBIi', b'MT', kind, channel, len(payload)) + payload)

    def read(self, n):
        data = b''
        while len(data) < n:
            chunk = self.inp.read(n - len(data))
            if not chunk:
                return None
            data += chunk
        return data

    def serve(self):
        buffers, kinds = {}, {}
        while True:
            head = self.read(11)
            if head is None:
                return
            _, kind, channel, length = struct.unpack('<2sBIi', head)
            payload = self.read(length) if length else b''
            if kind == e2e.Tunnel.OPEN:
                service = payload.decode()
                if service not in self.services:
                    self.frame(e2e.Tunnel.CLOSE, channel)
                    continue
                buffers[channel], kinds[channel] = b'', service
            elif kind == e2e.Tunnel.DATA:
                buffers[channel] += payload
                self.services[kinds[channel]](self, channel, buffers)
            elif kind == e2e.Tunnel.CLOSE:
                buffers.pop(channel, None)


def onimcp(launcher, channel, buffers):
    data = buffers[channel]
    head, sep, body = data.partition(b'\r\n\r\n')
    if not sep:
        return
    length = int([l for l in head.decode().split('\r\n') if l.lower().startswith('content-length:')][0].split(':')[1])
    if len(body) < length:
        return
    request = json.loads(body)
    auth = [l for l in head.decode().split('\r\n') if l.lower().startswith('authorization:')]
    answer = json.dumps({'jsonrpc': '2.0', 'id': request.get('id'), 'result': {'protocolVersion': '2025-11-25', 'auth': auth[0] if auth else None}}).encode()
    launcher.frame(
        e2e.Tunnel.DATA,
        channel,
        b'HTTP/1.1 200 OK\r\nMcp-Session-Id: s1\r\nContent-Type: application/json\r\nContent-Length: %d\r\n\r\n' % len(answer) + answer,
    )
    launcher.frame(e2e.Tunnel.CLOSE, channel)


def driver(launcher, channel, buffers):
    while b'\n' in buffers[channel]:
        line, _, buffers[channel] = buffers[channel].partition(b'\n')
        request = json.loads(line)
        launcher.frame(e2e.Tunnel.DATA, channel, (json.dumps({'id': request['id'], 'ok': True, 'frame': 7, 'result': {'version': '1'}}) + '\n').encode())


class Process:
    def __init__(self, launcher):
        self.stdin, self.stdout = launcher.stdin, launcher.stdout


class TunnelTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.log = os.path.join(self.temp.name, 'stdout.txt')
        self.launcher = FakeLauncher()
        self.tunnel = e2e.Tunnel(Process(self.launcher), self.log)

    def tearDown(self):
        self.launcher.out.close()
        self.temp.cleanup()

    def test_the_launchers_lines_go_to_the_log(self):
        self.launcher.frame(e2e.Tunnel.HELLO, 0, b'game')
        self.launcher.frame(e2e.Tunnel.LISTEN, 0, b'onimcp')
        self.assertTrue(self.tunnel.wait_listening('onimcp', lambda: True, time.time() + 5))
        with open(self.log) as f:
            self.assertEqual(f.read(), 'launch step: hello\n')

    def test_onimcp_through_the_tunnel(self):
        self.launcher.services['onimcp'] = onimcp
        mcp = e2e.Mcp(8830, 'tok')
        mcp.tunnel = self.tunnel
        mcp.connect()
        self.assertEqual(mcp.session, 's1')
        reply = mcp.post({'jsonrpc': '2.0', 'id': 5, 'method': 'ping'})
        self.assertEqual(reply['result']['auth'], 'Authorization: Bearer tok')

    def test_driver_through_the_tunnel(self):
        self.launcher.services['driver'] = driver
        self.launcher.frame(e2e.Tunnel.LISTEN, 0, b'driver')
        d = e2e.Driver(8831, token='never-sent', tunnel=self.tunnel).connect(5)
        self.assertEqual(d.ping(), {'version': '1'})
        self.assertEqual(d.frame, 7)
        d.close()

    def test_a_service_not_taken_closes_the_channel(self):
        sock = self.tunnel.open('nothing')
        sock.settimeout(5)
        self.assertEqual(sock.recv(10), b'')

    def test_the_games_end_closes_every_channel(self):
        self.launcher.services['driver'] = lambda *a: None
        self.launcher.frame(e2e.Tunnel.LISTEN, 0, b'driver')
        self.assertTrue(self.tunnel.wait_listening('driver', lambda: True, time.time() + 5))
        sock = self.tunnel.open('driver')
        sock.settimeout(5)
        self.launcher.frame(e2e.Tunnel.GONE, 0)
        self.assertEqual(sock.recv(10), b'')
        self.assertNotIn('driver', self.tunnel.listening)

    def test_a_broken_frame_ends_the_tunnel(self):
        self.launcher.out.write(b'garbage!!!!!')
        self.assertFalse(self.tunnel.wait_listening('onimcp', lambda: True, time.time() + 5))
        self.assertIn('not a tunnel frame', self.tunnel.ended)


if __name__ == '__main__':
    unittest.main()
