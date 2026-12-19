# Docker (Linux edition)

Runs the Argus server headless in a container - the same image serves the web
dashboard and the agents on the unified port.

## Quick start

From `linux/packaging/docker/`:

```bash
docker compose up -d --build
```

Then open <http://localhost:8080/> (dashboard) and point agents at
`<host>:4444`. Configuration, certificates and the audit log persist in the
`argus-data` volume (`/data` inside the container).

The first start creates `server.json` with defaults; to set a dashboard
password or PSK, either use the dashboard settings page, or stop the
container and edit the file:

```bash
docker compose run --rm argus-server sh   # or: docker volume inspect to find it
```

## With a public relay

On a VPS, the relay profile adds rathole in front of the server:

```bash
docker compose --profile relay up -d --build
```

Agents then connect to `<vps>:14444`, and the relay forwards to
`argus-server:4444` inside the compose network. Edit the relay token in
`windows/relay/server.toml` first (same token for the rathole client).

## Notes

- The image targets `linux/amd64` by default; on a Raspberry Pi use
  `docker buildx build --platform linux/arm64` (or `linux/arm/v7`).
- The server listens on all interfaces inside the container; publish only the
  ports you need.
