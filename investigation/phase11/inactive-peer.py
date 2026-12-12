"""Pair against an isolated Windows runner using the QR certificate pin."""
import hashlib
import hmac
import json
from pathlib import Path
import socket
import ssl
import struct
import sys
import time
from urllib.parse import parse_qs, urlsplit


def read(stream):
    length = struct.unpack(">H", stream.read(2))[0]
    if not 2 <= length <= 4096:
        raise ValueError("Invalid control length")
    return json.loads(stream.read(length))


def write(stream, message):
    payload = json.dumps(message, separators=(",", ":")).encode()
    stream.write(struct.pack(">H", len(payload)) + payload)
    stream.flush()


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
        while not (folder / "stop").exists():
            if read(stream).get("type") != "tick":
                raise RuntimeError("Expected clock tick")
            now = time.perf_counter_ns() // 1000
            write(stream, dict(phone2=now, phone3=now, command="none", request=0, gyro=False))
            ack = read(stream)
            if ack.get("type") != "ack" or ack.get("armed") or ack.get("terminal"):
                raise RuntimeError("Inactive peer left its expected state")
            (folder / "paired").touch()
