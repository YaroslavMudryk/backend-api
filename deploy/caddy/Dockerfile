# Caddy з модулем обмеження частоти запитів (у стандартній збірці його немає).
# Збирається на сервері під час першого deploy.sh (близько хвилини), далі береться з кешу Docker.
FROM caddy:2.11-builder AS build
RUN xcaddy build --with github.com/mholt/caddy-ratelimit

FROM caddy:2.11-alpine
COPY --from=build /usr/bin/caddy /usr/bin/caddy
