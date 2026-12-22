# A throwaway Linux machine with SystemTrace and stress-ng, a tool that overloads computers on purpose.
# Built by run.ps1, which publishes the CLI into the build folder first.
FROM mcr.microsoft.com/dotnet/runtime:10.0
RUN apt-get update && apt-get install -y --no-install-recommends stress-ng && rm -rf /var/lib/apt/lists/*
COPY app /app
COPY scenario.sh /scenario.sh
ENV DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=1
ENTRYPOINT ["bash", "/scenario.sh"]
