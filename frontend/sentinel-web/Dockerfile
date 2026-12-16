# syntax=docker/dockerfile:1
# Sentinel web image (UI-18). Build from the repo root, because the source imports the shared fixtures:
#   docker build -f frontend/sentinel-web/Dockerfile -t sentinel-web .
# What the context may contain is in Dockerfile.dockerignore. No API address is baked in: the bundle calls its own
# origin and nginx proxies to SENTINEL_API_UPSTREAM, so one image runs on any host.
FROM node:22-alpine AS build
WORKDIR /repo/frontend/sentinel-web
COPY frontend/sentinel-web/package.json frontend/sentinel-web/package-lock.json ./
RUN npm ci --no-audit --no-fund
COPY fixtures/ /repo/fixtures/
COPY frontend/sentinel-web/ ./
# The mock service worker is for development; it has no place next to a real API.
RUN npm run build && rm dist/mockServiceWorker.js

# Runs as the non-root "nginx" user (uid 101) and only writes to /tmp and /etc/nginx/conf.d, so it works read-only
# when both are tmpfs and uid 101 owns conf.d (deploy/compose.sentinel.yml).
FROM nginxinc/nginx-unprivileged:1.31-alpine AS runtime
ENV SENTINEL_API_UPSTREAM=http://sentinel-api:8080 \
    NGINX_ENTRYPOINT_LOCAL_RESOLVERS=1 \
    NGINX_ENVSUBST_FILTER=^(SENTINEL_API_UPSTREAM|NGINX_LOCAL_RESOLVERS)$
COPY frontend/sentinel-web/nginx/default.conf.template /etc/nginx/templates/default.conf.template
COPY frontend/sentinel-web/nginx/security-headers.conf /etc/nginx/security-headers.conf
COPY --from=build /repo/frontend/sentinel-web/dist /usr/share/nginx/html
EXPOSE 8080
