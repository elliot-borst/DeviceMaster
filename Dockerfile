# DeviceMaster headless (Linux) — Docker image for the container control loop.
#
#   docker build -t devicemaster:headless .
#   docker run -d --name devicemaster --privileged --restart unless-stopped \
#       -v /dev:/dev \
#       -v /run/udev:/run/udev:ro \
#       -v /mnt/user/appdata/devicemaster:/config \
#       -e DEVICEMASTER_CONFIG=/config/config.json \
#       devicemaster:headless
#
# /run/udev (the udev database) must be mounted read-only: HidSharp enumerates HID devices
# through libudev, which reads /run/udev/data — without it the container sees zero devices.
#
# The image is self-contained (no .NET runtime needed on the host). nvidia-smi is NOT in the
# image — mount the host binary if GPU temperature is wanted:
#       -v /usr/bin/nvidia-smi:/usr/bin/nvidia-smi:ro
#
# NOTE: the headless app shares its device sessions and safety code with the Windows app but
# is built for the linux-x64 RID. The shared projects target net10.0-windows (API-surface only —
# the executable never calls Windows APIs). LCD frames render via SkiaSharp (System.Drawing
# is Windows-only on .NET 10); the SkiaSharp native library ships in the published app.

FROM mcr.microsoft.com/dotnet/sdk:10.0.405 AS build
ARG TARGETARCH
WORKDIR /src
COPY . .
# EnableWindowsTargeting: building the net10.0-windows TFM on a non-Windows build host.
RUN dotnet publish src/DeviceMaster.App.Headless/DeviceMaster.App.Headless.csproj \
    -c Release -r linux-$TARGETARCH --self-contained true \
    -p:EnableWindowsTargeting=true \
    -p:PublishSingleFile=false \
    -o /publish

FROM debian:bookworm-slim
# libfontconfig1/libfreetype6/fonts-dejavu-core: SkiaSharp (the LCD frame renderer)
# resolves fonts through fontconfig; the image has no fonts otherwise.
# libssl3: .NET crypto, used by the fleet agent API and the hub. Without it the process dies at
# start-up (before the fan loop runs) with "No usable version of libssl was found".
RUN apt-get update \
    && apt-get install -y --no-install-recommends libfontconfig1 libfreetype6 fonts-dejavu-core libssl3 \
    && rm -rf /var/lib/apt/lists/*
WORKDIR /app
COPY --from=build /publish/ ./
ENV DEVICEMASTER_CONFIG=/config/config.json \
    DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=1
VOLUME ["/config"]
# SIGTERM is handled in-process (hubs are restored to hardware mode on stop) — the default
# docker stop timeout (10 s) is plenty for the graceful path.
# Self-heal (#177): the agent (or hub) rewrites /tmp/devicemaster-<agent|hub>.heartbeat every 10 s while its loop
# makes progress, and exits by itself after 2 minutes without any (so `restart: unless-stopped` brings it back).
# The health check makes a stuck container visible (docker ps "unhealthy").
HEALTHCHECK --interval=30s --timeout=5s --start-period=60s --retries=3 \
    CMD find /tmp -maxdepth 1 -name 'devicemaster-*.heartbeat' -mmin -2 | grep -q . || exit 1
# CMD is the bare loop; the deployment runs `web --port 27004` (control loop + dashboard).
ENTRYPOINT ["/app/DeviceMaster.App.Headless"]
CMD ["loop"]
