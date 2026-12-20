#!/usr/bin/env python3
"""Ephemeral loopback-only SFTP server for the Windows functional suite."""

import argparse
import asyncio
import json
from pathlib import Path

import asyncssh


class TestSSHServer(asyncssh.SSHServer):
    def __init__(self, event_file: Path) -> None:
        self._event_file = event_file

    def _log(self, message: str) -> None:
        with self._event_file.open("a", encoding="utf-8") as log:
            log.write(message + "\n")

    def connection_made(self, conn: asyncssh.SSHServerConnection) -> None:
        del conn
        self._log("SSH connection established")

    def begin_auth(self, username: str) -> bool:
        self._log(f"Authentication requested for {username}; anonymous test access enabled")
        return False

    def connection_lost(self, exc: Exception | None) -> None:
        self._log(f"SSH connection closed ({type(exc).__name__ if exc else 'clean'})")


class TestSFTPServer(asyncssh.SFTPServer):
    def __init__(self, channel: asyncssh.SSHServerChannel, chroot: str, event_file: Path) -> None:
        super().__init__(channel, chroot=chroot)
        self._event_file = event_file

    def open(self, path: bytes, pflags: int, attrs: asyncssh.SFTPAttrs) -> object:
        with self._event_file.open("a", encoding="utf-8") as log:
            log.write(f"SFTP open {path!r}\n")
        return super().open(path, pflags, attrs)


async def main() -> None:
    parser = argparse.ArgumentParser()
    parser.add_argument("--root", required=True, type=Path)
    parser.add_argument("--ready-file", required=True, type=Path)
    parser.add_argument("--event-file", required=True, type=Path)
    args = parser.parse_args()
    args.root.mkdir(parents=True, exist_ok=True)
    args.ready_file.parent.mkdir(parents=True, exist_ok=True)
    args.event_file.parent.mkdir(parents=True, exist_ok=True)
    args.event_file.write_text("", encoding="utf-8")

    host_key = asyncssh.generate_private_key("ssh-rsa", key_size=2048)
    server = await asyncssh.create_server(
        lambda: TestSSHServer(args.event_file),
        "127.0.0.1",
        0,
        server_host_keys=[host_key],
        server_host_key_algs=["rsa-sha2-256", "rsa-sha2-512", "ssh-rsa"],
        kex_algs=["diffie-hellman-group14-sha1", "diffie-hellman-group14-sha256"],
        encryption_algs=["aes128-ctr", "aes256-ctr"],
        mac_algs=["hmac-sha1", "hmac-sha2-256"],
        sftp_factory=lambda channel: TestSFTPServer(channel, str(args.root), args.event_file),
    )
    args.ready_file.write_text(json.dumps({"port": server.get_port()}), encoding="utf-8")
    try:
        await server.wait_closed()
    finally:
        server.close()


if __name__ == "__main__":
    asyncio.run(main())
