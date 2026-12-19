FROM debian:bookworm-slim

ARG RATHOLE_VERSION=0.5.0

RUN apt-get update \
    && apt-get install -y --no-install-recommends curl unzip ca-certificates \
    && curl -fsSL -o /tmp/rathole.zip \
       "https://github.com/rathole-org/rathole/releases/download/v${RATHOLE_VERSION}/rathole-x86_64-unknown-linux-gnu.zip" \
    && unzip /tmp/rathole.zip -d /usr/local/bin \
    && chmod +x /usr/local/bin/rathole \
    && apt-get purge -y curl unzip \
    && apt-get autoremove -y \
    && rm -rf /var/lib/apt/lists/* /tmp/rathole.zip

COPY server.toml /etc/rathole/server.toml

# 2333: rathole control channel, 4444: relayed RemoteAdmin listener
EXPOSE 2333 4444

ENTRYPOINT ["/usr/local/bin/rathole", "/etc/rathole/server.toml"]
