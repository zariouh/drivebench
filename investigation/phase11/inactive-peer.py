"""Pair against an isolated Windows runner using the QR certificate pin."""
import base64
import hashlib
import hmac
import json
from pathlib import Path
import socket
import ssl
import struct
import sys
import threading
import time
from urllib.parse import parse_qs, urlsplit

PERIOD_NS = 1_000_000_000 // 120


def read(stream):
    length = struct.unpack(">H", stream.read(2))[0]
    if not 2 <= length <= 4096:
        raise ValueError("Invalid control length")
    return json.loads(stream.read(length))


def write(stream, message):
    payload = json.dumps(message, separators=(",", ":")).encode()
    stream.write(struct.pack(">H", len(payload)) + payload)
    stream.flush()


class Motion:
    """Exercise real proof/admission with fresh programmatic input on the CI guest."""
    def __init__(self, folder, udp, welcome):
        self.folder = folder
        self.udp = udp
        self.session = welcome["session"]
        self.key = base64.b64decode(welcome["inputKey"])
        self.status_key = base64.b64decode(welcome["statusKey"])
        self.state = (0, False)
        self.proof = (0, 0)
        self.metrics = None
        self.stop = threading.Event()
        self.failure = None

    def drive(self):
        try:
            self._drive()
        except Exception as exc:
            self.failure = exc

    def _drive(self):
        sequence = feedback = first_armed = start = sent_count = 0
        next_due = time.perf_counter_ns()
        while not self.stop.is_set():
            now = time.perf_counter_ns()
            if now < next_due:
                self.stop.wait((next_due - now) / 1e9)
                continue
            next_due += PERIOD_NS
            if next_due <= now:
                next_due = now + PERIOD_NS
            epoch, armed = self.state
            if not epoch:
                continue
            sequence += 1
            produced = now // 1000
            packet = bytearray(96)
            steering = (3000 if sequence % 119 < 59 else -3000) if armed else 0
            struct.pack_into("<4sBBHQQqqI", packet, 0, b"DRC1", 4, 1,
                             2 | 64 | int(armed), self.session, sequence, produced, produced, epoch)
            struct.pack_into("<h", packet, 48, steering)
            packet[80:] = hmac.digest(self.key, packet[:80], "sha256")[:16]
            self.udp.send(packet)
            if armed:
                if not first_armed:
                    first_armed, start = sequence, now
                sent_count += 1
            try:
                response = self.udp.recv(128)
            except BlockingIOError:
                continue
            if len(response) != 80 or response[:6] != b"DRC1\x01\x02":
                continue
            if not hmac.compare_digest(response[64:], hmac.digest(self.status_key, response[:64], "sha256")[:16]):
                continue
            flags, session, status_sequence, echo = struct.unpack_from("<HQQQ", response, 6)
            if session != self.session or status_sequence <= feedback:
                continue
            feedback = status_sequence
            if flags == 10 and echo > 0 and sequence - echo <= 12 and not armed:
                self.proof = (epoch, time.perf_counter_ns())
            applied, = struct.unpack_from("<Q", response, 56)
            if first_armed and applied >= first_armed and not (self.folder / "applied").exists():
                (self.folder / "applied").touch()
        if start:
            self.metrics = {"armed_sends": sent_count, "armed_seconds": (time.perf_counter_ns()-start)/1e9}


folder = Path(sys.argv[1])
invitation = folder / "invite"
query = parse_qs(urlsplit(invitation.read_text()).query)
invitation.unlink()
host, port = query["host"][0], int(query["port"][0])
context = ssl.SSLContext(ssl.PROTOCOL_TLS_CLIENT)
context.check_hostname = False
context.verify_mode = ssl.CERT_NONE  # This fixture authenticates with the existing explicit leaf pin.
context.minimum_version = ssl.TLSVersion.TLSv1_2
with socket.create_connection((host, port), timeout=5) as tcp, context.wrap_socket(tcp, server_hostname=host) as tls:
    fingerprint = hashlib.sha256(tls.getpeercert(binary_form=True)).hexdigest()
    if not hmac.compare_digest(fingerprint, query["pin"][0]):
        raise RuntimeError("Receiver leaf pin differs")
    with tls.makefile("rwb") as stream:
        write(stream, dict(v=1, recovery=4, automaticControls=1, posture=1, gameButton=2,
                           token=query["token"][0], resume=False, name="Phase 11 inactive test peer"))
        welcome = read(stream)
        if welcome.get("type") != "welcome":
            raise RuntimeError("Pairing did not reach welcome")
        with socket.socket(socket.AF_INET, socket.SOCK_DGRAM) as udp:
            udp.connect((host, welcome["inputPort"]))
            udp.setblocking(False)
            motion = Motion(folder, udp, welcome)
            movement = None
            requests = 0
            paired = False
            activation_confirmed = False
            try:
                while not (folder / "stop").exists():
                    if read(stream).get("type") != "tick":
                        raise RuntimeError("Expected clock tick")
                    if (folder / "drive").exists() and movement is None:
                        movement = threading.Thread(target=motion.drive)
                        movement.start()
                    if motion.failure:
                        raise RuntimeError("Movement fixture failed") from motion.failure
                    epoch, armed = motion.state
                    proof_epoch, proof_time = motion.proof
                    now_ns = time.perf_counter_ns()
                    eligible = movement is not None and not armed and epoch == proof_epoch and now_ns - proof_time < 150_000_000
                    if eligible:
                        requests += 1
                    write(stream, dict(phone2=now_ns//1000, phone3=time.perf_counter_ns()//1000, command="arm" if eligible else "none",
                                       request=requests, gyro=False, epoch=epoch))
                    ack = read(stream)
                    if ack.get("type") != "ack" or ack.get("terminal"):
                        raise RuntimeError("The Receiver terminated the profile session")
                    if activation_confirmed and (not ack.get("armed") or ack.get("recovering")):
                        raise RuntimeError("The Receiver interrupted active profiling input")
                    motion.state = (ack["epoch"], ack["armed"])
                    activation_confirmed |= ack["armed"] and (folder / "applied").exists()
                    if not paired:
                        (folder / "paired").touch()
                        paired = True
            finally:
                motion.stop.set()
                if movement is not None:
                    movement.join()
            if motion.metrics is not None:
                (folder / "peer-summary.json").write_text(json.dumps(motion.metrics))
