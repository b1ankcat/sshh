#!/usr/bin/env python3
"""Minimal SSH server for testing keyboard-interactive password + TOTP authentication.

It accepts authentication only; no shell or forwarding is implemented.
"""
import argparse
import base64
import hashlib
import hmac
import socket
import struct
import threading
import time

import paramiko


def totp(secret: str, digits: int = 6, period: int = 30) -> str:
    key = base64.b32decode(secret.strip().replace(" ", "").upper() + "=" * ((8 - len(secret.strip()) % 8) % 8))
    counter = int(time.time() // period)
    digest = hmac.new(key, struct.pack(">Q", counter), hashlib.sha1).digest()
    offset = digest[-1] & 0x0F
    code = struct.unpack(">I", digest[offset:offset + 4])[0] & 0x7FFFFFFF
    return str(code % (10 ** digits)).zfill(digits)


class Server(paramiko.ServerInterface):
    def __init__(self, password: str, secret: str):
        self.password = password
        self.secret = secret
        self.event = threading.Event()

    def get_allowed_auths(self, username):
        return "keyboard-interactive"

    def check_auth_password(self, username, password):
        print(f"password auth attempt for {username}", flush=True)
        return paramiko.AUTH_FAILED

    def check_auth_publickey(self, username, key):
        print(f"publickey auth attempt for {username}", flush=True)
        return paramiko.AUTH_FAILED

    def check_auth_interactive(self, username, submethods):
        print(f"interactive auth start for {username} submethods={submethods}", flush=True)
        return paramiko.InteractiveQuery("", "", "Password: ", "Verification code: ")

    def check_auth_interactive_response(self, responses):
        print(f"interactive responses: {len(responses)}", flush=True)
        ok = (
            len(responses) == 2
            and responses[0] == self.password
            and responses[1] == totp(self.secret)
        )
        print(f"interactive auth {'OK' if ok else 'FAILED'}", flush=True)
        return paramiko.AUTH_SUCCESSFUL if ok else paramiko.AUTH_FAILED

    def check_channel_request(self, kind, chanid):
        print(f"channel request {kind} {chanid}", flush=True)
        return paramiko.OPEN_SUCCEEDED


def handle(client: socket.socket, password: str, secret: str):
    transport = paramiko.Transport(client)
    transport.add_server_key(paramiko.RSAKey.generate(2048))
    server = Server(password, secret)
    try:
        transport.start_server(server=server)
        print("transport started", flush=True)
        while transport.is_active():
            time.sleep(0.5)
    except Exception as exc:  # noqa: BLE001
        print(f"transport error: {exc}", flush=True)
    finally:
        transport.close()


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--port", type=int, default=2223)
    parser.add_argument("--password", default="TotpPass123!")
    parser.add_argument("--secret", default="JBSWY3DPEHPK3PXP")
    args = parser.parse_args()

    sock = socket.socket(socket.AF_INET, socket.SOCK_STREAM)
    sock.setsockopt(socket.SOL_SOCKET, socket.SO_REUSEADDR, 1)
    sock.bind(("0.0.0.0", args.port))
    sock.listen(16)
    print(f"TOTP test server listening on 0.0.0.0:{args.port}", flush=True)
    while True:
        client, addr = sock.accept()
        print(f"connection from {addr}", flush=True)
        threading.Thread(target=handle, args=(client, args.password, args.secret), daemon=True).start()


if __name__ == "__main__":
    main()
