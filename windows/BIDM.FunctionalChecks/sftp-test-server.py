#!/usr/bin/env python3
"""Ephemeral loopback-only SFTP server for the Windows functional suite."""

import argparse
import asyncio
import json
from pathlib import Path

import asyncssh


class TestSSHServer(asyncssh.SSHServer):
    def begin_auth(self, username: str) -> bool:
        del username
        return False


async def main() -> None:
    parser = argparse.ArgumentParser()
    parser.add_argument("--root", required=True, type=Path)
    parser.add_argument("--ready-file", required=True, type=Path)
    args = parser.parse_args()
    args.root.mkdir(parents=True, exist_ok=True)
    args.ready_file.parent.mkdir(parents=True, exist_ok=True)

    host_key = asyncssh.generate_private_key("ssh-ed25519")
    server = await asyncssh.create_server(
        TestSSHServer,
        "127.0.0.1",
        0,
        server_host_keys=[host_key],
        sftp_factory=lambda channel: asyncssh.SFTPServer(channel, chroot=str(args.root)),
    )
    args.ready_file.write_text(json.dumps({"port": server.get_port()}), encoding="utf-8")
    try:
        await server.wait_closed()
    finally:
        server.close()


if __name__ == "__main__":
    asyncio.run(main())
