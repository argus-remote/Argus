# Relay (optional)

Exposes the RemoteAdmin listener on a public server (VPS) without touching the
router, using [rathole](https://github.com/rathole-org/rathole).

```
target agent --> VPS :4444 --rathole--> your PC :4444 (RemoteAdmin server)
```

The agent traffic stays encrypted end to end (TLS with pinned certificate):
the relay only forwards TCP bytes.

## Docker

1. Edit `server.toml`: set a long random `token`.
2. On the VPS:

```bash
docker compose up -d --build
```

3. On the machine running RemoteAdmin, create a `client.toml`:

```toml
[client]
remote_addr = "VPS-IP:2333"

[client.services.remoteadmin]
token = "the-same-token"
local_addr = "127.0.0.1:4444"
```

4. Start the client: `rathole client.toml`.
5. Open TCP 2333 and 4444 on the VPS firewall and in its security group.
6. In `client.json` on the targets, add `VPS-IP:4444` to the hosts list.

Without Docker: install rathole from its GitHub releases and run
`rathole server.toml` on the VPS (a systemd unit is a good idea).
