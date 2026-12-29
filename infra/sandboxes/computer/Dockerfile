# The bot browser: chromium by default, or BROWSER=chrome (Google Chrome, amd64
# only) or BROWSER=brave (installed below).
ARG BROWSER=chromium
FROM debian:trixie-slim@sha256:8aa5a7bf5a1955bddbe7d74fcdd0b91ab30e74362a8b73af672b0481b35b44a0 AS capture-builder
COPY apt-security.sh /tmp/apt-security.sh
RUN /tmp/apt-security.sh && rm -f /tmp/apt-security.sh
RUN apt-get update && apt-get upgrade -y --no-install-recommends && apt-get install -y --no-install-recommends \
    build-essential \
    libx11-dev \
    libxdamage-dev \
    libxext-dev \
    libxfixes-dev \
    libxtst-dev \
    libpng-dev \
  && rm -rf /var/lib/apt/lists/*
WORKDIR /build
COPY xcapture.c .
RUN cc -O3 -fPIC -shared -Wall -Wextra -Werror -o libautobots-xcapture.so xcapture.c \
    -lX11 -lXext -lXdamage -lXfixes -lXtst -lpng

# Google's Linux package signing key, checked by fingerprint, for BROWSER=chrome.
# Only that key goes into the keyring apt trusts for the Google Chrome
# repository. Other builds never contact Google; the empty file they get is
# removed below.
FROM debian:trixie-slim@sha256:8aa5a7bf5a1955bddbe7d74fcdd0b91ab30e74362a8b73af672b0481b35b44a0 AS chrome-keyring
ARG BROWSER
COPY apt-security.sh /tmp/apt-security.sh
RUN set -eux; \
  fingerprint=EB4C1BFD4F042F6DDDCCEC917721F63BD38B4796; \
  : > /google-chrome.gpg; \
  [ "$BROWSER" = chrome ] || exit 0; \
  if [ "$(dpkg --print-architecture)" != amd64 ]; then \
    echo "Google publishes Chrome for amd64 only; build this platform with BROWSER=chromium" >&2; \
    exit 1; \
  fi; \
  /tmp/apt-security.sh; \
  apt-get update && apt-get upgrade -y --no-install-recommends; \
  apt-get install -y --no-install-recommends ca-certificates curl gnupg; \
  export GNUPGHOME="$(mktemp -d)"; \
  curl -fsSL https://dl.google.com/linux/linux_signing_key.pub -o /tmp/google.pub; \
  gpg --batch --import /tmp/google.pub; \
  gpg --batch --export "$fingerprint" > /google-chrome.gpg; \
  gpg --batch --show-keys --with-colons /google-chrome.gpg | grep -qx "fpr:::::::::$fingerprint:"

FROM debian:trixie-slim@sha256:8aa5a7bf5a1955bddbe7d74fcdd0b91ab30e74362a8b73af672b0481b35b44a0
COPY apt-security.sh /tmp/apt-security.sh
RUN /tmp/apt-security.sh
# Dev tools let bots clone repos and fetch artifacts. Containers run uid 1000,
# which has password-free sudo so a bot can install what else it needs.
# Compilers stay in the builder stage; heavier toolchains are a separate call.
# The Docker daemon starts only in a privileged container; otherwise the CLI
# can still reach a daemon through DOCKER_HOST.
# mesa-vulkan-drivers lets the browser render on a GPU render node when the
# deployment passes one in (SANDBOX_COMPUTER_GPU); vulkaninfo tells whether that
# GPU works. Without a node nothing loads them.
# Debian names fd-find's binary fdfind, so the image links it as fd.
ARG BROWSER
RUN apt-get update && apt-get upgrade -y --no-install-recommends && apt-get install -y --no-install-recommends \
    xvfb \
    x11vnc \
    fluxbox \
    xterm \
    xdotool \
    wmctrl \
    x11-utils \
    x11-xserver-utils \
    imagemagick \
    novnc \
    websockify \
    python3 \
    libnss-wrapper \
    ca-certificates \
    procps \
    bash \
    $([ "$BROWSER" = chromium ] && echo chromium) \
    mesa-vulkan-drivers \
    vulkan-tools \
    fonts-liberation \
    fonts-dejavu-core \
    fonts-noto-cjk \
    fonts-noto-color-emoji \
    fonts-thai-tlwg \
    locales \
    dbus-x11 \
    xdg-desktop-portal \
    xdg-desktop-portal-gtk \
    xdg-utils \
    curl \
    git \
    jq \
    openssh-client \
    unzip \
    xclip \
    xsel \
    poppler-utils \
    pandoc \
    python3-openpyxl \
    ripgrep \
    fd-find \
    libicu76 \
    file \
    sqlite3 \
    nftables \
    sudo \
    docker.io \
    docker-cli \
    docker-buildx \
    docker-compose \
  && rm -rf /var/lib/apt/lists/* \
  && pdftotext -v \
  && pdfinfo -v \
  && pandoc --version \
  && python3 -c 'import openpyxl; print(openpyxl.__version__)' \
  && rg --version \
  && ln -s /usr/bin/fdfind /usr/local/bin/fd \
  && fd --version \
  && file --version \
  && sqlite3 --version \
  && groupadd --gid 1000 autobots \
  && useradd --uid 1000 --gid autobots --create-home --shell /bin/bash autobots \
  && echo '#1000 ALL=(ALL:ALL) NOPASSWD: ALL' > /etc/sudoers.d/autobots \
  && chmod 440 /etc/sudoers.d/autobots \
  && visudo -c \
  && docker --version \
  && docker buildx version \
  && docker compose version \
  && mkdir -p /etc/autobots/fluxbox /etc/chromium/policies/managed /etc/brave/policies/managed /etc/opt/chrome/policies/managed \
  && printf '%s\n' '#!/bin/sh' 'exec xsetroot -solid "#111113" "$@"' > /usr/bin/fbsetbg \
  && chmod +x /usr/bin/fbsetbg \
  && ln -sfn /bin/true /usr/bin/xmessage
# Google Chrome or Brave replaces Chromium only when built with BROWSER=chrome
# or BROWSER=brave. For the default Chromium build, remove Debian's conflicting
# or duplicate /etc/chromium.d defaults (--enable-gpu-rasterization, --disable-pings,
# duplicate --no-default-browser-check / --disable-dev-shm-usage, and empty
# --load-extension=) while keeping --enable-remote-extensions so /usr/bin/chromium
# does not inject --disable-background-networking and --disable-extensions-except=.
# repo_add_once=false keeps Chrome's package from adding a second repository entry
# without the pinned key.
COPY --from=chrome-keyring /google-chrome.gpg /usr/share/keyrings/google-chrome.gpg
RUN set -eux; \
    [ "$BROWSER" = chrome ] || rm /usr/share/keyrings/google-chrome.gpg; \
    case "$BROWSER" in \
      chromium) \
        rm -f /etc/chromium.d/default-flags /etc/chromium.d/dev-shm; \
        printf '%s\n' \
          'export CHROMIUM_FLAGS="$CHROMIUM_FLAGS --enable-remote-extensions"' \
          > /etc/chromium.d/extensions ;; \
      chrome) \
        echo "deb [signed-by=/usr/share/keyrings/google-chrome.gpg arch=amd64] https://dl.google.com/linux/chrome/deb/ stable main" \
          > /etc/apt/sources.list.d/google-chrome.list; \
        echo 'repo_add_once="false"' > /etc/default/google-chrome; \
        apt-get update && apt-get upgrade -y --no-install-recommends; \
        apt-get install -y --no-install-recommends google-chrome-stable; \
        rm -rf /var/lib/apt/lists/*; \
        google-chrome-stable --version ;; \
      brave) \
        keyring=/usr/share/keyrings/brave-browser-archive-keyring.gpg; \
        curl -fsSLo "$keyring" https://brave-browser-apt-release.s3.brave.com/brave-browser-archive-keyring.gpg; \
        echo "deb [signed-by=$keyring arch=$(dpkg --print-architecture)] https://brave-browser-apt-release.s3.brave.com/ stable main" \
          > /etc/apt/sources.list.d/brave-browser-release.list; \
        apt-get update && apt-get upgrade -y --no-install-recommends; \
        apt-get install -y --no-install-recommends brave-browser; \
        rm -rf /var/lib/apt/lists/*; \
        mkdir -p /etc/brave/policies/managed; \
        printf '%s\n' '{' \
          '  "BraveRewardsDisabled": true,' \
          '  "BraveWalletDisabled": true,' \
          '  "BraveAIChatEnabled": false,' \
          '  "BraveVPNDisabled": true,' \
          '  "BraveNewsDisabled": true,' \
          '  "BraveTalkDisabled": true' \
          '}' > /etc/brave/policies/managed/autobots.json ;; \
      *) echo "unsupported BROWSER: $BROWSER (use chromium, chrome or brave)" >&2; exit 1 ;; \
    esac
RUN ln -s "$(dpkg -L libnss-wrapper | grep '/libnss_wrapper.so$')" /usr/local/lib/libnss_wrapper.so
ARG TARGETARCH
ARG UV_VERSION=0.12.19
RUN set -eux; \
  case "$TARGETARCH" in \
    amd64) uv_arch=x86_64; uv_sha256=23bf5552d220e0842b65c862097b2ebaeba0064b74eda5e565e77fd25969d8c8 ;; \
    arm64) uv_arch=aarch64; uv_sha256=0804e9b164c64b6914182d5920c08551958a095986f10a3731056df701126436 ;; \
    *) echo "unsupported TARGETARCH: $TARGETARCH" >&2; exit 1 ;; \
  esac; \
  archive="$(mktemp)"; \
  curl -fsSL "https://releases.astral.sh/github/uv/releases/download/${UV_VERSION}/uv-${uv_arch}-unknown-linux-gnu.tar.gz" -o "$archive"; \
  echo "$uv_sha256  $archive" | sha256sum -c -; \
  tar -xzf "$archive" -C /usr/local/bin --strip-components=1 "uv-${uv_arch}-unknown-linux-gnu/uv" "uv-${uv_arch}-unknown-linux-gnu/uvx"; \
  rm -f "$archive"; \
  uv --version; \
  uvx --version
# Bookworm has no gh package; pin the upstream binary and verify sha256, same as uv.
ARG GH_VERSION=2.104.0
RUN set -eux; \
  case "$TARGETARCH" in \
    amd64) gh_arch=amd64; gh_sha256=98cb101ad87dbbd3f6b2f2bfcbd43197ccd07643140121d8a9cfaa91eadbc24e ;; \
    arm64) gh_arch=arm64; gh_sha256=cb34cefc6f4e77b90731374a2b737516bb8f3033c6ca46aa949e5344f68069e3 ;; \
    *) echo "unsupported TARGETARCH: $TARGETARCH" >&2; exit 1 ;; \
  esac; \
  archive="$(mktemp)"; \
  curl -fsSL "https://github.com/cli/cli/releases/download/v${GH_VERSION}/gh_${GH_VERSION}_linux_${gh_arch}.tar.gz" -o "$archive"; \
  echo "$gh_sha256  $archive" | sha256sum -c -; \
  tar -xzf "$archive" -C /usr/local/bin --strip-components=2 "gh_${GH_VERSION}_linux_${gh_arch}/bin/gh"; \
  rm -f "$archive"; \
  gh --version
# Many MCP servers start with npx, which needs Node.js. The version is the LTS
# release, pinned and checked by sha256, same as uv.
ARG NODE_VERSION=26.15.1
RUN set -eux; \
  case "$TARGETARCH" in \
    amd64) node_arch=x64; node_sha256=1866b4e5a0116e006cdffd40c32980429760613406df18fa5e8900efd0a662cd ;; \
    arm64) node_arch=arm64; node_sha256=445cbe20f8dd106dabd470c81bcb0f7758684dac81dc2b68dffcb8af6de927b5 ;; \
    *) echo "unsupported TARGETARCH: $TARGETARCH" >&2; exit 1 ;; \
  esac; \
  archive="$(mktemp)"; \
  curl -fsSL --retry 5 "https://nodejs.org/dist/v${NODE_VERSION}/node-v${NODE_VERSION}-linux-${node_arch}.tar.gz" -o "$archive"; \
  echo "$node_sha256  $archive" | sha256sum -c -; \
  tar -xzf "$archive" -C /usr/local --strip-components=1 --no-same-owner "node-v${NODE_VERSION}-linux-${node_arch}/bin" "node-v${NODE_VERSION}-linux-${node_arch}/lib"; \
  rm -f "$archive"; \
  node --version; \
  npm --version; \
  npx --version
# The .NET 10 SDK, from Microsoft's archive, pinned and checked by sha512.
# /usr/share/dotnet is the default location, so DOTNET_ROOT is not necessary.
ARG DOTNET_VERSION=10.0.405
RUN set -eux; \
  case "$TARGETARCH" in \
    amd64) dotnet_arch=x64; dotnet_sha512=04194d97c08e371b9a91fa0617ad23dc6b228d3f7c776201c01af1433d569f95f3f30c88c6617c3bbc70f54eb8b4c4333a8b02bdb3ec80fb684dce54e2a37da5 ;; \
    arm64) dotnet_arch=arm64; dotnet_sha512=edd11c67120c01ca567547f5eaf018fbff6dad7f3bf09b2528b81f4e52c99aec931be3a486552578b988937ef3fabf7a097e9d9fdc91473c79503ae3cee8d7bb ;; \
    *) echo "unsupported TARGETARCH: $TARGETARCH" >&2; exit 1 ;; \
  esac; \
  archive="$(mktemp)"; \
  curl -fsSL --retry 5 "https://builds.dotnet.microsoft.com/dotnet/Sdk/${DOTNET_VERSION}/dotnet-sdk-${DOTNET_VERSION}-linux-${dotnet_arch}.tar.gz" -o "$archive"; \
  echo "$dotnet_sha512  $archive" | sha512sum -c -; \
  mkdir -p /usr/share/dotnet; \
  tar -xzf "$archive" -C /usr/share/dotnet --no-same-owner; \
  ln -s /usr/share/dotnet/dotnet /usr/local/bin/dotnet; \
  rm -f "$archive"; \
  DOTNET_CLI_TELEMETRY_OPTOUT=1 HOME="$(mktemp -d)" dotnet --list-sdks
ENV DOTNET_CLI_TELEMETRY_OPTOUT=1 \
    DOTNET_NOLOGO=1
# Claude Code, the Copilot CLI and OpenCode ship as single native binaries, pinned and checked by sha256.
# The image is read-only to uid 1000, so the self-update of Claude Code and OpenCode is off; bump the version instead.
ARG CLAUDE_CODE_VERSION=2.1.345
RUN set -eux; \
  case "$TARGETARCH" in \
    amd64) claude_arch=x64; claude_sha256=ae700e8ead0ca546017716bb07d708b13647de63e0cb9218eed14f3ec59139d6 ;; \
    arm64) claude_arch=arm64; claude_sha256=15c947b38f057fae24a172a02f236e5d08dab8377f2c7b152c41905f59975ac1 ;; \
    *) echo "unsupported TARGETARCH: $TARGETARCH" >&2; exit 1 ;; \
  esac; \
  binary="$(mktemp)"; \
  curl -fsSL --retry 5 "https://storage.googleapis.com/claude-code-dist-86c565f3-f756-42ad-8dfa-d59b1c096819/claude-code-releases/${CLAUDE_CODE_VERSION}/linux-${claude_arch}/claude" -o "$binary"; \
  echo "$claude_sha256  $binary" | sha256sum -c -; \
  install -m 755 "$binary" /usr/local/bin/claude; \
  rm -f "$binary"; \
  DISABLE_AUTOUPDATER=1 claude --version
ENV DISABLE_AUTOUPDATER=1
ARG COPILOT_VERSION=1.0.128
RUN set -eux; \
  case "$TARGETARCH" in \
    amd64) copilot_arch=x64; copilot_sha256=9447e637f62009e9147de6708f147a90104d61bbc1fc8a1ace9de5bea32922db ;; \
    arm64) copilot_arch=arm64; copilot_sha256=0577f2192cd971085c6dbedd503c8b31430168c939baaf55437489dcf3680789 ;; \
    *) echo "unsupported TARGETARCH: $TARGETARCH" >&2; exit 1 ;; \
  esac; \
  archive="$(mktemp)"; \
  curl -fsSL --retry 5 "https://github.com/github/copilot-cli/releases/download/v${COPILOT_VERSION}/copilot-linux-${copilot_arch}.tar.gz" -o "$archive"; \
  echo "$copilot_sha256  $archive" | sha256sum -c -; \
  tar -xzf "$archive" -C /usr/local/bin copilot; \
  rm -f "$archive"; \
  copilot --version
ARG OPENCODE_VERSION=2.6.6
RUN set -eux; \
  case "$TARGETARCH" in \
    amd64) opencode_arch=x64; opencode_sha256=66c939505a2f03124afbe472501be419ab12c41458563ae09932c8bc6aa5072e ;; \
    arm64) opencode_arch=arm64; opencode_sha256=503b9673ef2d38ff0ac9253388b9eb51a239d7d11af2fc8388d9872e0a67bba2 ;; \
    *) echo "unsupported TARGETARCH: $TARGETARCH" >&2; exit 1 ;; \
  esac; \
  archive="$(mktemp)"; \
  curl -fsSL --retry 5 "https://github.com/anomalyco/opencode/releases/download/v${OPENCODE_VERSION}/opencode-linux-${opencode_arch}.tar.gz" -o "$archive"; \
  echo "$opencode_sha256  $archive" | sha256sum -c -; \
  tar -xzf "$archive" -C /usr/local/bin --no-same-owner opencode; \
  rm -f "$archive"; \
  OPENCODE_DISABLE_AUTOUPDATE=1 HOME="$(mktemp -d)" opencode --version
ENV OPENCODE_DISABLE_AUTOUPDATE=1
# The page browser drives the visible Chromium through agent-browser, pinned and checked by sha256.
COPY --chmod=755 install-agent-browser.sh /tmp/install-agent-browser.sh
RUN /tmp/install-agent-browser.sh /usr/local/bin && rm /tmp/install-agent-browser.sh \
  && mkdir -p /usr/local/lib/autobots
ENV DISPLAY=:1
ENV HOME=/home/autobots
# Keep UTF-8 explicit (an empty LANG broke non-ASCII file handling in the
# file chooser for CJK-market users) and generate zh_CN.UTF-8 so deployments
# that override the computer environment can opt in to a Chinese locale.
RUN sed -i 's/^# zh_CN.UTF-8 UTF-8/zh_CN.UTF-8 UTF-8/' /etc/locale.gen && locale-gen
ENV LANG=C.UTF-8
ENV UV_TOOL_DIR=/home/autobots/.local/share/uv/tools \
    UV_TOOL_BIN_DIR=/home/autobots/.local/bin \
    UV_PYTHON_INSTALL_DIR=/home/autobots/.local/share/uv/python \
    NPM_CONFIG_PREFIX=/home/autobots/.local
WORKDIR /home/autobots
# --chmod normalizes modes: a restrictive host umask (e.g. 077 on hardened hosts) would
# otherwise leave these files unreadable to USER 1000 at runtime.
COPY --chmod=755 start.sh /usr/local/bin/autobots-computer
COPY --chmod=644 user-env.sh /usr/local/lib/autobots-user-env.sh
COPY --chmod=755 control.py /usr/local/bin/autobots-computer-control
# Tells the supervisor this control service accepts scrolls aimed at a point and sideways
# scrolls; it sends those to older images through its fallback instead.
LABEL autobots.control.aimedScroll="1"
COPY --from=capture-builder /build/libautobots-xcapture.so /usr/local/lib/libautobots-xcapture.so
COPY --chmod=755 autobots-browser /usr/local/bin/autobots-browser
COPY --chmod=755 autobots-focus-or-launch /usr/local/bin/autobots-focus-or-launch
COPY --chmod=755 autobots-page-browser /usr/local/bin/autobots-page-browser
COPY --chmod=644 page_secrets.py /usr/local/lib/autobots/page_secrets.py
COPY --chmod=644 autobots-browser.desktop /usr/share/applications/autobots-browser.desktop
# Every type start.sh would register for autobots-browser, so a boot whose home does not
# override them skips the slow xdg-mime and xdg-settings calls.
COPY --chmod=644 mimeapps.list /etc/xdg/mimeapps.list
# Autobots keeps credentials itself; the browser's save prompts would cover pages.
# Pop-ups open: one a page opens after making a report would be blocked unseen.
COPY --chmod=644 browser-policy.json /etc/chromium/policies/managed/autobots-browser.json
COPY --chmod=644 browser-policy.json /etc/brave/policies/managed/autobots-browser.json
COPY --chmod=644 browser-policy.json /etc/opt/chrome/policies/managed/autobots-browser.json
COPY --chmod=644 fluxbox.init /etc/autobots/fluxbox/init
COPY --chmod=644 fluxbox.apps /etc/autobots/fluxbox/apps
COPY --chmod=644 fluxbox.menu /etc/autobots/fluxbox/menu
COPY --chmod=644 embed.html /usr/share/novnc/embed.html
COPY --chmod=644 clipboard-bridge.js /usr/share/novnc/clipboard-bridge.js
COPY --chmod=644 mobile-keyboard.js /usr/share/novnc/mobile-keyboard.js
# Login shells source this after Debian's /etc/profile resets PATH. The home
# volume hides /etc/skel, so ~/.local/bin has to be restored from the image.
COPY --chmod=644 autobots-local-bin.sh /etc/profile.d/autobots-local-bin.sh
# Strip CR so shebangs work even if the build context came from a CRLF checkout.
RUN ldconfig \
  && sed -i 's/\r$//' /usr/local/bin/autobots-computer /usr/local/lib/autobots-user-env.sh /usr/local/bin/autobots-computer-control /usr/local/bin/autobots-browser /usr/local/bin/autobots-focus-or-launch /usr/local/bin/autobots-page-browser \
    /usr/local/lib/autobots/page_secrets.py \
    /etc/autobots/fluxbox/init /etc/autobots/fluxbox/apps /etc/autobots/fluxbox/menu \
    /etc/profile.d/autobots-local-bin.sh /etc/xdg/mimeapps.list
# Agent-authored scripts often use the unversioned name. Keep it on the installed Python 3.
RUN ln -s /usr/bin/python3 /usr/local/bin/python \
  && python -c 'import sys; assert sys.version_info.major == 3'
RUN /tmp/apt-security.sh --check && rm -f /tmp/apt-security.sh
EXPOSE 7070 6080 6081 6082 6083 6084 6085 6086 6087 6088 6089 6090 6091 6092 6093 6094 6095
# Docker exec does not inherit PID 1's exports, so every process gets the same
# identity lookup. Startup creates these private files for the effective UID/GID.
ENV LD_PRELOAD=/usr/local/lib/libnss_wrapper.so \
    NSS_WRAPPER_PASSWD=/tmp/autobots-nss/passwd \
    NSS_WRAPPER_GROUP=/tmp/autobots-nss/group
# All execs share the boot session bus. An absent socket gives a connection
# error without triggering D-Bus autolaunch.
ENV DBUS_SESSION_BUS_ADDRESS=unix:path=/tmp/autobots/session-bus
USER 1000:1000
# Start Bash without the wrapper; user-env enables it once both files exist.
CMD ["/usr/bin/env", "-u", "LD_PRELOAD", "/usr/local/bin/autobots-computer"]
