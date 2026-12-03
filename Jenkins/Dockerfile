FROM mcr.microsoft.com/dotnet/sdk:10.0-noble AS dotnet-sdk
FROM mcr.microsoft.com/dotnet/runtime:8.0-bookworm-slim AS dotnet-runtime
FROM docker:28.5.1-cli AS docker-cli
FROM registry.k8s.io/kubectl:v1.34.1 AS kubectl

FROM jenkins/jenkins:2.580.3-lts-jdk21

USER root
RUN apt-get update \
    && apt-get install -y --no-install-recommends libgssapi-krb5-2 libicu76 libssl3t64 zlib1g \
    && rm -rf /var/lib/apt/lists/*

COPY --from=dotnet-sdk /usr/share/dotnet/ /usr/share/dotnet/
COPY --from=dotnet-runtime /usr/share/dotnet/shared/Microsoft.NETCore.App/ /usr/share/dotnet/shared/Microsoft.NETCore.App/
COPY --from=docker-cli /usr/local/bin/docker /usr/local/bin/docker
COPY --from=kubectl /bin/kubectl /usr/local/bin/kubectl

RUN curl --fail --silent --show-error --location \
        https://packages.microsoft.com/config/debian/13/packages-microsoft-prod.deb \
        --output /tmp/packages-microsoft-prod.deb \
    && dpkg -i /tmp/packages-microsoft-prod.deb \
    && apt-get update \
    && apt-get install -y --no-install-recommends postgresql-common \
    && printf '\ncreate_main_cluster = false\n' >> /etc/postgresql-common/createcluster.conf \
    && apt-get install -y --no-install-recommends postgresql-17 powershell \
    && rm -rf /var/lib/apt/lists/* /tmp/packages-microsoft-prod.deb

COPY --from=docker-cli /usr/local/libexec/docker/cli-plugins/docker-buildx /usr/local/libexec/docker/cli-plugins/docker-buildx

ENV DOTNET_ROOT=/usr/share/dotnet
ENV PATH="/usr/share/dotnet:${PATH}"

USER jenkins
