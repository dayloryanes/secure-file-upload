FROM node:24-bookworm-slim AS frontend
WORKDIR /src/frontend
COPY frontend/package.json frontend/package-lock.json ./
RUN npm ci
COPY frontend/ ./
RUN npm run build

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS backend
WORKDIR /src
COPY backend/src/SecureFileUpload.Api/SecureFileUpload.Api.csproj backend/src/SecureFileUpload.Api/
RUN dotnet restore backend/src/SecureFileUpload.Api/SecureFileUpload.Api.csproj
COPY backend/src/SecureFileUpload.Api/ backend/src/SecureFileUpload.Api/
RUN dotnet publish backend/src/SecureFileUpload.Api/SecureFileUpload.Api.csproj --no-restore -c Release -o /out

FROM debian:trixie-slim AS qpdf
ARG TARGETARCH
RUN apt-get update && apt-get install -y --no-install-recommends ca-certificates curl unzip \
    && rm -rf /var/lib/apt/lists/*
RUN case "$TARGETARCH" in \
      amd64) arch=x86_64; sha=97a6a97d983827e9e89694b02936c41bd832af0646a7dd0058825cb4f6da4f04 ;; \
      arm64) arch=aarch64; sha=4c727247c38776f1ba154322542e6c5f6b083a3dbfcbf61863d7fd3b570e328c ;; \
      *) echo "Unsupported qpdf architecture $TARGETARCH" >&2; exit 1 ;; \
    esac \
    && curl --fail --silent --show-error --location --retry 3 \
      "https://github.com/qpdf/qpdf/releases/download/v12.4.4/qpdf-12.4.4-bin-linux-$arch.zip" -o /tmp/qpdf.zip \
    && echo "$sha  /tmp/qpdf.zip" | sha256sum --check \
    && unzip -q /tmp/qpdf.zip -d /opt/qpdf

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
RUN apt-get update && apt-get install -y --no-install-recommends curl \
    && rm -rf /var/lib/apt/lists/* \
    && install -d -m 0700 -o "$APP_UID" -g "$APP_UID" /data/app
COPY --from=qpdf /opt/qpdf /opt/qpdf
RUN /opt/qpdf/bin/qpdf --version
COPY --from=backend /out/ ./
COPY --from=frontend /src/frontend/dist/ ./wwwroot/
ENV ASPNETCORE_URLS=https://+:8443
EXPOSE 8443
USER $APP_UID
ENTRYPOINT ["dotnet", "SecureFileUpload.Api.dll"]
