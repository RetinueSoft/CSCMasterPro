# The CSCMasterPro web app for the server (docs/deploy-vps.md). Build context is the repository root.
#
# The Flutter app is built for the web and served by nginx, which also forwards /api/ and the
# Shop Agent's /hubs/ to the API container - so the browser and the agent use one address.

# --- Flutter SDK, pinned to the version the app is developed with ------------------------------
FROM debian:12-slim AS build
ARG FLUTTER_VERSION=3.47.5
RUN apt-get update \
    && apt-get install -y --no-install-recommends git curl unzip xz-utils ca-certificates \
    && rm -rf /var/lib/apt/lists/*
RUN git clone --depth 1 --branch ${FLUTTER_VERSION} https://github.com/flutter/flutter.git /flutter
ENV PATH="/flutter/bin:${PATH}"
ENV FLUTTER_ALLOW_ROOT=true
RUN git config --global --add safe.directory /flutter \
    && flutter config --no-analytics --enable-web \
    && flutter precache --web

# --- the app ------------------------------------------------------------------------------------
WORKDIR /app
COPY frontend/cscpro_app/pubspec.yaml frontend/cscpro_app/pubspec.lock ./
RUN flutter pub get
COPY frontend/cscpro_app/ ./
# "origin": the API is on the same address the app is opened from (nginx forwards /api/).
RUN flutter build web --release --dart-define=API_URL=origin

# --- what is served -----------------------------------------------------------------------------
FROM nginx:1.27-alpine AS runtime
COPY frontend/nginx.conf /etc/nginx/conf.d/default.conf
COPY --from=build /app/build/web /usr/share/nginx/html
EXPOSE 8080
CMD ["nginx", "-g", "daemon off;"]
