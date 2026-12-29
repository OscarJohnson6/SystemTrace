# A throwaway Linux machine with SystemTrace and stress-ng, a tool that overloads computers on purpose.
# Built by run.ps1, which publishes the CLI into the build folder first.
FROM mcr.microsoft.com/dotnet/runtime:10.0
RUN apt-get update && apt-get install -y --no-install-recommends stress-ng systemd systemd-journal-remote && rm -rf /var/lib/apt/lists/*
COPY app /app
COPY scenario.sh /scenario.sh
# Everything runs as an ordinary user, as it would for a real person: root ignores file permissions, so tests run as
# root would pass even where SystemTrace can't cope with a file it isn't allowed to touch. /locked is such a place.
RUN useradd --uid 5001 lab && useradd --uid 5002 stranger \
 && mkdir /data /out /locked && chown lab /data /out && chmod 755 /locked
# For "journal": places for made-up logs, written by the ordinary user when the test starts so their dates are recent.
RUN echo 0123456789abcdef0123456789abcdef > /etc/machine-id \
 && mkdir -p /var/log/journal/0123456789abcdef0123456789abcdef && chown -R lab /var/log/journal \
 && rm -f /var/log/dpkg.log && touch /var/log/dpkg.log && chown lab /var/log/dpkg.log
USER lab
# stress-ng needs a working folder it can write to.
WORKDIR /tmp
ENV DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=1
ENTRYPOINT ["bash", "/scenario.sh"]
