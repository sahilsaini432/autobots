# The basic computer: a desktop, Chromium and file tools, for a bot that only
# searches the web and keeps files. It has no developer tools and no coding CLIs;
# infra/sandboxes/computer has those.
# The desktop files come from that folder, so it is the build context:
#   docker build -f infra/sandboxes/computer-basic/Dockerfile infra/sandboxes/computer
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

FROM debian:trixie-slim@sha256:8aa5a7bf5a1955bddbe7d74fcdd0b91ab30e74362a8b73af672b0481b35b44a0
COPY apt-security.sh /tmp/apt-security.sh
RUN /tmp/apt-security.sh
# Containers run uid 1000, which has password-free sudo so a bot can install what
# else it needs.
# Debian names fd-find's binary fdfind, so the image links it as fd.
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
    chromium \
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
    jq \
    unzip \
    xclip \
    xsel \
    poppler-utils \
    python3-openpyxl \
    ripgrep \
    fd-find \
    file \
    sudo \
  && rm -rf /var/lib/apt/lists/* \
  && pdftotext -v \
  && python3 -c 'import openpyxl; print(openpyxl.__version__)' \
  && rg --version \
  && ln -s /usr/bin/fdfind /usr/local/bin/fd \
  && fd --version \
  && file --version \
  && groupadd --gid 1000 autobots \
  && useradd --uid 1000 --gid autobots --create-home --shell /bin/bash autobots \
  && echo '#1000 ALL=(ALL:ALL) NOPASSWD: ALL' > /etc/sudoers.d/autobots \
  && chmod 440 /etc/sudoers.d/autobots \
  && visudo -c \
  && mkdir -p /etc/autobots/fluxbox /etc/chromium/policies/managed /usr/local/lib/autobots \
  && printf '%s\n' '#!/bin/sh' 'exec xsetroot -solid "#111113" "$@"' > /usr/bin/fbsetbg \
  && chmod +x /usr/bin/fbsetbg \
  && ln -sfn /bin/true /usr/bin/xmessage
# Remove Debian's default flags that conflict with autobots-browser. Keep
# --enable-remote-extensions, so /usr/bin/chromium does not turn extensions off.
RUN rm -f /etc/chromium.d/default-flags /etc/chromium.d/dev-shm \
  && printf '%s\n' 'export CHROMIUM_FLAGS="$CHROMIUM_FLAGS --enable-remote-extensions"' > /etc/chromium.d/extensions
RUN ln -s "$(dpkg -L libnss-wrapper | grep '/libnss_wrapper.so$')" /usr/local/lib/libnss_wrapper.so
# The page browser drives the visible Chromium through agent-browser, pinned and checked by sha256.
COPY --chmod=755 install-agent-browser.sh /tmp/install-agent-browser.sh
RUN /tmp/install-agent-browser.sh /usr/local/bin && rm /tmp/install-agent-browser.sh
ENV DISPLAY=:1
ENV HOME=/home/autobots
# An empty LANG breaks non-ASCII file names in the file chooser. zh_CN.UTF-8 is
# there for deployments that select a Chinese locale.
RUN sed -i 's/^# zh_CN.UTF-8 UTF-8/zh_CN.UTF-8 UTF-8/' /etc/locale.gen && locale-gen
ENV LANG=C.UTF-8
WORKDIR /home/autobots
# --chmod keeps the files readable to uid 1000 when the host has a restrictive umask.
COPY --chmod=755 start.sh /usr/local/bin/autobots-computer
COPY --chmod=644 user-env.sh /usr/local/lib/autobots-user-env.sh
COPY --chmod=755 control.py /usr/local/bin/autobots-computer-control
# Tells the supervisor this control service accepts scrolls aimed at a point and sideways scrolls.
LABEL autobots.control.aimedScroll="1"
COPY --from=capture-builder /build/libautobots-xcapture.so /usr/local/lib/libautobots-xcapture.so
COPY --chmod=755 autobots-browser /usr/local/bin/autobots-browser
COPY --chmod=755 autobots-focus-or-launch /usr/local/bin/autobots-focus-or-launch
COPY --chmod=755 autobots-page-browser /usr/local/bin/autobots-page-browser
COPY --chmod=644 page_secrets.py /usr/local/lib/autobots/page_secrets.py
COPY --chmod=644 autobots-browser.desktop /usr/share/applications/autobots-browser.desktop
COPY --chmod=644 mimeapps.list /etc/xdg/mimeapps.list
COPY --chmod=644 browser-policy.json /etc/chromium/policies/managed/autobots-browser.json
COPY --chmod=644 fluxbox.init /etc/autobots/fluxbox/init
COPY --chmod=644 fluxbox.apps /etc/autobots/fluxbox/apps
COPY --chmod=644 fluxbox.menu /etc/autobots/fluxbox/menu
COPY --chmod=644 embed.html /usr/share/novnc/embed.html
COPY --chmod=644 clipboard-bridge.js /usr/share/novnc/clipboard-bridge.js
COPY --chmod=644 mobile-keyboard.js /usr/share/novnc/mobile-keyboard.js
# Login shells source this after Debian's /etc/profile resets PATH.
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
