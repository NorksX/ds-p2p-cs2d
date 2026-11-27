# Build context: repository root (see docker-compose.yml).
FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /src
COPY Assets/Plugins/LiteNetLib Assets/Plugins/LiteNetLib
COPY Assets/Scripts/Networking/Online Assets/Scripts/Networking/Online
COPY Server/Rendezvous/*.csproj Server/Rendezvous/*.cs Server/Rendezvous/
COPY Tools/NatTestbed/Peer/*.csproj Tools/NatTestbed/Peer/*.cs Tools/NatTestbed/Peer/
RUN dotnet publish Server/Rendezvous -c Release -o /out/server -nologo -v q \
 && dotnet publish Tools/NatTestbed/Peer -c Release -o /out/peer -nologo -v q

FROM mcr.microsoft.com/dotnet/runtime:8.0
RUN apt-get update && apt-get install -y --no-install-recommends iproute2 iptables && rm -rf /var/lib/apt/lists/*
COPY --from=build /out /app
COPY Tools/NatTestbed/router.sh Tools/NatTestbed/peer.sh /app/
RUN chmod +x /app/*.sh
